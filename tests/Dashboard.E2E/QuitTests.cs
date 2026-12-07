namespace Dashboard.E2E;

/// <summary>Own collection and fixture: this test quits the app, which must not take the shared instance down.</summary>
[CollectionDefinition("ShellQuit", DisableParallelization = true)]
public sealed class ShellQuitCollection : ICollectionFixture<ShellFixture>;

[Trait("Category", "E2E")]
[Collection("ShellQuit")]
public sealed class QuitTests(ShellFixture shell)
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);

    [E2EFact]
    public void Quit_ShowsEveryHiddenWindow_AndRemovesTheRecoveryFiles()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinShell");
        string[] stateFiles = ["hidden-windows.json", "taskbar-state.json", "workarea-state.json"];

        shell.Ipc("workspace 8");
        shell.WaitForWorkspace(8);
        var onActive = shell.StartTestWindow("E2E-quit-visible", 100, 100);
        var onOther = shell.StartTestWindow("E2E-quit-hidden", 650, 100);
        onOther.Focus();
        shell.Ipc("move-to-workspace 9");
        Wait.Until(() => !onOther.IsVisible, T, "second window hidden on workspace 9");
        Wait.Until(() => File.Exists(Path.Combine(local, "hidden-windows.json")), T, "the app records the hidden window for crash recovery");

        shell.Ipc("quit");

        Wait.Until(() => shell.AppProcess.HasExited, TimeSpan.FromSeconds(15), "app exits after quit");
        Wait.Until(() => onActive.IsVisible && onOther.IsVisible, T, "every test window is visible again");
        foreach (var f in stateFiles)
            Wait.Until(() => !File.Exists(Path.Combine(local, f)), T, $"{f} is gone after a clean exit");
    }
}
