using System.Text.RegularExpressions;

namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class SmokeTests(ShellFixture shell)
{
    [E2EFact]
    public async Task AppRunsWithIsolatedConfig()
    {
        Assert.False(string.IsNullOrWhiteSpace(shell.Ipc("list-commands")));
        Assert.True(File.Exists(shell.ConfigPath));

        // The line is logged at startup, before the fixture created its tail, so read the whole file for it.
        var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MinShell", "logs", $"minshell-{DateTime.Now:yyyyMMdd}.log");
        using (var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(fs))
            Assert.Contains($"Config directory override: {shell.ConfigDir}", await reader.ReadToEndAsync());

        await Wait.UntilAsync(async () => (await shell.BarPage.EvaluateAsync("document.readyState")).GetString() == "complete",
            TimeSpan.FromSeconds(10), "bar page finished loading");

        var state = await shell.ShellApiAsync("bar/state");
        Assert.Equal(9, state.GetProperty("workspaces").GetArrayLength());
    }

    [E2EFact]
    public async Task TestWindowIsManaged()
    {
        using var _ = shell.UseScratchWorkspace(8);
        var window = shell.StartTestWindow("E2E-smoke", 100, 100);
        try
        {
            await Wait.UntilAsync(async () =>
            {
                var windows = await shell.ShellApiAsync("windows");
                return windows.EnumerateArray().Any(w =>
                    w.GetProperty("process").GetString()!.StartsWith("DashboardTestWindow", StringComparison.OrdinalIgnoreCase)
                    && w.GetProperty("title").GetString() == "E2E-smoke");
            }, TimeSpan.FromSeconds(10), "test window listed by /api/windows");
        }
        finally
        {
            shell.Close(window);
        }
    }
}
