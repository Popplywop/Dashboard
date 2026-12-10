using System.Text.Json;
using Dashboard.Core.Models;
using Microsoft.Extensions.Logging;

namespace Dashboard.Core.Services;

public sealed class GitHubService(IPullRequestSource source, GitHubSettings settings, ILogger<GitHubService> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private PullRequestFeed? _latest;

    /// <summary>Raised (on a background thread) after every successful refresh.</summary>
    public event EventHandler<PullRequestFeed>? PullRequestsUpdated;

    /// <summary>Raised (on a background thread) when a refresh fails, with a message for the view.</summary>
    public event EventHandler<string>? RefreshFailed;

    /// <summary>Returns the cached feed, fetching it the first time.</summary>
    public async Task<PullRequestFeed> GetPullRequestsAsync(CancellationToken cancellationToken = default)
        => _latest ?? await RefreshAsync(cancellationToken);

    public async Task<PullRequestFeed> RefreshAsync(CancellationToken cancellationToken = default)
    {
        PullRequestFeed feed;
        await _refreshLock.WaitAsync(cancellationToken);
        try
        {
            var options = settings.Current;
            foreach (var org in options.InvalidOrgs())
                logger.LogWarning("github.orgs: '{Org}' is not a valid organization name; ignored", org);

            var json = await source.GetPullRequestJsonAsync(options, cancellationToken);
            feed = ParseFeed(json);
            _latest = feed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RefreshFailed?.Invoke(this, ex.Message);
            throw;
        }
        finally
        {
            _refreshLock.Release();
        }

        logger.LogDebug("Refreshed pull requests: {Review} review requested, {Mine} mine, {Errors} errors",
            feed.ReviewRequested.Count, feed.Mine.Count, feed.Errors.Count);
        foreach (var error in feed.Errors)
            logger.LogWarning("GitHub: {Error}", error);
        PullRequestsUpdated?.Invoke(this, feed);
        return feed;
    }

    /// <summary>
    /// Parses the response to <see cref="GhCliPullRequestSource.Query"/>. Search can return issues as empty nodes
    /// (the fragment only selects pull request fields), so nodes without a number are skipped. A PR in both
    /// searches is kept under review requested only.
    /// </summary>
    public static PullRequestFeed ParseFeed(string json)
    {
        var response = JsonSerializer.Deserialize<GqlResponse>(json, JsonOptions)
            ?? throw new JsonException("gh returned null instead of a GraphQL response.");
        var errors = (response.Errors ?? []).Select(e => e.Message ?? "unknown error").ToList();
        if (response.Data is null)
            throw new InvalidOperationException(errors.Count > 0 ? string.Join("; ", errors) : "GitHub returned no data.");

        var review = Map(response.Data.Review);
        var reviewUrls = review.Select(p => p.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mine = Map(response.Data.Mine).Where(p => !reviewUrls.Contains(p.Url)).ToList();
        return new PullRequestFeed(review, mine, errors);
    }

    private static List<PullRequest> Map(GqlSearch? search) =>
        (search?.Nodes ?? [])
            .Where(n => n is { Number: > 0 })
            .Select(n => new PullRequest(
                n!.Number,
                n.Title ?? "",
                string.IsNullOrEmpty(n.Author?.Login) ? "ghost" : n.Author.Login,
                n.Url ?? "",
                n.UpdatedAt,
                n.Repository?.NameWithOwner ?? "",
                n.IsDraft,
                n.ReviewDecision?.ToLowerInvariant(),
                ChecksOf(n.Commits?.Nodes?.FirstOrDefault()?.Commit?.StatusCheckRollup?.State)))
            .OrderByDescending(p => p.UpdatedAt)
            .ToList();

    /// <summary>GitHub's StatusState folded to the three states the view draws.</summary>
    private static string? ChecksOf(string? state) => state switch
    {
        "SUCCESS" => "success",
        "FAILURE" or "ERROR" => "failure",
        "PENDING" or "EXPECTED" => "pending",
        _ => null,
    };

    private sealed record GqlResponse(GqlData? Data, List<GqlError>? Errors);
    private sealed record GqlError(string? Message);
    private sealed record GqlData(GqlSearch? Review, GqlSearch? Mine);
    private sealed record GqlSearch(List<GqlPullRequest?>? Nodes);

    private sealed record GqlPullRequest(
        int Number, string? Title, string? Url, DateTimeOffset UpdatedAt, bool IsDraft, string? ReviewDecision,
        GqlAuthor? Author, GqlRepository? Repository, GqlCommits? Commits);

    private sealed record GqlAuthor(string? Login);
    private sealed record GqlRepository(string? NameWithOwner);
    private sealed record GqlCommits(List<GqlCommitNode?>? Nodes);
    private sealed record GqlCommitNode(GqlCommit? Commit);
    private sealed record GqlCommit(GqlRollup? StatusCheckRollup);
    private sealed record GqlRollup(string? State);
}
