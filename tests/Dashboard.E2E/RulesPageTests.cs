using System.Text.Json;

namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class RulesPageTests(ShellFixture shell) : IAsyncLifetime
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);
    private CdpPage? _page;
    private TestWindow? _window;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (!E2E.Enabled) return;
        if (_page is not null) await _page.DisposeAsync();
        // The view toggles with the same command; it must end hidden for the next test and for the user.
        if (ViewVisible()) { shell.Ipc("view rules"); Wait.Until(() => !ViewVisible(), T, "rules view hides"); }
        if (_window is not null) shell.Close(_window);
        shell.ResetRules();
    }

    private bool ViewVisible() => Win32.TopLevelWindows().Any(h =>
        Win32.ProcessId(h) == shell.AppProcess.Id && Win32.Title(h) == "Window rules" && Win32.IsVisible(h));

    private static string Rule(string name, string title, int workspace) =>
        $$"""{ "name": "{{name}}", "match": { "title": "{{title}}" }, "workspace": {{workspace}} }""";

    private static string Rules(params string[] rules) => "{ \"rules\": [ " + string.Join(", ", rules) + " ] }";

    /// <summary>Shows the view, connects, and reloads the page so no edit state of an earlier test survives.</summary>
    private async Task<CdpPage> OpenAsync()
    {
        shell.Ipc("view rules");
        Wait.Until(ViewVisible, T, "rules view becomes visible");
        _page = await CdpPage.ConnectAsync(shell.DevToolsPort, "/views/rules/", TimeSpan.FromSeconds(15));
        await _page.ReloadAsync("document.querySelector('#status') && document.querySelector('#status').textContent !== ''");
        return _page;
    }

    private const string NameInputs = "[...document.querySelectorAll('#rules-list .rule__head input')]";

    private static string FieldInput(int rule, string label) =>
        $"Array.from([...document.querySelectorAll('#rules-list .rule')][{rule}].querySelectorAll('label.field'))" +
        $".find(l => l.firstChild && l.firstChild.textContent.trim() === '{label}').querySelector('input')";

    private static async Task<List<string>> RuleNamesAsync(CdpPage page)
        => (await page.EvaluateAsync($"{NameInputs}.map(i => i.value)")).EnumerateArray().Select(e => e.GetString()!).ToList();

    private List<JsonElement> ReadRules()
    {
        using var doc = Json.ParseLenient(File.ReadAllText(shell.RulesPath));
        return Json.Prop(doc.RootElement, "rules").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    [E2EFact]
    public async Task OpeningTheView_SavesTheViewLayoutInTheConfigFolderOnly()
    {
        await OpenAsync();

        Wait.Until(() => File.Exists(Path.Combine(shell.ConfigDir, "views.json")), T, "views.json written into the isolated config folder");
    }

    [E2EFact]
    public async Task RulesPage_ListsTheCurrentRules()
    {
        shell.SetRules(Rules(Rule("E2E page A", "^a$", 5), Rule("E2E page B", "^b$", 6)), 2);

        var page = await OpenAsync();

        await page.WaitForAsync($"{NameInputs}.map(i => i.value).join('|') === 'E2E page A|E2E page B'", T, "both rule names are listed");
    }

    [E2EFact]
    public async Task HandEditOfRulesJson_AppearsWithoutRefreshing()
    {
        shell.SetRules(Rules(Rule("E2E page A", "^a$", 5)), 1);
        var page = await OpenAsync();
        await page.WaitForAsync($"{NameInputs}.length === 1", T, "one rule listed");

        shell.SetRules(Rules(Rule("E2E page A", "^a$", 5), Rule("E2E hand edit", "^c$", 6)), 2);

        await page.WaitForAsync($"{NameInputs}.map(i => i.value).join('|') === 'E2E page A|E2E hand edit'", T, "hand-edited rule shows up");
    }

    [E2EFact]
    public async Task HandEditWithUnsavedEdits_ShowsAWarningInsteadOfReloading()
    {
        shell.SetRules(Rules(Rule("E2E page A", "^a$", 5)), 1);
        var page = await OpenAsync();
        await page.WaitForAsync($"{NameInputs}.length === 1", T, "one rule listed");
        await page.SetValueByExpressionAsync($"{NameInputs}[0]", "typed by the user");

        shell.SetRules(Rules(Rule("E2E hand edit", "^c$", 6)), 1);

        await page.WaitForAsync("document.querySelector('#status').textContent.includes('rules.json changed outside this page')", T, "warning is shown");
        Assert.Equal(["typed by the user"], await RuleNamesAsync(page));
    }

    [E2EFact]
    public async Task Save_WithAnInvalidWorkspace_ShowsErrorsAndWritesNothing()
    {
        shell.SetRules(Rules(Rule("E2E page A", "^a$", 5)), 1);
        var before = File.ReadAllBytes(shell.RulesPath);
        var page = await OpenAsync();
        await page.WaitForAsync($"{NameInputs}.length === 1", T, "one rule listed");
        await page.SetValueByExpressionAsync(FieldInput(0, "Workspace"), "99");

        await page.ClickAsync("#save");

        await page.WaitForAsync("!document.querySelector('#errors').hidden && document.querySelectorAll('#errors li').length > 0", T, "errors are listed");
        Wait.Stays(() => File.ReadAllBytes(shell.RulesPath).SequenceEqual(before), TimeSpan.FromSeconds(1), "rules.json is unchanged");
    }

    [E2EFact]
    public async Task Save_WithAValidEdit_WritesRulesJson()
    {
        shell.SetRules(Rules(Rule("E2E page A", "^a$", 5)), 1);
        var page = await OpenAsync();
        await page.WaitForAsync($"{NameInputs}.length === 1", T, "one rule listed");
        await page.SetValueByExpressionAsync(FieldInput(0, "Workspace"), "7");

        await page.ClickAsync("#save");

        Wait.Until(() =>
        {
            var rules = ReadRules();
            return rules.Count == 1 && Json.Prop(rules[0], "workspace").ValueKind == JsonValueKind.Number && Json.Prop(rules[0], "workspace").GetInt32() == 7;
        }, T, "rules.json holds workspace 7");
    }

    [E2EFact]
    public async Task RememberButton_AddsARuleForThatWindow()
    {
        using var _ = shell.UseScratchWorkspace(8);
        _window = shell.StartTestWindow("E2E-page-remember", 100, 100);
        var page = await OpenAsync();
        await page.ClickAsync("#refresh-windows");
        const string row = "[...document.querySelectorAll('#windows-body tr')].find(r => r.children[2] && r.children[2].textContent === 'E2E-page-remember')";
        await page.WaitForAsync(row, T, "the test window is listed");

        await page.EvaluateAsync($"{row}.querySelector('button').click()");

        Wait.Until(() => ReadRules().Any(r =>
            Json.Prop(Json.Prop(r, "match"), "process").GetString()?.StartsWith("DashboardTestWindow", StringComparison.OrdinalIgnoreCase) == true),
            T, "rules.json gets a rule for DashboardTestWindow");
    }
}
