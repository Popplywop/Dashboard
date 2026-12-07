namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class WorkspaceKeyTests(ShellFixture shell)
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);

    [E2EFact]
    public void WinNumber_HidesWindowsOfTheOldWorkspace_AndShowsThemAgain()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-ws-a", 100, 100);
        var b = shell.StartTestWindow("E2E-ws-b", 650, 100);
        try
        {
            Win32.Combo("win+9");
            Wait.Until(() => !a.IsVisible && !b.IsVisible, T, "win+9 hides workspace 8 windows");
            Assert.Equal(9, shell.ActiveWorkspace());

            Win32.Combo("win+8");
            Wait.Until(() => a.IsVisible && b.IsVisible, T, "win+8 shows workspace 8 windows again");
            Assert.Equal(8, shell.ActiveWorkspace());
        }
        finally { shell.Close(a); shell.Close(b); }
    }

    [E2EFact]
    public void WinShiftNumber_MovesTheFocusedWindowToThatWorkspace()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-mv-a", 100, 100);
        var b = shell.StartTestWindow("E2E-mv-b", 650, 100);
        try
        {
            a.Focus();
            Win32.Combo("win+shift+9");

            Wait.Until(() => !a.IsVisible, T, "moved window is hidden on workspace 8");
            Assert.True(b.IsVisible);
            Assert.Equal(8, shell.ActiveWorkspace());
            Wait.Until(() => shell.WorkspaceOf(a) == 9, T, "shell reports the window on workspace 9");

            Win32.Combo("win+9");
            Wait.Until(() => a.IsVisible && !b.IsVisible, T, "workspace 9 shows the moved window only");
        }
        finally { shell.Close(a); shell.Close(b); }
    }

    [E2EFact]
    public void WinCtrlRight_SwitchesToTheNextWorkspace()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-next-a", 100, 100);
        try
        {
            Win32.Combo("win+ctrl+right");

            shell.WaitForWorkspace(9);
            Wait.Until(() => !a.IsVisible, T, "workspace 8 window hidden after switching to 9");
        }
        finally { shell.Close(a); }
    }

    [E2EFact]
    public void WinCtrlLeft_SwitchesToThePreviousWorkspace()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-prev-a", 100, 100);
        try
        {
            Win32.Combo("win+ctrl+left");

            shell.WaitForWorkspace(7);
            Wait.Until(() => !a.IsVisible, T, "workspace 8 window hidden after switching to 7");

            Win32.Combo("win+ctrl+right");
            shell.WaitForWorkspace(8);
            Wait.Until(() => a.IsVisible, T, "window visible again on workspace 8");
        }
        finally { shell.Close(a); }
    }
}
