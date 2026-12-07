using System.Diagnostics;
using MinShell.Rules;

namespace MinShell.Tests;

public class RuleMatchingTests
{
    private static WindowRule Rule(string? process = null, string? cls = null, string? title = null, string? name = null)
        => new() { Name = name, Match = new RuleMatch { Process = process, Class = cls, Title = title } };

    private static WindowFacts Win(string process = "slack", string cls = "Chrome_WidgetWin_1", string title = "General - Slack")
        => new(process, cls, title);

    [Fact]
    public void Process_IsCaseInsensitive_AndIgnoresExeOnEitherSide()
    {
        Assert.NotNull(new RuleSet([Rule("SLACK")]).FirstMatch(Win("slack")));
        Assert.NotNull(new RuleSet([Rule("Slack.exe")]).FirstMatch(Win("slack")));
        Assert.NotNull(new RuleSet([Rule("slack")]).FirstMatch(Win("Slack.EXE")));
        Assert.Null(new RuleSet([Rule("slack")]).FirstMatch(Win("slackbot")));
    }

    [Fact]
    public void Class_IsExact_AndCaseInsensitive()
    {
        Assert.NotNull(new RuleSet([Rule(cls: "chrome_widgetwin_1")]).FirstMatch(Win()));
        Assert.Null(new RuleSet([Rule(cls: "Chrome_Widget")]).FirstMatch(Win()));
    }

    [Fact]
    public void Title_IsPartialRegex_CaseInsensitive()
    {
        Assert.NotNull(new RuleSet([Rule(title: "general")]).FirstMatch(Win()));
        Assert.NotNull(new RuleSet([Rule(title: @"^General - \w+$")]).FirstMatch(Win()));
        Assert.Null(new RuleSet([Rule(title: "^Slack")]).FirstMatch(Win()));
    }

    [Fact]
    public void AllGivenFieldsMustMatch()
    {
        var set = new RuleSet([Rule("slack", "Chrome_WidgetWin_1", "nomatch")]);
        Assert.Null(set.FirstMatch(Win()));

        set = new RuleSet([Rule("slack", "Chrome_WidgetWin_1", "General")]);
        Assert.NotNull(set.FirstMatch(Win()));
    }

    [Fact]
    public void EmptyStringFields_AreTreatedAsNotGiven()
        => Assert.NotNull(new RuleSet([Rule("slack", "", "")]).FirstMatch(Win()));

    [Fact]
    public void RuleWithoutAnyMatchField_NeverMatches()
    {
        Assert.Null(new RuleSet([Rule()]).FirstMatch(Win()));
        Assert.Null(new RuleSet([Rule("", "", "")]).FirstMatch(Win()));
    }

    [Fact]
    public void FirstMatchWins_TopToBottom()
    {
        var specific = Rule("slack", title: "General", name: "specific");
        var broad = Rule("slack", name: "broad");

        Assert.Equal("specific", new RuleSet([specific, broad]).FirstMatch(Win())!.Name);
        Assert.Equal("broad", new RuleSet([broad, specific]).FirstMatch(Win())!.Name);
    }

    [Fact]
    public void SkipsNonMatchingRules_UntilOneMatches()
    {
        var set = new RuleSet([Rule("notepad", name: "a"), Rule("slack", name: "b")]);

        Assert.Equal("b", set.FirstMatch(Win())!.Name);
    }

    [Fact]
    public void Empty_NeverMatches()
    {
        Assert.Empty(RuleSet.Empty.Rules);
        Assert.Null(RuleSet.Empty.FirstMatch(Win()));
    }

    [Fact]
    public void CatastrophicRegex_TimesOutQuickly_AsNoMatch()
    {
        var title = new string('a', 60) + "!";
        var set = new RuleSet([Rule(title: "(a+)+$")]);

        var sw = Stopwatch.StartNew();
        var result = set.FirstMatch(Win(title: title));
        sw.Stop();

        Assert.Null(result);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }

    [Fact]
    public void TimedOutRule_DoesNotStopLaterRules()
    {
        var title = new string('a', 60) + "!";
        var set = new RuleSet([Rule(title: "(a+)+$", name: "slow"), Rule(process: "slack", name: "ok")]);

        Assert.Equal("ok", set.FirstMatch(Win(title: title))!.Name);
    }

    [Fact]
    public void InvalidRegexAtRuntime_DoesNotThrow_AndIsNoMatch()
        => Assert.Null(new RuleSet([Rule(title: "([unclosed")]).FirstMatch(Win()));
}
