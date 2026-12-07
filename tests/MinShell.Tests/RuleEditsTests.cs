using MinShell.Rules;

namespace MinShell.Tests;

public class RuleEditsTests
{
    private static WindowRule R(string? process, string? cls = null, string? title = null, string? name = null, int? ws = null)
        => new() { Name = name, Match = new RuleMatch { Process = process, Class = cls, Title = title }, Workspace = ws };

    [Fact]
    public void FromWindow_BuildsRuleFromFactsAndState()
    {
        var rule = RuleEdits.FromWindow(new WindowFacts("slack", "Chrome_WidgetWin_1", "General"), 3, 2, true);

        Assert.Equal("slack (Chrome_WidgetWin_1)", rule.Name);
        Assert.Equal("slack", rule.Match.Process);
        Assert.Equal("Chrome_WidgetWin_1", rule.Match.Class);
        Assert.Null(rule.Match.Title);
        Assert.Equal(3, rule.Workspace);
        Assert.Equal(MonitorSelector.At(2), rule.Monitor);
        Assert.True(rule.Sticky);
        Assert.Null(rule.Snap);
        Assert.False(rule.Maximize);
        Assert.False(rule.Ignore);
    }

    [Fact]
    public void Remember_InsertsAtTop()
    {
        var existing = new List<WindowRule> { R("a"), R("b") };

        var result = RuleEdits.Remember(existing, R("c", "K", ws: 4));

        Assert.Equal(["c", "a", "b"], result.Select(r => r.Match.Process));
    }

    [Fact]
    public void Remember_ReplacesSameProcessAndClass_IgnoringCaseAndExe()
    {
        var existing = new List<WindowRule> { R("other"), R("Slack.exe", "CLS", ws: 1), R("slack", "cls", ws: 2) };

        var result = RuleEdits.Remember(existing, R("slack", "Cls", ws: 5));

        Assert.Equal(2, result.Count);
        Assert.Equal(5, result[0].Workspace);
        Assert.Equal("other", result[1].Match.Process);
    }

    [Fact]
    public void Remember_KeepsRulesWithSameProcessAndClassButATitle()
    {
        var withTitle = R("slack", "cls", title: "General");
        var existing = new List<WindowRule> { withTitle, R("slack", "cls") };

        var result = RuleEdits.Remember(existing, R("slack", "cls", ws: 9));

        Assert.Equal(2, result.Count);
        Assert.Equal(9, result[0].Workspace);
        Assert.Same(withTitle, result[1]);
    }

    [Fact]
    public void Remember_KeepsRulesWithDifferentClass()
    {
        var result = RuleEdits.Remember([R("slack", "one")], R("slack", "two"));

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Remember_DoesNotMutateInput()
    {
        var existing = new List<WindowRule> { R("slack", "cls") };

        RuleEdits.Remember(existing, R("slack", "cls", ws: 2));

        Assert.Single(existing);
        Assert.Null(existing[0].Workspace);
    }

    [Fact]
    public void Forget_RemovesExactProcessAndClass_KeepsOthersInOrder()
    {
        var keepTitle = R("slack", "cls", title: "x");
        var rules = new List<WindowRule> { R("a"), R("Slack", "CLS"), keepTitle, R("slack", "other"), R("slack.exe", "cls") };

        var result = RuleEdits.Forget(rules, "slack", "cls", out var removed);

        Assert.Equal(2, removed);
        Assert.Equal(3, result.Count);
        Assert.Equal("a", result[0].Match.Process);
        Assert.Same(keepTitle, result[1]);
        Assert.Equal("other", result[2].Match.Class);
    }

    [Fact]
    public void Forget_NothingMatching_ReturnsSameContentsAndZero()
    {
        var rules = new List<WindowRule> { R("a"), R("b") };

        var result = RuleEdits.Forget(rules, "zzz", "k", out var removed);

        Assert.Equal(0, removed);
        Assert.Equal(2, result.Count);
        Assert.Equal(2, rules.Count);
    }

    [Fact]
    public void Forget_DoesNotMutateInput()
    {
        var rules = new List<WindowRule> { R("slack", "cls") };

        RuleEdits.Forget(rules, "slack", "cls", out _);

        Assert.Single(rules);
    }
}
