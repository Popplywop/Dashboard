namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class LauncherTests(ShellFixture shell)
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);

    private bool LauncherVisible() => Win32.TopLevelWindows().Any(h =>
        Win32.ProcessId(h) == shell.AppProcess.Id && Win32.Title(h) == "Launcher" && Win32.IsVisible(h));

    [E2EFact]
    public async Task WinSpace_ShowsTheLauncherWithTheSearchBoxFocused_AndEscHidesIt()
    {
        await using var page = await CdpPage.ConnectAsync(shell.DevToolsPort, "/views/launcher/", TimeSpan.FromSeconds(15));
        try
        {
            Win32.Combo("win+space");

            Wait.Until(LauncherVisible, T, "launcher window becomes visible");
            await page.WaitForAsync("document.activeElement && document.activeElement.id === 'query' && document.hasFocus()", T,
                "search box is the focused element of a focused page");

            Win32.Combo("esc");
            Wait.Until(() => !LauncherVisible(), T, "Esc hides the launcher");
        }
        finally
        {
            // Never leave the launcher open on the user's desktop.
            if (LauncherVisible()) { Win32.Combo("esc"); Wait.Until(() => !LauncherVisible(), T, "launcher closes"); }
        }
    }
}
