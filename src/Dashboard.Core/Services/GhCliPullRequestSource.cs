using CliWrap;
using CliWrap.Buffered;

namespace Dashboard.Core.Services;

/// <summary>Runs the gh CLI. gh uses its own cached auth; no credentials pass through here.</summary>
public sealed class GhCliPullRequestSource(GitHubOptions options) : IPullRequestSource
{
    public const string JsonFields = "number,title,author,url,updatedAt";

    public async Task<string> GetPullRequestJsonAsync(CancellationToken cancellationToken)
    {
        var command = Cli.Wrap("gh")
            .WithArguments(args =>
            {
                args.Add("pr").Add("list")
                    .Add("--json").Add(JsonFields)
                    .Add("--limit").Add(options.Limit);
                if (!string.IsNullOrWhiteSpace(options.Repo))
                    args.Add("--repo").Add(options.Repo);
            })
            .WithValidation(CommandResultValidation.None);

        if (!string.IsNullOrWhiteSpace(options.WorkingDirectory))
            command = command.WithWorkingDirectory(options.WorkingDirectory);

        var result = await command.ExecuteBufferedAsync(cancellationToken);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(
                $"gh pr list exited with code {result.ExitCode}: {result.StandardError.Trim()}");

        return result.StandardOutput;
    }
}
