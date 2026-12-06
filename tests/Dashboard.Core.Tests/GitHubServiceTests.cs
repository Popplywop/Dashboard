using System.Text.Json;
using Dashboard.Core.Models;
using Dashboard.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dashboard.Core.Tests;

public class GitHubServiceTests
{
    // Verbatim shape of `gh pr list --json number,title,author,url,updatedAt`.
    private const string GhOutput = """
        [
          {
            "author": { "id": "MDQ6VXNlcjE=", "is_bot": false, "login": "octocat", "name": "The Octocat" },
            "number": 12,
            "title": "Older PR",
            "updatedAt": "2026-11-30T09:15:00Z",
            "url": "https://github.com/acme/app/pull/12"
          },
          {
            "author": { "id": "BOT_kgDOAA", "is_bot": true, "login": "app/dependabot" },
            "number": 15,
            "title": "Bump <script>alert(1)</script>",
            "updatedAt": "2026-12-03T18:00:00Z",
            "url": "https://github.com/acme/app/pull/15"
          }
        ]
        """;

    [Fact]
    public void Parse_FlattensAuthorObjectToLogin()
    {
        var prs = GitHubService.ParsePullRequests(GhOutput);

        Assert.Equal(["app/dependabot", "octocat"], prs.Select(p => p.Author));
    }

    [Fact]
    public void Parse_MapsAllFields_AndSortsNewestFirst()
    {
        var prs = GitHubService.ParsePullRequests(GhOutput);

        Assert.Equal(2, prs.Count);
        Assert.Equal(
            new PullRequest(15, "Bump <script>alert(1)</script>", "app/dependabot",
                "https://github.com/acme/app/pull/15", new DateTimeOffset(2026, 12, 3, 18, 0, 0, TimeSpan.Zero)),
            prs[0]);
        Assert.Equal(12, prs[1].Number);
    }

    [Fact]
    public void Parse_NullOrMissingAuthor_BecomesGhost()
    {
        const string json = """
            [
              { "author": null, "number": 1, "title": "a", "updatedAt": "2026-01-01T00:00:00Z", "url": "u1" },
              { "number": 2, "title": "b", "updatedAt": "2026-01-02T00:00:00Z", "url": "u2" }
            ]
            """;

        var prs = GitHubService.ParsePullRequests(json);

        Assert.All(prs, p => Assert.Equal("ghost", p.Author));
    }

    [Fact]
    public void Parse_EmptyArray_ReturnsEmpty()
        => Assert.Empty(GitHubService.ParsePullRequests("[]"));

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("not json")]
    public void Parse_InvalidOutput_Throws(string json)
        => Assert.ThrowsAny<JsonException>(() => GitHubService.ParsePullRequests(json));

    [Fact]
    public async Task Refresh_CachesAndRaisesEvent()
    {
        var source = new StubSource(GhOutput);
        var service = new GitHubService(source, NullLogger<GitHubService>.Instance);
        IReadOnlyList<PullRequest>? raised = null;
        service.PullRequestsUpdated += (_, prs) => raised = prs;

        var first = await service.GetPullRequestsAsync();
        var second = await service.GetPullRequestsAsync();

        Assert.Same(first, second);
        Assert.Equal(1, source.Calls);
        Assert.Same(first, raised);
    }

    [Fact]
    public async Task FakeSource_ProducesParsableGhShapedJson()
    {
        var json = await new FakePullRequestSource(TimeProvider.System).GetPullRequestJsonAsync(default);

        var prs = GitHubService.ParsePullRequests(json);

        Assert.NotEmpty(prs);
        Assert.All(prs, p => Assert.NotEqual("ghost", p.Author));
    }

    private sealed class StubSource(string json) : IPullRequestSource
    {
        public int Calls { get; private set; }

        public Task<string> GetPullRequestJsonAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(json);
        }
    }
}
