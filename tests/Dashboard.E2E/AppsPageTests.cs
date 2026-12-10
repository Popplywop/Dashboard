using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class AppsPageTests(ShellFixture shell) : IAsyncLifetime
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(10);
    private const string Title = "E2E apps tile";
    private CdpPage? _page;
    private string? _originalConfig;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (!E2E.Enabled) return;
        if (_page is not null) await _page.DisposeAsync();
        if (ViewVisible()) { shell.Ipc("view apps"); Wait.Until(() => !ViewVisible(), T, "apps view hides"); }
        // The launched window is not one StartTestWindow made, so the fixture does not know to close it.
        foreach (var hwnd in Win32.TopLevelWindows().Where(h => Win32.Title(h) == Title))
            try { Process.GetProcessById((int)Win32.ProcessId(hwnd)).Kill(true); } catch { /* already gone */ }
        if (_originalConfig is not null) File.WriteAllText(shell.ConfigPath, _originalConfig);
    }

    private bool ViewVisible() => Win32.TopLevelWindows().Any(h =>
        Win32.ProcessId(h) == shell.AppProcess.Id && Win32.Title(h) == "Apps" && Win32.IsVisible(h));

    /// <summary>Lists the test window helper in config.json's apps section, keeping every other setting.</summary>
    private void ConfigureApps()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "DashboardTestWindow.exe");
        _originalConfig = File.ReadAllText(shell.ConfigPath);
        var root = JsonNode.Parse(_originalConfig)!.AsObject();
        root["apps"] = new JsonObject
        {
            ["items"] = new JsonArray(new JsonObject
            {
                ["path"] = exe,
                ["name"] = "E2E tile",
                ["args"] = $"--title \"{Title}\" --x 200 --y 200",
            }),
        };
        File.WriteAllText(shell.ConfigPath, root.ToJsonString());
    }

    private async Task<CdpPage> OpenAsync()
    {
        shell.Ipc("view apps");
        Wait.Until(ViewVisible, T, "apps view becomes visible");
        _page = await CdpPage.ConnectAsync(shell.DevToolsPort, "/views/apps/", TimeSpan.FromSeconds(15));
        return _page;
    }

    private const string TileNames = "[...document.querySelectorAll('#grid .app__name')].map(e => e.textContent)";

    [E2EFact]
    public async Task ConfigEdit_ShowsTile_AndClickingItStartsTheProgramWithItsArgs()
    {
        var page = await OpenAsync();

        ConfigureApps();
        // No reload: the page refetches on the apps.changed push sent after config.json is reloaded.
        await page.WaitForAsync($"{TileNames}.includes('E2E tile')", T, "the configured app appears");
        await page.ClickAsync("#grid .app");

        Wait.Until(() => Win32.TopLevelWindows().Any(h => Win32.Title(h) == Title), T, "the program starts with its --title argument");
        await page.WaitForAsync("document.querySelector('#status').textContent === 'Started E2E tile'", T, "status reports the launch");
    }

    [E2EFact]
    public async Task LaunchWithUnknownId_Is404()
    {
        var page = await OpenAsync();

        var status = await page.EvaluateAsync(
            "fetch('/api/apps/launch', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ id: 'C:/Windows/notepad.exe' }) }).then(r => r.status)");

        Assert.Equal(404, status.GetInt32());
    }
}
