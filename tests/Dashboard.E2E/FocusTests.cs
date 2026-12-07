namespace Dashboard.E2E;

/// <summary>
/// When the active workspace has no window left to focus, focus must not stay on a window the shell just hid:
/// keystrokes would go to an invisible window. It goes to the desktop instead, as Windows does after the last
/// window closes.
/// </summary>
[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class FocusTests(ShellFixture shell)
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);

    // Progman/WorkerW: explorer's desktop. "MinShell Desktop": Dashboard's own desktop window in shell mode.
    private static bool IsDesktop(IntPtr h)
    {
        var cls = Win32.ClassName(h);
        return cls is "Progman" or "WorkerW" || Win32.Title(h) == "MinShell Desktop";
    }

    private static string Describe(IntPtr h) => $"0x{h.ToInt64():X} '{Win32.Title(h)}' [{Win32.ClassName(h)}]";

    [E2EFact]
    public void MovingTheOnlyWindowAway_FocusesTheDesktop()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-focus-move", 200, 200);
        try
        {
            a.Focus();
            Win32.Combo("win+shift+9");

            Wait.Until(() => !a.IsVisible, T, "moved window is hidden");
            Wait.Until(() => IsDesktop(Win32.Foreground()), T,
                $"focus goes to the desktop (foreground is {Describe(Win32.Foreground())})");
            Assert.Equal(8, shell.ActiveWorkspace());
        }
        finally { shell.Close(a); }
    }

    [E2EFact]
    public void SwitchingToAnEmptyWorkspace_FocusesTheDesktop()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-focus-switch", 200, 200);
        try
        {
            a.Focus();
            Win32.Combo("win+9");

            shell.WaitForWorkspace(9);
            Wait.Until(() => !a.IsVisible, T, "workspace 8 window is hidden");
            Wait.Until(() => IsDesktop(Win32.Foreground()), T,
                $"focus goes to the desktop (foreground is {Describe(Win32.Foreground())})");
        }
        finally { shell.Close(a); }
    }
}
