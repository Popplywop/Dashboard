using Dashboard.Core.Hosting;

namespace Dashboard.Core.Tests;

public sealed class BrowserArgumentsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void TryParse_BlankMeansOff(string? value)
    {
        Assert.True(BrowserArguments.TryParseDevToolsPort(value, out var port));
        Assert.Null(port);
    }

    [Theory]
    [InlineData("9222", 9222)]
    [InlineData("1", 1)]
    [InlineData("65535", 65535)]
    public void TryParse_ValidPorts(string value, int expected)
    {
        Assert.True(BrowserArguments.TryParseDevToolsPort(value, out var port));
        Assert.Equal(expected, port);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("92.2")]
    public void TryParse_InvalidPorts_AreRejected(string value)
    {
        Assert.False(BrowserArguments.TryParseDevToolsPort(value, out var port));
        Assert.Null(port);
    }

    [Fact]
    public void Build_NullPort_AddsNothing() => Assert.Null(BrowserArguments.Build(null));

    [Fact]
    public void Build_Port_AddsRemoteDebuggingArgument()
        => Assert.Equal("--remote-debugging-port=9222", BrowserArguments.Build(9222));
}
