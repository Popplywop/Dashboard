using CliWrap;
using CliWrap.Buffered;

namespace Dashboard.Core.Services;

/// <summary>Runs <c>gh api graphql</c>. gh uses its own cached auth; no credentials pass through here.</summary>
public sealed class GhCliPullRequestSource : IPullRequestSource
{
    /// <summary>Both sections in one request. Search strings are passed as variables, never spliced into the query.</summary>
    public const string Query = """
        query($review: String!, $mine: String!, $first: Int!) {
          review: search(query: $review, type: ISSUE, first: $first) { nodes { ...pr } }
          mine: search(query: $mine, type: ISSUE, first: $first) { nodes { ...pr } }
        }
        fragment pr on PullRequest {
          number title url updatedAt isDraft reviewDecision
          author { login }
          repository { nameWithOwner }
          commits(last: 1) { nodes { commit { statusCheckRollup { state } } } }
        }
        """;

    public async Task<string> GetPullRequestJsonAsync(GitHubOptions options, CancellationToken cancellationToken)
    {
        var result = await Cli.Wrap("gh")
            .WithArguments(args => args
                .Add("api").Add("graphql")
                .Add("-f").Add("query=" + Query)
                .Add("-f").Add("review=" + options.ReviewSearch())
                .Add("-f").Add("mine=" + options.MineSearch())
                .Add("-F").Add("first=" + options.PageSize()))
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(cancellationToken);

        // gh exits 1 when the response has GraphQL errors but still prints it; partial data (one org needs SSO,
        // say) is worth showing, so only an empty answer is a failure.
        if (result.ExitCode != 0 && string.IsNullOrWhiteSpace(result.StandardOutput))
            throw new InvalidOperationException(
                $"gh api graphql exited with code {result.ExitCode}: {result.StandardError.Trim()}");

        return result.StandardOutput;
    }
}
