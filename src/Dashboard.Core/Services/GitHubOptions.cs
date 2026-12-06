namespace Dashboard.Core.Services;

/// <summary>Bound from the "GitHub" section of appsettings.json.</summary>
public sealed class GitHubOptions
{
    /// <summary>Serve canned data instead of calling the gh CLI.</summary>
    public bool UseFakeData { get; set; } = true;

    /// <summary>Optional OWNER/REPO passed to gh as --repo. When empty, gh uses the repo in <see cref="WorkingDirectory"/>.</summary>
    public string? Repo { get; set; }

    /// <summary>Directory gh runs in. Defaults to the process working directory.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Maximum number of PRs to request.</summary>
    public int Limit { get; set; } = 30;

    /// <summary>How often the background refresh runs.</summary>
    public int RefreshSeconds { get; set; } = 60;
}
