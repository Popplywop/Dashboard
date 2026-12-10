namespace Dashboard.Core.Models;

/// <summary>A pull request as shown in the PRs view. Mirrored in wwwroot/shared/types.js.</summary>
/// <param name="Repo">owner/name</param>
/// <param name="Review">approved | changes_requested | review_required, or null when the repo requires no review.</param>
/// <param name="Checks">success | failure | pending, or null when the head commit has no checks.</param>
public sealed record PullRequest(
    int Number,
    string Title,
    string Author,
    string Url,
    DateTimeOffset UpdatedAt,
    string Repo,
    bool IsDraft,
    string? Review,
    string? Checks);

/// <summary>What the PRs view shows. A PR you wrote that also asks for your review is only in <see cref="ReviewRequested"/>.</summary>
/// <param name="Errors">Messages GitHub returned next to partial results (an org that needs SSO, say).</param>
public sealed record PullRequestFeed(
    IReadOnlyList<PullRequest> ReviewRequested,
    IReadOnlyList<PullRequest> Mine,
    IReadOnlyList<string> Errors);
