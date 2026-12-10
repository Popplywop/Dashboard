using System.Text.Json;
using Dashboard.Core.Models;
using Dashboard.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dashboard.Core.Tests;

public class GitHubServiceTests
{
    // Shape of `gh api graphql` output for GhCliPullRequestSource.Query (checked against the real API).
    private const string GhOutput = """
        {
          "data": {
            "review": { "nodes": [
              {
                "number": 12, "title": "Older review", "url": "https://github.com/acme/app/pull/12",
                "updatedAt": "2026-11-30T09:15:00Z", "isDraft": false, "reviewDecision": "REVIEW_REQUIRED",
                "author": { "login": "octocat" }, "repository": { "nameWithOwner": "acme/app" },
                "commits": { "nodes": [ { "commit": { "statusCheckRollup": { "state": "PENDING" } } } ] }
              },
              {
                "number": 15, "title": "Bump <script>alert(1)</script>", "url": "https://github.com/acme/lib/pull/15",
                "updatedAt": "2026-12-03T18:00:00Z", "isDraft": false, "reviewDecision": null,
                "author": { "login": "app/dependabot" }, "repository": { "nameWithOwner": "acme/lib" },
                "commits": { "nodes": [ { "commit": { "statusCheckRollup": { "state": "SUCCESS" } } } ] }
              }
            ] },
            "mine": { "nodes": [
              {
                "number": 7, "title": "My draft", "url": "https://github.com/acme/app/pull/7",
                "updatedAt": "2026-12-01T10:00:00Z", "isDraft": true, "reviewDecision": "CHANGES_REQUESTED",
                "author": { "login": "me" }, "repository": { "nameWithOwner": "acme/app" },
                "commits": { "nodes": [ { "commit": { "statusCheckRollup": null } } ] }
              },
              {
                "number": 15, "title": "Bump <script>alert(1)</script>", "url": "https://github.com/acme/lib/pull/15",
                "updatedAt": "2026-12-03T18:00:00Z", "isDraft": false, "reviewDecision": null,
                "author": { "login": "app/dependabot" }, "repository": { "nameWithOwner": "acme/lib" },
                "commits": { "nodes": [] }
              }
            ] }
          }
        }
        """;

    private static string Feed(string review, string mine, string extra = "")
        => $$"""{ "data": { "review": { "nodes": [{{review}}] }, "mine": { "nodes": [{{mine}}] } }{{extra}} }""";

    private static string Node(int number, string? checks = null, string? decision = null, string author = "\"octocat\"")
        => $$"""
            { "number": {{number}}, "title": "t", "url": "https://github.com/a/b/pull/{{number}}",
              "updatedAt": "2026-01-0{{number}}T00:00:00Z", "isDraft": false,
              "reviewDecision": {{(decision is null ? "null" : $"\"{decision}\"")}},
              "author": {{(author == "null" ? "null" : $$"""{ "login": {{author}} }""")}},
              "repository": { "nameWithOwner": "a/b" },
              "commits": { "nodes": [ { "commit": { "statusCheckRollup": {{(checks is null ? "null" : $$"""{ "state": "{{checks}}" }""")}} } } ] } }
            """;

    // ---------------------------------------------------------------- parsing

    [Fact]
    public void Parse_MapsAllFields_AndSortsEachSectionNewestFirst()
    {
        var feed = GitHubService.ParseFeed(GhOutput);

        Assert.Equal(
            new PullRequest(15, "Bump <script>alert(1)</script>", "app/dependabot", "https://github.com/acme/lib/pull/15",
                new DateTimeOffset(2026, 12, 3, 18, 0, 0, TimeSpan.Zero), "acme/lib", false, null, "success"),
            feed.ReviewRequested[0]);
        Assert.Equal(
            new PullRequest(12, "Older review", "octocat", "https://github.com/acme/app/pull/12",
                new DateTimeOffset(2026, 11, 30, 9, 15, 0, TimeSpan.Zero), "acme/app", false, "review_required", "pending"),
            feed.ReviewRequested[1]);
        Assert.Empty(feed.Errors);
    }

    [Fact]
    public void Parse_PrInBothSearches_IsOnlyUnderReviewRequested()
    {
        var feed = GitHubService.ParseFeed(GhOutput);

        Assert.Equal([15, 12], feed.ReviewRequested.Select(p => p.Number));
        var mine = Assert.Single(feed.Mine);
        Assert.Equal(7, mine.Number);
        Assert.True(mine.IsDraft);
        Assert.Equal("changes_requested", mine.Review);
        Assert.Null(mine.Checks);
    }

    [Theory]
    [InlineData("SUCCESS", "success")]
    [InlineData("FAILURE", "failure")]
    [InlineData("ERROR", "failure")]
    [InlineData("PENDING", "pending")]
    [InlineData("EXPECTED", "pending")]
    [InlineData("SOMETHING_NEW", null)]
    public void Parse_FoldsCheckStates(string state, string? expected)
    {
        var feed = GitHubService.ParseFeed(Feed(Node(1, checks: state), ""));

        Assert.Equal(expected, Assert.Single(feed.ReviewRequested).Checks);
    }

    [Fact]
    public void Parse_HeadCommitMissing_HasNoChecks()
    {
        var node = Node(1).Replace("""[ { "commit": { "statusCheckRollup": null } } ]""", "[]");
        Assert.Contains("\"nodes\": [] }", node);

        var feed = GitHubService.ParseFeed(Feed(node, ""));

        Assert.Null(Assert.Single(feed.ReviewRequested).Checks);
    }

    [Fact]
    public void Parse_NullOrMissingAuthor_BecomesGhost()
    {
        var feed = GitHubService.ParseFeed(Feed(Node(1, author: "null"), Node(2, author: "\"\"")));

        Assert.Equal("ghost", feed.ReviewRequested[0].Author);
        Assert.Equal("ghost", feed.Mine[0].Author);
    }

    [Fact]
    public void Parse_SkipsNodesThatAreNotPullRequests()
    {
        // Search can return issues; the PR fragment selects nothing on them, so they arrive as {} (or null).
        var feed = GitHubService.ParseFeed(Feed("{}, null, " + Node(3), ""));

        Assert.Equal(3, Assert.Single(feed.ReviewRequested).Number);
    }

    [Fact]
    public void Parse_EmptySearches_ReturnEmpty()
    {
        var feed = GitHubService.ParseFeed(Feed("", ""));

        Assert.Empty(feed.ReviewRequested);
        Assert.Empty(feed.Mine);
    }

    [Fact]
    public void Parse_PartialDataWithErrors_KeepsBoth()
    {
        var feed = GitHubService.ParseFeed(Feed(Node(1), "",
            """, "errors": [ { "message": "Resource protected by organization SAML enforcement." } ]"""));

        Assert.Single(feed.ReviewRequested);
        Assert.Equal(["Resource protected by organization SAML enforcement."], feed.Errors);
    }

    [Fact]
    public void Parse_ErrorsWithoutData_ThrowsWithTheMessages()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => GitHubService.ParseFeed(
            """{ "errors": [ { "message": "Bad credentials" }, { "message": "Second" } ] }"""));

        Assert.Equal("Bad credentials; Second", ex.Message);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("not json")]
    public void Parse_InvalidOutput_Throws(string json)
        => Assert.ThrowsAny<JsonException>(() => GitHubService.ParseFeed(json));

    [Fact]
    public void Parse_NoDataNoErrors_Throws()
        => Assert.Throws<InvalidOperationException>(() => GitHubService.ParseFeed("{}"));

    // ---------------------------------------------------------------- search strings

    [Fact]
    public void Search_NoOrgs_SearchesEverywhere()
    {
        var options = new GitHubOptions();

        Assert.Equal("is:pr is:open archived:false user-review-requested:@me sort:updated-desc", options.ReviewSearch());
        Assert.Equal("is:pr is:open archived:false author:@me sort:updated-desc", options.MineSearch());
    }

    [Fact]
    public void Search_Orgs_AreAddedAsQualifiers()
    {
        var options = new GitHubOptions { Orgs = ["acme", " other-org ", "ACME"] };

        Assert.Equal("is:pr is:open archived:false author:@me org:acme org:other-org sort:updated-desc", options.MineSearch());
    }

    [Fact]
    public void Search_TeamRequests_UseReviewRequested()
    {
        var options = new GitHubOptions { IncludeTeamRequests = true };

        Assert.StartsWith("is:pr is:open archived:false review-requested:@me ", options.ReviewSearch());
    }

    [Theory]
    [InlineData("acme author:someone")]
    [InlineData("acme\" OR")]
    [InlineData("-leading")]
    [InlineData("")]
    public void Search_InvalidOrgs_AreDropped_SoTheyCannotChangeTheQuery(string org)
    {
        var options = new GitHubOptions { Orgs = [org, "acme"] };

        Assert.Equal(["acme"], options.ValidOrgs());
        Assert.Equal([org], options.InvalidOrgs());
        Assert.EndsWith(" org:acme sort:updated-desc", options.MineSearch());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(30, 30)]
    [InlineData(500, 100)]
    public void PageSize_IsClampedToOneSearchPage(int limit, int expected)
        => Assert.Equal(expected, new GitHubOptions { Limit = limit }.PageSize());

    // ---------------------------------------------------------------- service

    private static GitHubService Service(IPullRequestSource source, GitHubOptions? options = null)
        => new(source, new GitHubSettings(() => options ?? new GitHubOptions()), NullLogger<GitHubService>.Instance);

    [Fact]
    public async Task Refresh_CachesAndRaisesEvent()
    {
        var source = new StubSource(GhOutput);
        var service = Service(source);
        PullRequestFeed? raised = null;
        service.PullRequestsUpdated += (_, feed) => raised = feed;

        var first = await service.GetPullRequestsAsync();
        var second = await service.GetPullRequestsAsync();

        Assert.Same(first, second);
        Assert.Equal(1, source.Calls);
        Assert.Same(first, raised);
    }

    [Fact]
    public async Task Refresh_PassesTheCurrentOptions()
    {
        var options = new GitHubOptions { Orgs = ["first"] };
        var source = new StubSource(GhOutput);
        var service = new GitHubService(source, new GitHubSettings(() => options), NullLogger<GitHubService>.Instance);

        await service.RefreshAsync();
        options = new GitHubOptions { Orgs = ["second"] };
        await service.RefreshAsync();

        Assert.Equal(["first", "second"], source.Seen.Select(o => o.Orgs.Single()));
    }

    [Fact]
    public async Task Refresh_Failure_RaisesRefreshFailed_AndKeepsTheCache()
    {
        var source = new StubSource(GhOutput);
        var service = Service(source);
        var cached = await service.GetPullRequestsAsync();
        string? failed = null;
        service.RefreshFailed += (_, message) => failed = message;
        source.Json = """{ "errors": [ { "message": "Bad credentials" } ] }""";

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RefreshAsync());

        Assert.Equal("Bad credentials", failed);
        Assert.Same(cached, await service.GetPullRequestsAsync());
    }

    [Fact]
    public async Task FakeSource_ProducesParsableGraphQlShapedJson_WithBothSections()
    {
        var json = await new FakePullRequestSource(TimeProvider.System).GetPullRequestJsonAsync(new GitHubOptions(), default);

        var feed = GitHubService.ParseFeed(json);

        Assert.NotEmpty(feed.ReviewRequested);
        Assert.NotEmpty(feed.Mine);
        Assert.All(feed.ReviewRequested.Concat(feed.Mine), p => Assert.NotEqual("", p.Repo));
    }

    [Fact]
    public async Task SwitchingSource_FollowsUseFakeData()
    {
        var switching = new SwitchingPullRequestSource(new GhCliPullRequestSource(), new FakePullRequestSource(TimeProvider.System));

        // Only the fake path runs here: the real one would call gh.
        var json = await switching.GetPullRequestJsonAsync(new GitHubOptions { UseFakeData = true }, default);

        Assert.NotEmpty(GitHubService.ParseFeed(json).Mine);
    }

    private sealed class StubSource(string json) : IPullRequestSource
    {
        public string Json { get; set; } = json;
        public int Calls { get; private set; }
        public List<GitHubOptions> Seen { get; } = [];

        public Task<string> GetPullRequestJsonAsync(GitHubOptions options, CancellationToken cancellationToken)
        {
            Calls++;
            Seen.Add(options);
            return Task.FromResult(Json);
        }
    }
}
