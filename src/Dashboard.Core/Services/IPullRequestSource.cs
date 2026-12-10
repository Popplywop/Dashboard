namespace Dashboard.Core.Services;

/// <summary>
/// Produces the raw JSON of <see cref="GhCliPullRequestSource.Query"/> (a GraphQL response with "review" and "mine"
/// searches). Swapping the source (real CLI vs. fake) keeps GitHubService's parsing path identical.
/// </summary>
public interface IPullRequestSource
{
    Task<string> GetPullRequestJsonAsync(GitHubOptions options, CancellationToken cancellationToken);
}

/// <summary>Picks the fake or the gh source on every call, so toggling useFakeData needs no restart.</summary>
public sealed class SwitchingPullRequestSource(GhCliPullRequestSource real, FakePullRequestSource fake) : IPullRequestSource
{
    public Task<string> GetPullRequestJsonAsync(GitHubOptions options, CancellationToken cancellationToken)
        => (options.UseFakeData ? (IPullRequestSource)fake : real).GetPullRequestJsonAsync(options, cancellationToken);
}
