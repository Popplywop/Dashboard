using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dashboard.E2E;

[Trait("Category", "E2E")]
[Collection("Shell")]
public sealed class RuleTests(ShellFixture shell) : IDisposable
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(5);
    private readonly List<TestWindow> _windows = [];

    // Whatever a test did to rules.json, the next one starts from none.
    public void Dispose()
    {
        foreach (var w in _windows) shell.Close(w);
        if (E2E.Enabled) shell.ResetRules();
    }

    private TestWindow Start(string title, int x = 100, int y = 100, bool waitVisible = false, bool waitManaged = true)
    {
        var w = shell.StartTestWindow(title, x, y, waitVisible: waitVisible, waitManaged: waitManaged);
        _windows.Add(w);
        return w;
    }

    private static string Rule(string title, string body) => $$"""{ "name": "{{title}}", "match": { "title": "^{{title}}$" }, {{body}} }""";
    private static string Rules(params string[] rules) => "{ \"rules\": [ " + string.Join(", ", rules) + " ] }";

    [E2EFact]
    public void WorkspaceRule_SendsANewWindowToThatWorkspace()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("E2E-rule-ws", "\"workspace\": 9")), 1);

        var w = Start("E2E-rule-ws");

        Wait.Until(() => !w.IsVisible && shell.WorkspaceOf(w) == 9, T, "window hidden on workspace 9");
        shell.Ipc("workspace 9");
        Wait.Until(() => w.IsVisible, T, "window visible once workspace 9 is active");
    }

    [E2EFact]
    public void SnapRule_SnapsANewWindow()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("E2E-rule-snap", "\"snap\": \"right\"")), 1);

        var w = Start("E2E-rule-snap", waitVisible: true);

        var work = Win32.WorkArea(w.Hwnd);
        Wait.Until(() => Geometry.IsRightHalf(w.Rect, work), T, $"window snapped right (work area {work}, window {w.Rect})");
    }

    [E2EFact]
    public void MaximizeRule_MaximizesANewWindow()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("E2E-rule-max", "\"maximize\": true")), 1);

        var w = Start("E2E-rule-max", waitVisible: true);

        Wait.Until(() => w.IsZoomed, T, "window maximized");
    }

    [E2EFact]
    public void IgnoreRule_LeavesTheWindowVisibleOnEveryWorkspace()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("E2E-rule-ignore", "\"ignore\": true")), 1);
        var w = Start("E2E-rule-ignore", waitVisible: true, waitManaged: false);

        shell.Ipc("workspace 9");
        shell.WaitForWorkspace(9);

        Wait.Stays(() => w.IsVisible, TimeSpan.FromSeconds(1), "ignored window is not hidden by the workspace switch");
    }

    [E2EFact]
    public void IgnoreRule_KeepsTheWindowOutOfTheManagedList()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("E2E-rule-ignore2", "\"ignore\": true")), 1);
        var w = Start("E2E-rule-ignore2", waitVisible: true, waitManaged: false);
        var other = Start("E2E-rule-ignore2-control", 600, 100, waitVisible: true);

        Wait.Until(() => shell.ManagedWindow(other) is not null, T, "a window without a rule is managed");
        Assert.Null(shell.ManagedWindow(w));
    }

    [E2EFact]
    public void StickyRule_KeepsANewWindowVisibleOnOtherWorkspaces()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("E2E-rule-sticky", "\"sticky\": true")), 1);
        var w = Start("E2E-rule-sticky", waitVisible: true);
        Wait.Until(() => shell.IsSticky(w), T, "shell reports the window sticky");

        shell.Ipc("workspace 9");
        shell.WaitForWorkspace(9);

        Wait.Stays(() => w.IsVisible, TimeSpan.FromSeconds(1), "sticky window stays visible on workspace 9");
    }

    [E2EFact]
    public void TitleRule_AppliesWhenTheTitleIsSetAfterTheWindowAppeared()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("E2E-rule-late", "\"workspace\": 9")), 1);
        var w = Start("E2E-rule-tmp", waitVisible: true);
        Wait.Until(() => shell.ManagedWindow(w) is not null, T, "window is managed under its first title");
        Assert.True(w.IsVisible);

        w.SetTitle("E2E-rule-late");

        Wait.Until(() => !w.IsVisible && shell.WorkspaceOf(w) == 9, T, "window moved to workspace 9 after the title changed");
    }

    [E2EFact]
    public void ProcessRule_MatchesByProcessName()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules("""{ "rules": [ { "name": "by process", "match": { "process": "DashboardTestWindow" }, "workspace": 9 } ] }""", 1);

        var w = Start("E2E-rule-proc");

        Wait.Until(() => !w.IsVisible && shell.WorkspaceOf(w) == 9, T, "window hidden on workspace 9");
    }

    [E2EFact]
    public void EditingRulesJson_AppliesToTheNextNewWindowWithoutRestart()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("E2E-rule-hot1", "\"workspace\": 9")), 1);
        var first = Start("E2E-rule-hot1");
        Wait.Until(() => shell.WorkspaceOf(first) == 9, T, "first rule applied");

        shell.SetRules(Rules(Rule("E2E-rule-hot2", "\"workspace\": 7")), 1);
        var second = Start("E2E-rule-hot2");

        Wait.Until(() => shell.WorkspaceOf(second) == 7 && !second.IsVisible, T, "edited rule applied: window on workspace 7");
    }

    [E2EFact]
    public void BrokenRulesJson_KeepsThePreviousRulesAndLogsAnError()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("E2E-rule-keep", "\"workspace\": 9")), 1);

        var tail = shell.NewLogTail();
        File.WriteAllText(shell.RulesPath, "{ \"rules\": [ { broken");
        tail.WaitFor(new Regex(@"\[ERR\] \[Rules\].*keeping previous rules"), T);

        var w = Start("E2E-rule-keep");
        Wait.Until(() => !w.IsVisible && shell.WorkspaceOf(w) == 9, T, "previous rule still applies: window on workspace 9");
    }

    [E2EFact]
    public void ApplyRules_ReappliesASnapAfterTheWindowWasMoved()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("E2E-rule-apply", "\"snap\": \"right\"")), 1);
        var w = Start("E2E-rule-apply", waitVisible: true);
        var work = Win32.WorkArea(w.Hwnd);
        Wait.Until(() => Geometry.IsRightHalf(w.Rect, work), T, "rule snapped the window right");
        w.Focus();
        Win32.Combo("win+alt+shift+left");
        Wait.Until(() => Geometry.IsLeftHalf(w.Rect, work), T, "window moved to the left half by hand");

        shell.Ipc("apply-rules");

        Wait.Until(() => Geometry.IsRightHalf(w.Rect, work), T, "apply-rules snapped it right again");
    }

    [E2EFact]
    public void RememberWindow_WritesARuleForTheFocusedWindowAtTheTop_WithoutDuplicates()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("something else", "\"workspace\": 3")), 1);
        var w = Start("E2E-remember", waitVisible: true);
        Wait.Until(() => shell.ManagedWindow(w) is not null, T, "window is managed");

        w.Focus();
        var tail = shell.NewLogTail();
        shell.Ipc("remember-window");
        tail.WaitFor(new Regex(@"Remembered DashboardTestWindow"), T);

        var rules = ReadRules();
        Assert.Equal(2, rules.Count);
        Assert.StartsWith("DashboardTestWindow", Json.Prop(Json.Prop(rules[0], "match"), "process").GetString(), StringComparison.OrdinalIgnoreCase);

        w.Focus();
        tail = shell.NewLogTail();
        shell.Ipc("remember-window");
        tail.WaitFor(new Regex(@"Remembered DashboardTestWindow"), T);

        Assert.Equal(2, ReadRules().Count);
    }

    [E2EFact]
    public void ForgetWindow_RemovesTheRuleOfTheFocusedWindow()
    {
        using var _ = shell.UseScratchWorkspace(8);
        shell.SetRules(Rules(Rule("something else", "\"workspace\": 3")), 1);
        var w = Start("E2E-forget", waitVisible: true);
        Wait.Until(() => shell.ManagedWindow(w) is not null, T, "window is managed");
        w.Focus();
        var tail = shell.NewLogTail();
        shell.Ipc("remember-window");
        tail.WaitFor(new Regex(@"Remembered DashboardTestWindow"), T);
        Assert.Equal(2, ReadRules().Count);

        w.Focus();
        tail = shell.NewLogTail();
        shell.Ipc("forget-window");
        tail.WaitFor(new Regex(@"Forgot 1 rule\(s\) for DashboardTestWindow"), T);

        var rules = ReadRules();
        Assert.Single(rules);
        Assert.Equal("something else", Json.Prop(rules[0], "name").GetString());
    }

    private List<JsonElement> ReadRules()
    {
        // Hand-written rules.json may carry comments; the app's own writes do not, but parse leniently for both.
        using var doc = Json.ParseLenient(File.ReadAllText(shell.RulesPath));
        return Json.Prop(doc.RootElement, "rules").EnumerateArray().Select(e => e.Clone()).ToList();
    }
}
