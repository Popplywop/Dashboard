using MinShell.Core;

namespace MinShell.Tests;

public sealed class ShellHostConfigDirTests
{
    private static string TempDir() => Path.Combine(Path.GetTempPath(), "dashboard-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ConfigDirectoryOverride_DrivesAllPaths_AndCreatesNothing()
    {
        var dir = TempDir();

        var host = new ShellHost(dir);

        Assert.Equal(dir, host.Config.ConfigDirectory);
        Assert.Equal(Path.Combine(dir, "config.json"), host.Config.ConfigPath);
        Assert.Equal(Path.Combine(dir, "rules.json"), host.Config.RulesPath);
        Assert.Equal(Path.Combine(dir, "www"), host.Config.WwwDirectory);
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void NoOverride_UsesTheDefaultDirectory()
    {
        var host = new ShellHost();

        Assert.Equal(ConfigPaths.DefaultDirectory, host.Config.ConfigDirectory);
        Assert.Equal(Path.Combine(ConfigPaths.DefaultDirectory, "rules.json"), host.Config.RulesPath);
    }

    [Fact]
    public void NullOverride_UsesTheDefaultDirectory()
    {
        var host = new ShellHost(null);

        Assert.Equal(ConfigPaths.DefaultDirectory, host.Config.ConfigDirectory);
    }
}
