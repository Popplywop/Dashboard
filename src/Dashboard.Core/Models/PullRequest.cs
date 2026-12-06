namespace Dashboard.Core.Models;

/// <summary>A pull request as shown in the PRs view. Mirrored in wwwroot/shared/types.js.</summary>
public sealed record PullRequest(
    int Number,
    string Title,
    string Author,
    string Url,
    DateTimeOffset UpdatedAt);
