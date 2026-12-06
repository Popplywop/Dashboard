using System.Text.Json;
using Dashboard.Core.Models;
using Microsoft.Extensions.Logging;

namespace Dashboard.Core.Services;

public sealed class GitHubService(IPullRequestSource source, ILogger<GitHubService> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private IReadOnlyList<PullRequest>? _latest;

    /// <summary>Raised (on a background thread) after every successful refresh.</summary>
    public event EventHandler<IReadOnlyList<PullRequest>>? PullRequestsUpdated;

    /// <summary>Returns the cached list, fetching it the first time.</summary>
    public async Task<IReadOnlyList<PullRequest>> GetPullRequestsAsync(CancellationToken cancellationToken = default)
        => _latest ?? await RefreshAsync(cancellationToken);

    public async Task<IReadOnlyList<PullRequest>> RefreshAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PullRequest> list;
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            var json = await source.GetPullRequestJsonAsync(cancellationToken);
            list = ParsePullRequests(json);
            _latest = list;
        }
        finally
        {
            _refreshLock.Release();
        }

        logger.LogDebug("Refreshed {Count} pull requests", list.Count);
        PullRequestsUpdated?.Invoke(this, list);
        return list;
    }

    /// <summary>
    /// Parses <c>gh pr list --json number,title,author,url,updatedAt</c> output.
    /// gh returns author as an object ({ login, name, ... }); it is flattened to the login.
    /// </summary>
    public static IReadOnlyList<PullRequest> ParsePullRequests(string json)
    {
        var raw = JsonSerializer.Deserialize<List<GhPullRequest>>(json, JsonOptions)
            ?? throw new JsonException("gh returned null instead of a JSON array.");

        return raw
            .Select(p => new PullRequest(
                p.Number,
                p.Title ?? "",
                string.IsNullOrEmpty(p.Author?.Login) ? "ghost" : p.Author.Login,
                p.Url ?? "",
                p.UpdatedAt))
            .OrderByDescending(p => p.UpdatedAt)
            .ToList();
    }

    private sealed record GhPullRequest(int Number, string? Title, GhAuthor? Author, string? Url, DateTimeOffset UpdatedAt);

    private sealed record GhAuthor(string? Login);
}
