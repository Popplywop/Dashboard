namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class StickyTests(ShellFixture shell)
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);

    [E2EFact]
    public void WinAltS_MakesTheFocusedWindowVisibleOnOtherWorkspaces()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-sticky", 100, 100);
        try
        {
            a.Focus();
            Win32.Combo("win+alt+s");
            Wait.Until(() => shell.IsSticky(a), T, "shell reports the window sticky");

            Win32.Combo("win+9");
            shell.WaitForWorkspace(9);
            Wait.Stays(() => a.IsVisible, TimeSpan.FromSeconds(1), "sticky window stays visible on workspace 9");
        }
        finally { shell.Close(a); }
    }

    [E2EFact]
    public void MoveToWorkspace_ClearsSticky()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-sticky-clear", 100, 100);
        try
        {
            a.Focus();
            Win32.Combo("win+alt+s");
            Wait.Until(() => shell.IsSticky(a), T, "window is sticky");

            // move-to-workspace acts on the focused window.
            a.Focus();
            shell.Ipc("move-to-workspace 9");

            Wait.Until(() => !shell.IsSticky(a), T, "sticky cleared by move-to-workspace");
            Wait.Until(() => !a.IsVisible, T, "window now lives hidden on workspace 9");
            Assert.Equal(9, shell.WorkspaceOf(a));
        }
        finally { shell.Close(a); }
    }
}
