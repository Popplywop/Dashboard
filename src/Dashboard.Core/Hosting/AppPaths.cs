namespace Dashboard.Core.Hosting;

/// <summary>Where the dashboard keeps its own state (view layout, WebView2 profile).</summary>
public static class AppPaths
{
    /// <summary>
    /// <paramref name="configDir"/> when the --Shell:ConfigDir override is set, otherwise %LOCALAPPDATA%\Dashboard.
    /// Keeping everything under the override means an isolated (test) run never touches the user's real state.
    /// </summary>
    public static string DataFolder(string? configDir, string localAppData)
        => configDir ?? Path.Combine(localAppData, "Dashboard");

    public static string ViewStatePath(string? configDir, string localAppData)
        => Path.Combine(DataFolder(configDir, localAppData), "views.json");

    /// <summary>
    /// Under the override too: WebView2 requires every environment that shares a user-data folder to use the same
    /// browser arguments, so a test run with a DevTools port must not share the user's real profile.
    /// </summary>
    public static string WebView2UserDataFolder(string? configDir, string localAppData)
        => Path.Combine(DataFolder(configDir, localAppData), "WebView2");
}
