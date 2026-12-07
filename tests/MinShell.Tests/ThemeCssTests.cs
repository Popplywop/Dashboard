using MinShell.Core;

namespace MinShell.Tests;

public class ThemeCssTests
{
    [Fact]
    public void Argb_BecomesCssRgbWithAlpha()
        => Assert.Equal("rgb(16 18 22 / 0.902)", ThemeCss.Color("#E6101216", "fallback"));

    [Fact]
    public void Argb_MinAlphaIsApplied()
        => Assert.Equal("rgb(16 18 22 / 0.847)", ThemeCss.Color("#40101216", "fallback", minAlpha: 0xD8));

    [Theory]
    [InlineData("#7AA2F7", "#7AA2F7")]
    [InlineData("rebeccapurple", "rebeccapurple")]
    [InlineData("oklch(70% 0.1 250)", "oklch(70% 0.1 250)")]
    public void OtherCssColors_PassThrough(string input, string expected)
        => Assert.Equal(expected, ThemeCss.Color(input, "fallback"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(";{}")]
    public void EmptyOrUnsafe_UsesFallback(string? input)
        => Assert.Equal("fallback", ThemeCss.Color(input, "fallback"));

    [Fact]
    public void Color_CannotBreakOutOfTheDeclaration()
    {
        var css = ThemeCss.Color("red; } body { display: none", "fallback");
        Assert.DoesNotContain(";", css);
        Assert.DoesNotContain("}", css);
        Assert.DoesNotContain("{", css);
    }

    [Fact]
    public void FontList_QuotesFamiliesAndAddsFallbacks()
        => Assert.Equal("\"Segoe UI Variable Text\", \"Segoe UI\", system-ui, sans-serif",
            ThemeCss.FontList("Segoe UI Variable Text, 'Segoe UI'"));

    [Fact]
    public void Build_EmitsVariablesFromConfig()
    {
        var config = new ShellConfig();
        config.Bar.Height = 32;
        config.Bar.Accent = "#FF0000";

        var css = ThemeCss.Build(config);

        Assert.Contains("--shell-bar-height: 32px;", css);
        Assert.Contains("--shell-accent: #FF0000;", css);
        Assert.Contains("--shell-bg: rgb(16 18 22 / 0.902);", css);
    }
}
