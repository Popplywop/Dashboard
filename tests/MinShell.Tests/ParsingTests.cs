using MinShell.Core;
using MinShell.Hotkeys;
using MinShell.Launcher;

namespace MinShell.Tests;

public class ParsingTests
{
    [Fact]
    public void CommandSplit_HonoursQuotes()
    {
        var (name, args) = CommandRegistry.Split(@"exec ""C:\Program Files\app.exe"" --flag");
        Assert.Equal("exec", name);
        Assert.Equal([@"C:\Program Files\app.exe", "--flag"], args);
    }

    [Theory]
    [InlineData("alt+1", true)]
    [InlineData("ctrl+alt+shift+x", true)]
    [InlineData("win+enter", true)]
    [InlineData("alt+", false)]
    [InlineData("hyper+q", false)]
    public void KeyParser_AcceptsKnownModifiersAndKeys(string text, bool ok)
        => Assert.Equal(ok, KeyParser.TryParse(text, out _, out _, out _));

    [Fact]
    public void FuzzyScorer_RanksExactAbovePrefixAboveSubsequence()
    {
        static int Score(string name, string q) => FuzzyScorer.Score(name.ToLowerInvariant(), FuzzyScorer.AcronymOf(name), q);

        var exact = Score("Notepad", "notepad");
        var prefix = Score("Notepad++", "notepad");
        var acronym = Score("Visual Studio Code", "vsc");
        var none = Score("Calculator", "zzz");

        Assert.True(exact > prefix);
        Assert.True(prefix > acronym);
        Assert.True(acronym > 0);
        Assert.Equal(0, none);
    }
}
