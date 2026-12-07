using MinShell.Interop;
using MinShell.Rules;

namespace MinShell.Tests;

public class RuleResolverTests
{
    private static readonly IReadOnlyDictionary<string, int> NoLegacy = new Dictionary<string, int>();

    private static WindowFacts Win(string process = "slack") => new(process, "Cls", "Title");

    private static WindowRule Rule(string? process, string? name = null, int? ws = null) => new()
    {
        Name = name, Match = new RuleMatch { Process = process }, Workspace = ws,
    };

    private static RuleOutcome Resolve(IEnumerable<WindowRule> rules, WindowFacts w, IReadOnlyDictionary<string, int>? legacy = null, int count = 9)
        => RuleResolver.Resolve(new RuleSet(rules.ToList()), w, legacy ?? NoLegacy, count);

    [Fact]
    public void NoRuleAndNoLegacy_IsNone()
    {
        var o = Resolve([Rule("other")], Win());

        Assert.Null(o.Rule);
        Assert.Equal("none", o.Source);
        Assert.Null(o.Workspace);
        Assert.False(o.Sticky);
        Assert.False(o.Ignore);
        Assert.Null(o.Monitor);
        Assert.Null(o.Snap);
        Assert.False(o.Maximize);
    }

    [Fact]
    public void None_HasDefaultValues()
    {
        var n = RuleOutcome.None;

        Assert.Null(n.Rule);
        Assert.Equal("none", n.Source);
        Assert.Null(n.Workspace);
    }

    [Fact]
    public void MatchingRule_ConvertsWorkspaceToZeroBased_AndCopiesFields()
    {
        var rule = new WindowRule
        {
            Name = "Slack", Match = new RuleMatch { Process = "slack" }, Workspace = 3, Monitor = MonitorSelector.At(2),
            Sticky = true, Ignore = false, Snap = "right", Maximize = true,
        };

        var o = Resolve([rule], Win());

        Assert.Same(rule, o.Rule);
        Assert.Equal(2, o.Workspace);
        Assert.True(o.Sticky);
        Assert.False(o.Ignore);
        Assert.Equal(MonitorSelector.At(2), o.Monitor);
        Assert.Equal("right", o.Snap);
        Assert.True(o.Maximize);
        Assert.Contains("Slack", o.Source);
    }

    [Fact]
    public void IgnoreRule_IsCopied()
        => Assert.True(Resolve([new WindowRule { Match = new RuleMatch { Process = "slack" }, Ignore = true }], Win()).Ignore);

    [Theory]
    [InlineData(1, 0)]
    [InlineData(5, 4)]
    public void WorkspaceBoundaries_InRange(int ws, int expected)
        => Assert.Equal(expected, Resolve([Rule("slack", ws: ws)], Win(), count: 5).Workspace);

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(0)]
    [InlineData(-1)]
    public void WorkspaceOutOfRange_IsIgnored_ButOtherFieldsApply(int ws)
    {
        var rule = new WindowRule { Match = new RuleMatch { Process = "slack" }, Workspace = ws, Sticky = true, Snap = "left" };

        var o = Resolve([rule], Win(), count: 5);

        Assert.Null(o.Workspace);
        Assert.True(o.Sticky);
        Assert.Equal("left", o.Snap);
        Assert.Same(rule, o.Rule);
    }

    [Fact]
    public void UnnamedRule_SourceUsesOneBasedPosition()
    {
        var o = Resolve([Rule("a"), Rule("b"), Rule("slack", ws: 1)], Win());

        Assert.Contains("rule 3", o.Source, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FirstMatchingRuleWins()
    {
        var o = Resolve([Rule("slack", "first", 1), Rule("slack", "second", 2)], Win());

        Assert.Equal(0, o.Workspace);
        Assert.Contains("first", o.Source);
    }

    [Fact]
    public void MatchingRuleBeatsLegacy_EvenWithoutWorkspace()
    {
        var legacy = new Dictionary<string, int> { ["slack"] = 4 };
        var rule = new WindowRule { Match = new RuleMatch { Process = "slack" }, Sticky = true };

        var o = Resolve([rule], Win(), legacy);

        Assert.Null(o.Workspace);
        Assert.True(o.Sticky);
        Assert.Same(rule, o.Rule);
    }

    [Fact]
    public void MatchingRuleWithWorkspace_BeatsLegacy()
    {
        var legacy = new Dictionary<string, int> { ["slack"] = 4 };

        Assert.Equal(1, Resolve([Rule("slack", ws: 2)], Win(), legacy).Workspace);
    }

    [Fact]
    public void NoRule_FallsBackToLegacy_CaseInsensitiveAndExeStripped()
    {
        var legacy = new Dictionary<string, int> { ["Slack.exe"] = 3 };

        var o = Resolve([Rule("other")], Win("slack"), legacy);

        Assert.Null(o.Rule);
        Assert.Equal(2, o.Workspace);
        Assert.Contains("assignRules", o.Source);
    }

    [Theory]
    [InlineData("SLACK")]
    [InlineData("slack.exe")]
    public void Legacy_MatchesProcessVariants(string process)
        => Assert.Equal(2, Resolve([], Win(process), new Dictionary<string, int> { ["slack"] = 3 }).Workspace);

    [Fact]
    public void Legacy_OtherProcess_DoesNotMatch()
        => Assert.Null(Resolve([], Win("notepad"), new Dictionary<string, int> { ["slack"] = 3 }).Workspace);

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(-2)]
    public void Legacy_OutOfRange_IsNoMatch(int value)
    {
        var o = Resolve([], Win(), new Dictionary<string, int> { ["slack"] = value }, count: 9);

        Assert.Null(o.Workspace);
        Assert.Null(o.Rule);
    }

    // ---- TitleGrace ----

    [Fact]
    public void TitleGrace_IsFiveSeconds()
        => Assert.Equal(5000, TitleGrace.Milliseconds);

    [Theory]
    [InlineData(1000L, 1000L, true)]
    [InlineData(1000L, 3000L, true)]
    [InlineData(1000L, 6000L, true)]
    [InlineData(1000L, 6001L, false)]
    [InlineData(1000L, 60000L, false)]
    [InlineData(1000L, 999L, false)]
    public void TitleGrace_Window(long added, long now, bool expected)
        => Assert.Equal(expected, TitleGrace.ShouldReevaluate(added, now));

    // ---- MonitorOrder.PositionOf ----

    private static RECT M(int l, int t) => new(l, t, l + 1920, t + 1080);

    [Fact]
    public void PositionOf_IsOneBasedPositionInOrder()
    {
        var bounds = new[] { M(1920, 0), M(0, 0), M(0, -1080) };

        Assert.Equal(3, MonitorOrder.PositionOf(0, bounds));
        Assert.Equal(2, MonitorOrder.PositionOf(1, bounds));
        Assert.Equal(1, MonitorOrder.PositionOf(2, bounds));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(99)]
    public void PositionOf_OutOfRange_IsNull(int index)
        => Assert.Null(MonitorOrder.PositionOf(index, [M(0, 0), M(1920, 0), M(3840, 0)]));

    [Fact]
    public void PositionOf_IsInverseOfResolve()
    {
        var bounds = new[] { M(3840, 0), M(0, 0), M(1920, 0), M(0, -1080), M(-1920, 0) };

        for (var n = 1; n <= bounds.Length; n++)
        {
            var index = MonitorOrder.Resolve(MonitorSelector.At(n), bounds, 0);
            Assert.Equal(n, MonitorOrder.PositionOf(index!.Value, bounds));
        }
    }
}
