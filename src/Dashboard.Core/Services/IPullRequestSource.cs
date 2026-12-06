namespace Dashboard.Core.Services;

/// <summary>
/// Produces the raw JSON that <c>gh pr list --json number,title,author,url,updatedAt</c> prints.
/// Swapping the source (real CLI vs. fake) keeps GitHubService's parsing path identical.
/// </summary>
public interface IPullRequestSource
{
    Task<string> GetPullRequestJsonAsync(CancellationToken cancellationToken);
}
