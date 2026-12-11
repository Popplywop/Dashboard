using System.Text.Json;

namespace Dashboard.E2E;

/// <summary>Always-on-top views (view-pin, the header pin button) and the bar's per-view menu.</summary>
[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class ViewPinTests(ShellFixture shell) : IAsyncLifetime
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(10);
    private CdpPage? _page;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (!E2E.Enabled) return;
        if (_page is not null) await _page.DisposeAsync();
        if (AppsWindow() is { } hwnd && Win32.IsTopMost(hwnd)) shell.Ipc("view-pin apps");
        if (AppsVisible()) { shell.Ipc("view apps"); Wait.Until(() => !AppsVisible(), T, "apps view hides"); }
    }

    private IntPtr? AppsWindow()
    {
        foreach (var h in Win32.TopLevelWindows())
            if (Win32.ProcessId(h) == shell.AppProcess.Id && Win32.Title(h) == "Apps")
                return h;
        return null;
    }

    private bool AppsVisible() => AppsWindow() is { } h && Win32.IsVisible(h);
    private bool AppsTopMost() => AppsWindow() is { } h && Win32.IsTopMost(h);

    private IntPtr ShowApps()
    {
        if (!AppsVisible()) shell.Ipc("view apps");
        Wait.Until(AppsVisible, T, "apps view becomes visible");
        return AppsWindow()!.Value;
    }

    /// <summary>The topMost flag views.json holds for the apps view (false when absent).</summary>
    private bool SavedTopMost()
    {
        var path = Path.Combine(shell.ConfigDir, "views.json");
        if (!File.Exists(path)) return false;
        using var doc = Json.ParseLenient(File.ReadAllText(path));
        foreach (var view in doc.RootElement.GetProperty("views").EnumerateArray())
            if (view.GetProperty("id").GetString() == "apps")
                return view.TryGetProperty("topMost", out var t) && t.ValueKind == JsonValueKind.True;
        return false;
    }

    [E2EFact]
    public void PinCommand_MakesTheViewAlwaysOnTop_AndSavesIt()
    {
        ShowApps();
        Assert.False(AppsTopMost());

        shell.Ipc("view-pin apps");
        Wait.Until(AppsTopMost, T, "apps view becomes always-on-top");
        Wait.Until(SavedTopMost, T, "views.json records the pin");

        shell.Ipc("view-pin apps");
        Wait.Until(() => !AppsTopMost(), T, "apps view is no longer always-on-top");
        Wait.Until(() => !SavedTopMost(), T, "views.json records the unpin");
    }

    [E2EFact]
    public void PinCommand_WithUnknownView_ReportsAnError()
    {
        var answer = shell.Ipc("view-pin nope");
        Assert.Contains("unknown view", answer);
    }

    [E2EFact]
    public async Task HeaderPinButton_TogglesAlwaysOnTop_AndShowsItsState()
    {
        ShowApps();
        _page = await CdpPage.ConnectAsync(shell.DevToolsPort, "/views/apps/", TimeSpan.FromSeconds(15));
        const string Pressed = "document.querySelector('.view-header__pin')?.getAttribute('aria-pressed')";
        await _page.WaitForAsync($"{Pressed} === 'false'", T, "pin button starts unpressed");

        await _page.ClickAsync(".view-header__pin");
        Wait.Until(AppsTopMost, T, "clicking the pin makes the view always-on-top");
        await _page.WaitForAsync($"{Pressed} === 'true'", T, "pin button shows pressed");

        // A pin made elsewhere (keybind, launcher) is reflected in the button too.
        shell.Ipc("view-pin apps");
        Wait.Until(() => !AppsTopMost(), T, "the command unpins");
        await _page.WaitForAsync($"{Pressed} === 'false'", T, "pin button shows unpressed");
    }

    [E2EFact]
    public async Task BarViewsMessage_OpensTheViewsMenu()
    {
        bool MenuOpen() => Win32.TopLevelWindows().Any(h =>
            Win32.ProcessId(h) == shell.AppProcess.Id && Win32.Title(h) == "Dashboard views" && Win32.IsVisible(h));
        Assert.False(MenuOpen());

        // What the views widget sends on click (the default bar layout does not include the widget).
        await shell.BarPage.EvaluateAsync("chrome.webview.postMessage({ type: 'views-menu', x: 20, y: 10 })");
        Wait.Until(MenuOpen, T, "the views menu opens");

        Win32.Combo("esc");
        Wait.Until(() => !MenuOpen(), T, "Escape closes the views menu");
    }
}
