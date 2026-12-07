using MinShell.Core;

namespace MinShell.Tests;

public sealed class ConfigPathsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dashboard-tests-" + Guid.NewGuid().ToString("N"));

    public ConfigPathsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private string Sub(string name) => Path.Combine(_root, name);

    private static void WriteFile(string dir, string relative, string content)
    {
        var path = Path.Combine(dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static Dictionary<string, string> Snapshot(string dir)
        => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dir, f), File.ReadAllText);

    private string MakeLegacy()
    {
        var legacy = Sub(".minshell");
        WriteFile(legacy, "config.json", """{ "bar": { "height": 42 } }""");
        WriteFile(legacy, Path.Combine("www", "user", "user.css"), "body{}");
        WriteFile(legacy, Path.Combine("www", "views", "bar", "index.html"), "<html/>");
        return legacy;
    }

    [Fact]
    public void Directories_AreUnderTheUserProfile()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(profile, ".dashboard"), ConfigPaths.DefaultDirectory);
        Assert.Equal(Path.Combine(profile, ".minshell"), ConfigPaths.LegacyDirectory);
    }

    [Fact]
    public void Migrate_CopiesEverythingRecursively_AndLeavesLegacyUntouched()
    {
        var legacy = MakeLegacy();
        var before = Snapshot(legacy);
        var target = Sub(".dashboard");

        Assert.True(ConfigPaths.MigrateLegacy(legacy, target));

        Assert.Equal(before, Snapshot(target));
        Assert.Equal(before, Snapshot(legacy));
    }

    [Fact]
    public void Migrate_NewDirectoryExists_IsNoOp()
    {
        var legacy = MakeLegacy();
        var target = Sub(".dashboard");
        WriteFile(target, "config.json", "mine");

        Assert.False(ConfigPaths.MigrateLegacy(legacy, target));

        Assert.Equal(["config.json"], Snapshot(target).Keys);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(target, "config.json")));
    }

    [Fact]
    public void Migrate_EmptyExistingNewDirectory_IsStillNoOp()
    {
        var legacy = MakeLegacy();
        var target = Sub(".dashboard");
        Directory.CreateDirectory(target);

        Assert.False(ConfigPaths.MigrateLegacy(legacy, target));

        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public void Migrate_LegacyMissing_IsNoOp_AndDoesNotCreateNewDirectory()
    {
        var target = Sub(".dashboard");

        Assert.False(ConfigPaths.MigrateLegacy(Sub(".minshell"), target));

        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void Migrate_SecondCall_DoesNotOverwriteEdits()
    {
        var legacy = MakeLegacy();
        var target = Sub(".dashboard");
        Assert.True(ConfigPaths.MigrateLegacy(legacy, target));
        File.WriteAllText(Path.Combine(target, "config.json"), "edited");

        Assert.False(ConfigPaths.MigrateLegacy(legacy, target));

        Assert.Equal("edited", File.ReadAllText(Path.Combine(target, "config.json")));
    }

    [Fact]
    public void ConfigService_UsesGivenDirectory_ForAllPaths()
    {
        var dir = Sub("cfg");
        using var service = new ConfigService(dir);

        Assert.Equal(dir, service.ConfigDirectory);
        Assert.Equal(Path.Combine(dir, "config.json"), service.ConfigPath);
        Assert.Equal(Path.Combine(dir, "rules.json"), service.RulesPath);
        Assert.Equal(Path.Combine(dir, "www"), service.WwwDirectory);
    }

    [Fact]
    public void ConfigService_DefaultDirectory_IsDotDashboard()
    {
        using var service = new ConfigService();

        Assert.EndsWith(".dashboard", service.ConfigDirectory);
    }

    [Fact]
    public void ConfigService_Load_WritesDefaultsIntoGivenDirectory()
    {
        var dir = Sub("cfg");
        using var service = new ConfigService(dir);

        var cfg = service.Load();

        Assert.True(File.Exists(Path.Combine(dir, "config.json")));
        Assert.NotNull(cfg);
        Assert.Same(cfg, service.Current);
    }

    [Fact]
    public void ConfigService_ParseError_KeepsPreviousConfig()
    {
        var dir = Sub("cfg");
        using var service = new ConfigService(dir);
        var first = service.Load();

        File.WriteAllText(service.ConfigPath, "{ not json");
        var second = service.Load();

        Assert.Same(first, second);
        Assert.Same(first, service.Current);
    }

    [Fact]
    public void ConfigService_Load_PicksUpEditedValues()
    {
        var dir = Sub("cfg");
        using var service = new ConfigService(dir);
        service.Load();

        File.WriteAllText(service.ConfigPath, """{ "bar": { "height": 77 } }""");

        Assert.Equal(77, service.Load().Bar.Height);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveOverride_NullOrBlank_ReturnsNull(string? value)
        => Assert.Null(ConfigPaths.ResolveOverride(value));

    [Fact]
    public void ResolveOverride_AbsolutePath_IsReturnedAsIs()
        => Assert.Equal(Sub("cfg"), ConfigPaths.ResolveOverride(Sub("cfg")));

    [Fact]
    public void ResolveOverride_TrimsWhitespaceAndQuotes()
    {
        Assert.Equal(Sub("cfg"), ConfigPaths.ResolveOverride("  \"" + Sub("cfg") + "\"  "));
        Assert.Equal(Sub("cfg"), ConfigPaths.ResolveOverride("\"" + Sub("cfg") + "\""));
    }

    [Fact]
    public void ResolveOverride_RelativePath_ResolvesAgainstCurrentDirectory()
        => Assert.Equal(Path.GetFullPath("some-rel-dir"), ConfigPaths.ResolveOverride("some-rel-dir"));

    [Fact]
    public void ResolveOverride_ExpandsEnvironmentVariables()
    {
        const string name = "DASHBOARD_TEST_RESOLVE_ROOT";
        Environment.SetEnvironmentVariable(name, _root);
        try
        {
            Assert.Equal(Sub("cfg"), ConfigPaths.ResolveOverride("%" + name + "%" + Path.DirectorySeparatorChar + "cfg"));
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    [Fact]
    public void ResolveOverride_DoesNotCreateTheDirectory()
    {
        var dir = Sub("never-created");

        ConfigPaths.ResolveOverride(dir);

        Assert.False(Directory.Exists(dir));
    }
}
