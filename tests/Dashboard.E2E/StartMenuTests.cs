namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class StartMenuTests(ShellFixture shell)
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);

    [E2EFact]
    public void BoundWinCombo_DoesNotOpenStart()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-start-a", 100, 100);
        try
        {
            a.Focus();
            Win32.Combo("win+alt+c");

            Wait.Until(() => Geometry.IsCentered(a.Rect, Win32.WorkArea(a.Hwnd), 0.6, 0.7), T, "the bound combo ran (window centred)");
            Wait.Stays(() => !StartMenu.IsOpen(), TimeSpan.FromSeconds(1.5), "Start/Search is not the foreground window");
        }
        finally { CloseStart(); shell.Close(a); }
    }

    [E2EFact]
    public void BoundWinCombo_DoesNotOpenStart_WhenWinIsReleasedBeforeTheOtherKeys()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-start-b", 100, 100);
        try
        {
            a.Focus();
            // win down, alt down, c down, win up, c up, alt up
            Win32.KeyDown("win"); Win32.KeyDown("alt"); Win32.KeyDown("c");
            Thread.Sleep(60); // hold time of the chord
            Win32.KeyUp("win"); Win32.KeyUp("c"); Win32.KeyUp("alt");

            Wait.Until(() => Geometry.IsCentered(a.Rect, Win32.WorkArea(a.Hwnd), 0.6, 0.7), T, "the bound combo ran (window centred)");
            Wait.Stays(() => !StartMenu.IsOpen(), TimeSpan.FromSeconds(1.5), "Start/Search is not the foreground window");
        }
        finally { CloseStart(); shell.Close(a); }
    }

    [E2EFact]
    public void PlainWinTap_StillOpensStart()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-start-c", 100, 100);
        try
        {
            a.Focus();
            Win32.Combo("win");

            Wait.Until(StartMenu.IsOpen, T, "Start becomes the foreground window");
        }
        finally { CloseStart(); shell.Close(a); }
    }

    /// <summary>Leaves no Start menu behind for the next test.</summary>
    private static void CloseStart()
    {
        if (!StartMenu.IsOpen()) return;
        Win32.Combo("esc");
        Wait.Until(() => !StartMenu.IsOpen(), TimeSpan.FromSeconds(5), "Start closes after Esc");
    }
}
