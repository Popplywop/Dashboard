namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class AltTabTests(ShellFixture shell)
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);

    [E2EFact]
    public void AltTab_SwitchesBetweenTwoWindowsOfTheActiveWorkspace_WithoutLeavingIt()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-tab-a", 100, 100);
        var b = shell.StartTestWindow("E2E-tab-b", 650, 100);
        try
        {
            a.Focus();
            AltTab();
            Wait.Until(() => b.IsForeground, T, "alt+tab from A brings B to the foreground");
            Assert.Equal(8, shell.ActiveWorkspace());

            AltTab();
            Wait.Until(() => a.IsForeground, T, "alt+tab from B brings A back");
            Assert.Equal(8, shell.ActiveWorkspace());
        }
        finally { shell.Close(a); shell.Close(b); }
    }

    [E2EFact]
    public void AltTab_NeverBringsUpAWindowOfAnotherWorkspace()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var a = shell.StartTestWindow("E2E-tab2-a", 100, 100);
        var b = shell.StartTestWindow("E2E-tab2-b", 650, 100);
        var c = shell.StartTestWindow("E2E-tab2-c", 300, 300);
        try
        {
            c.Focus();
            Win32.Combo("win+shift+9"); // c now lives on workspace 9, hidden
            Wait.Until(() => !c.IsVisible, T, "C moved to workspace 9");
            a.Focus();

            AltTab();
            Wait.Until(() => b.IsForeground, T, "alt+tab reaches B");
            Wait.Stays(() => !c.IsVisible && !c.IsForeground && shell.ActiveWorkspace() == 8, TimeSpan.FromSeconds(1),
                "C on workspace 9 stays hidden and never gets the foreground");
        }
        finally { shell.Close(a); shell.Close(b); shell.Close(c); }
    }

    /// <summary>Native switcher: hold alt, tap tab, release alt. Alt is released even if sending fails.</summary>
    private static void AltTab()
    {
        Win32.KeyDown("alt");
        try
        {
            Thread.Sleep(100); // pacing so the switcher sees alt held before tab, not a wait for a result
            Win32.KeyDown("tab");
            Win32.KeyUp("tab");
            Thread.Sleep(300);
        }
        finally { Win32.KeyUp("alt"); }
    }
}
