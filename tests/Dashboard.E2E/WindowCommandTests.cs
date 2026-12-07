namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class WindowCommandTests(ShellFixture shell)
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);

    [E2EFact]
    public void WinAltShiftLeft_SnapsTheFocusedWindowToTheLeftHalf()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-snap-l", 300, 300);
        try
        {
            var work = Win32.WorkArea(a.Hwnd);
            a.Focus();
            Win32.Combo("win+alt+shift+left");

            Wait.Until(() => Geometry.IsLeftHalf(a.Rect, work), T, $"window snapped left (work area {work}, window {a.Rect})");
        }
        finally { shell.Close(a); }
    }

    [E2EFact]
    public void WinAltShiftRight_SnapsTheFocusedWindowToTheRightHalf()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-snap-r", 300, 300);
        try
        {
            var work = Win32.WorkArea(a.Hwnd);
            a.Focus();
            Win32.Combo("win+alt+shift+right");

            Wait.Until(() => Geometry.IsRightHalf(a.Rect, work), T, $"window snapped right (work area {work}, window {a.Rect})");
        }
        finally { shell.Close(a); }
    }

    [E2EFact]
    public void WinAltC_CentersTheWindowAtTheConfiguredSize()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-center", 50, 50);
        try
        {
            var work = Win32.WorkArea(a.Hwnd);
            a.Focus();
            Win32.Combo("win+alt+c");

            // 0.6 x 0.7 are the SnapConfig defaults; the fixture config does not change them.
            Wait.Until(() => Geometry.IsCentered(a.Rect, work, 0.6, 0.7), T, $"window centred at 60% x 70% (work area {work}, window {a.Rect})");
        }
        finally { shell.Close(a); }
    }

    [E2EFact]
    public void WinAltF_TogglesMaximize()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-max", 100, 100);
        try
        {
            a.Focus();
            Win32.Combo("win+alt+f");
            Wait.Until(() => a.IsZoomed, T, "window maximized");

            Win32.Combo("win+alt+f");
            Wait.Until(() => !a.IsZoomed, T, "window restored");
        }
        finally { shell.Close(a); }
    }

    [E2EFact]
    public void WinAltLeftAndRight_MoveFocusBetweenSnappedWindows()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var left = shell.StartTestWindow("E2E-focus-l", 300, 300);
        var right = shell.StartTestWindow("E2E-focus-r", 400, 400);
        try
        {
            var work = Win32.WorkArea(left.Hwnd);
            left.Focus();
            Win32.Combo("win+alt+shift+left");
            Wait.Until(() => Geometry.IsLeftHalf(left.Rect, work), T, "first window snapped left");
            right.Focus();
            Win32.Combo("win+alt+shift+right");
            Wait.Until(() => Geometry.IsRightHalf(right.Rect, work), T, "second window snapped right");

            left.Focus();
            Win32.Combo("win+alt+right");
            Wait.Until(() => right.IsForeground, T, "focus right reaches the right window");

            Win32.Combo("win+alt+left");
            Wait.Until(() => left.IsForeground, T, "focus left reaches the left window");
        }
        finally { shell.Close(left); shell.Close(right); }
    }
}
