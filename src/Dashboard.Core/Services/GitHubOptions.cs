using System.Text.RegularExpressions;

namespace Dashboard.Core.Services;

/// <summary>The "github" section of config.json (mapped in Dashboard.App, which owns the config file).</summary>
public sealed partial class GitHubOptions
{
    /// <summary>Organizations (or users) to search. Empty: all of GitHub.</summary>
    public List<string> Orgs { get; set; } = [];

    /// <summary>Serve canned data instead of calling the gh CLI.</summary>
    public bool UseFakeData { get; set; }

    /// <summary>Count review requests made to one of your teams, not only to you by name.</summary>
    public bool IncludeTeamRequests { get; set; }

    /// <summary>Maximum number of PRs per section.</summary>
    public int Limit { get; set; } = 30;

    /// <summary>How often the background refresh runs.</summary>
    public int RefreshSeconds { get; set; } = 60;

    /// <summary>The orgs that are valid GitHub login names; anything else could change the search query.</summary>
    public IReadOnlyList<string> ValidOrgs() => [.. Orgs.Select(o => o.Trim()).Where(o => OrgName().IsMatch(o)).Distinct(StringComparer.OrdinalIgnoreCase)];

    public IReadOnlyList<string> InvalidOrgs() => [.. Orgs.Where(o => !OrgName().IsMatch(o.Trim()))];

    /// <summary>GitHub search syntax for the "Review requested" section.</summary>
    public string ReviewSearch() =>
        Search(IncludeTeamRequests ? "review-requested:@me" : "user-review-requested:@me");

    /// <summary>GitHub search syntax for the "Mine" section.</summary>
    public string MineSearch() => Search("author:@me");

    private string Search(string who)
    {
        var orgs = ValidOrgs().Select(o => " org:" + o);
        // Repeated org: qualifiers are ORed by GitHub search.
        return $"is:pr is:open archived:false {who}{string.Concat(orgs)} sort:updated-desc";
    }

    /// <summary>Limit clamped to what one GraphQL search page allows.</summary>
    public int PageSize() => Math.Clamp(Limit, 1, 100);

    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$")]
    private static partial Regex OrgName();
}

/// <summary>Current GitHub options, read fresh on every use so config.json edits apply without a restart.</summary>
public sealed class GitHubSettings(Func<GitHubOptions> read)
{
    public GitHubOptions Current => read();

    /// <summary>Raised after the options may have changed (config.json reloaded). Any thread.</summary>
    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();
}
