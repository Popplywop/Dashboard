using System.Text.Json;
using MinShell.Core;
using MinShell.Hotkeys;

namespace MinShell.Tests;

public sealed class KeybindMigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dashboard-tests-" + Guid.NewGuid().ToString("N"));

    public KeybindMigrationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    /// <summary>The alt-based default list as shipped before the Win-key move (copied, not derived, so it cannot drift).</summary>
    private static List<KeybindConfig> OldDefaults()
    {
        var list = new List<KeybindConfig>();
        for (var i = 1; i <= 9; i++)
        {
            list.Add(new($"alt+{i}", $"workspace {i}"));
            list.Add(new($"alt+shift+{i}", $"move-to-workspace {i}"));
        }
        list.AddRange(
        [
            new("alt+h", "focus left"), new("alt+l", "focus right"),
            new("alt+k", "focus up"), new("alt+j", "focus down"),
            new("alt+shift+h", "snap left"), new("alt+shift+l", "snap right"),
            new("alt+shift+k", "snap top"), new("alt+shift+j", "snap bottom"),
            new("alt+f", "maximize-toggle"), new("alt+c", "center"),
            new("alt+m", "minimize"), new("alt+shift+q", "close"),
            new("alt+tab", "workspace-next"), new("alt+shift+tab", "workspace-prev"),
            new("alt+space", "launcher"), new("alt+enter", "terminal"),
            new("alt+e", "explorer"), new("alt+shift+r", "reload-config"),
            new("alt+d", "views-toggle"),
            new("ctrl+alt+shift+x", "emergency-restore"),
        ]);
        return list;
    }

    private static List<KeybindConfig> OldDefaultsWithoutAltD()
        => OldDefaults().Where(b => b.Keys != "alt+d").ToList();

    private static (KeyMods Mods, int Vk) Parse(string keys)
    {
        Assert.True(KeyParser.TryParse(keys, out var mods, out var vk, out _), keys);
        return (mods, vk);
    }

    // ---- new defaults ----

    [Fact]
    public void Defaults_AreTheWinKeyList()
    {
        var d = KeybindConfig.Defaults().ToDictionary(b => b.Keys, b => b.Command);
        var expected = new Dictionary<string, string>
        {
            ["win+ctrl+right"] = "workspace-next",
            ["win+ctrl+left"] = "workspace-prev",
            ["win+alt+left"] = "focus left",
            ["win+alt+right"] = "focus right",
            ["win+alt+up"] = "focus up",
            ["win+alt+down"] = "focus down",
            ["win+alt+shift+left"] = "snap left",
            ["win+alt+shift+right"] = "snap right",
            ["win+alt+shift+up"] = "snap top",
            ["win+alt+shift+down"] = "snap bottom",
            ["win+alt+c"] = "center",
            ["win+alt+f"] = "maximize-toggle",
            ["win+space"] = "launcher",
            ["win+enter"] = "terminal",
            ["win+e"] = "explorer",
            ["win+alt+d"] = "views-toggle",
            ["win+alt+r"] = "reload-config",
            ["win+alt+s"] = "sticky-toggle",
            ["ctrl+alt+shift+x"] = "emergency-restore",
        };
        for (var i = 1; i <= 9; i++)
        {
            expected[$"win+{i}"] = $"workspace {i}";
            expected[$"win+shift+{i}"] = $"move-to-workspace {i}";
        }

        Assert.Equal(37, KeybindConfig.Defaults().Count);
        Assert.Equal(expected.OrderBy(p => p.Key), d.OrderBy(p => p.Key));
    }

    [Fact]
    public void Defaults_HaveNoMinimizeOrClose()
        => Assert.DoesNotContain(KeybindConfig.Defaults(), b => b.Command is "minimize" or "close");

    [Fact]
    public void Defaults_AllParse_AndAreUnique()
    {
        var combos = KeybindConfig.Defaults().Select(b => Parse(b.Keys)).ToList();

        Assert.Equal(combos.Count, combos.Distinct().Count());
    }

    [Fact]
    public void Defaults_NeverUseWinL_AndStealNoNativeAltKeys()
    {
        var defaults = KeybindConfig.Defaults();

        foreach (var b in defaults)
        {
            var (mods, vk) = Parse(b.Keys);
            Assert.False(mods.HasFlag(KeyMods.Win) && vk == 0x4C, $"{b.Keys} is win+l");
            Assert.False(KeyParser.IsReserved(mods, vk), $"{b.Keys} is reserved");
        }
        Assert.Empty(KeybindMigration.NativeKeyConflicts(defaults));
    }

    [Fact]
    public void LegacyDefaults_MatchTheOldShippedList()
    {
        var legacy = KeybindConfig.LegacyDefaults();

        Assert.Equal(38, legacy.Count);
        Assert.Equal(OldDefaults().Select(b => (b.Keys, b.Command)), legacy.Select(b => (b.Keys, b.Command)));
    }

    // ---- KeyParser.IsReserved ----

    [Theory]
    [InlineData(KeyMods.Win, 0x4C, true)]
    [InlineData(KeyMods.Win | KeyMods.Shift, 0x4C, true)]
    [InlineData(KeyMods.Win | KeyMods.Ctrl | KeyMods.Alt, 0x4C, true)]
    [InlineData(KeyMods.Alt, 0x4C, false)]
    [InlineData(KeyMods.Ctrl, 0x4C, false)]
    [InlineData(KeyMods.None, 0x4C, false)]
    [InlineData(KeyMods.Win, 0x45, false)]
    public void IsReserved_OnlyWinL(KeyMods mods, int vk, bool expected)
        => Assert.Equal(expected, KeyParser.IsReserved(mods, vk));

    // ---- IsLegacyDefault ----

    [Fact]
    public void IsLegacyDefault_ExactOldList_True()
        => Assert.True(KeybindMigration.IsLegacyDefault(OldDefaults()));

    [Fact]
    public void IsLegacyDefault_OldListWithoutAltD_True()
        => Assert.True(KeybindMigration.IsLegacyDefault(OldDefaultsWithoutAltD()));

    [Fact]
    public void IsLegacyDefault_IsOrderInsensitive()
    {
        var shuffled = OldDefaults();
        shuffled.Reverse();

        Assert.True(KeybindMigration.IsLegacyDefault(shuffled));
    }

    [Fact]
    public void IsLegacyDefault_IgnoresKeyCaseSpacingAndCommandWhitespaceCase()
    {
        var binds = OldDefaults();
        binds[0] = new("Alt + 1", "  WORKSPACE   1 ");

        Assert.True(KeybindMigration.IsLegacyDefault(binds));
    }

    [Fact]
    public void IsLegacyDefault_ExtraEntry_False()
    {
        var binds = OldDefaults();
        binds.Add(new("alt+z", "exec notepad.exe"));

        Assert.False(KeybindMigration.IsLegacyDefault(binds));
    }

    [Fact]
    public void IsLegacyDefault_MissingEntry_False()
    {
        var binds = OldDefaults();
        binds.RemoveAll(b => b.Keys == "alt+m");

        Assert.False(KeybindMigration.IsLegacyDefault(binds));
    }

    [Fact]
    public void IsLegacyDefault_ChangedCommand_False()
    {
        var binds = OldDefaults();
        binds[0] = new("alt+1", "workspace 2");

        Assert.False(KeybindMigration.IsLegacyDefault(binds));
    }

    [Fact]
    public void IsLegacyDefault_Empty_False()
        => Assert.False(KeybindMigration.IsLegacyDefault([]));

    [Fact]
    public void IsLegacyDefault_UnparsableKey_FalseWithoutThrowing()
    {
        var binds = OldDefaults();
        binds[0] = new("hyper+1", "workspace 1");

        Assert.False(KeybindMigration.IsLegacyDefault(binds));
    }

    [Fact]
    public void IsLegacyDefault_NewDefaults_False()
        => Assert.False(KeybindMigration.IsLegacyDefault(KeybindConfig.Defaults()));

    // ---- NativeKeyConflicts ----

    [Theory]
    [InlineData("alt+tab")]
    [InlineData("alt+shift+tab")]
    [InlineData("alt+f")]
    [InlineData("alt+e")]
    [InlineData("alt+d")]
    [InlineData("alt+space")]
    [InlineData("alt+enter")]
    [InlineData("alt+f4")]
    [InlineData("Alt+Tab")]
    public void NativeKeyConflicts_FlagsStolenKeys_UsingTheWrittenString(string keys)
        => Assert.Equal([keys], KeybindMigration.NativeKeyConflicts([new(keys, "launcher")]));

    [Theory]
    [InlineData("alt+shift+f")]
    [InlineData("ctrl+alt+e")]
    [InlineData("win+e")]
    [InlineData("alt+h")]
    [InlineData("hyper+tab")]
    [InlineData("")]
    public void NativeKeyConflicts_IgnoresOtherAndUnparsableKeys(string keys)
        => Assert.Empty(KeybindMigration.NativeKeyConflicts([new(keys, "launcher")]));

    [Fact]
    public void NativeKeyConflicts_OfOldDefaults_NamesAllOfThem()
    {
        var conflicts = KeybindMigration.NativeKeyConflicts(OldDefaults());

        Assert.Equal(
            new[] { "alt+d", "alt+e", "alt+enter", "alt+f", "alt+shift+tab", "alt+space", "alt+tab" },
            conflicts.OrderBy(c => c, StringComparer.Ordinal));
    }

    // ---- Migrate ----

    [Fact]
    public void Migrate_LegacyList_IsReplacedWithDefaults()
    {
        var result = KeybindMigration.Migrate(OldDefaults());

        Assert.True(result.Replaced);
        Assert.Empty(result.Conflicts);
        Assert.Equal(KeybindConfig.Defaults().Select(b => (b.Keys, b.Command)), result.Keybinds.Select(b => (b.Keys, b.Command)));
    }

    [Fact]
    public void Migrate_CustomList_IsKeptWithConflictsReported()
    {
        var custom = new List<KeybindConfig> { new("alt+tab", "launcher"), new("alt+1", "workspace 1"), new("alt+f", "center") };

        var result = KeybindMigration.Migrate(custom);

        Assert.False(result.Replaced);
        Assert.Same(custom, result.Keybinds);
        Assert.Equal(["alt+tab", "alt+f"], result.Conflicts);
        Assert.Equal(3, custom.Count);
    }

    [Fact]
    public void Migrate_CustomListWithoutConflicts_NoWarnings()
    {
        var result = KeybindMigration.Migrate([new("win+1", "workspace 1")]);

        Assert.False(result.Replaced);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public void Migrate_Empty_StaysEmpty()
    {
        var result = KeybindMigration.Migrate([]);

        Assert.False(result.Replaced);
        Assert.Empty(result.Keybinds);
        Assert.Empty(result.Conflicts);
    }

    // ---- ConfigService integration ----

    private string ConfigFile => Path.Combine(_dir, "config.json");

    private void WriteConfig(List<KeybindConfig>? keybinds, string extra = "")
    {
        var keys = keybinds is null ? "" : $"\"keybinds\": {JsonSerializer.Serialize(keybinds, ConfigService.JsonOptions)},";
        File.WriteAllText(ConfigFile, $$"""{ {{keys}} {{extra}} "general": { "logLevel": "Info" } }""");
    }

    [Fact]
    public void Load_LegacyKeybinds_AreMigratedAndPersisted_PreservingOtherSettings()
    {
        WriteConfig(OldDefaults(), "\"bar\": { \"position\": \"bottom\" }, \"workspaces\": { \"count\": 5 },");
        var original = File.ReadAllText(ConfigFile);
        using var service = new ConfigService(_dir);

        var cfg = service.Load();

        Assert.Equal(KeybindConfig.Defaults().Select(b => (b.Keys, b.Command)), cfg.Keybinds.Select(b => (b.Keys, b.Command)));
        Assert.Equal("bottom", cfg.Bar.Position);
        Assert.Equal(5, cfg.Workspaces.Count);
        Assert.Equal("Info", cfg.General.LogLevel);

        var onDisk = JsonSerializer.Deserialize<ShellConfig>(File.ReadAllText(ConfigFile), ConfigService.JsonOptions)!;
        Assert.Equal(KeybindConfig.Defaults().Select(b => (b.Keys, b.Command)), onDisk.Keybinds.Select(b => (b.Keys, b.Command)));
        Assert.Equal("bottom", onDisk.Bar.Position);
        Assert.Equal(5, onDisk.Workspaces.Count);

        Assert.Equal(original, File.ReadAllText(ConfigFile + ".bak"));
    }

    [Fact]
    public void Load_AfterMigration_DoesNotMigrateAgain()
    {
        WriteConfig(OldDefaults());
        using var service = new ConfigService(_dir);
        service.Load();
        var migratedText = File.ReadAllText(ConfigFile);
        File.WriteAllText(ConfigFile + ".bak", "sentinel");

        var cfg = service.Load();

        Assert.Equal(KeybindConfig.Defaults().Select(b => b.Keys), cfg.Keybinds.Select(b => b.Keys));
        Assert.Equal(migratedText, File.ReadAllText(ConfigFile));
        Assert.Equal("sentinel", File.ReadAllText(ConfigFile + ".bak"));
    }

    [Fact]
    public void Load_CustomKeybinds_AreKeptAndFileIsByteIdentical()
    {
        WriteConfig([new("alt+tab", "launcher"), new("alt+1", "workspace 1")]);
        var before = File.ReadAllBytes(ConfigFile);
        using var service = new ConfigService(_dir);

        var cfg = service.Load();

        Assert.Equal(["alt+tab", "alt+1"], cfg.Keybinds.Select(b => b.Keys));
        Assert.Equal(before, File.ReadAllBytes(ConfigFile));
        Assert.False(File.Exists(ConfigFile + ".bak"));
    }

    [Fact]
    public void Load_MissingKeybindsProperty_GetsDefaults()
    {
        WriteConfig(null);
        using var service = new ConfigService(_dir);

        var cfg = service.Load();

        Assert.Equal(KeybindConfig.Defaults().Select(b => (b.Keys, b.Command)), cfg.Keybinds.Select(b => (b.Keys, b.Command)));
    }
}
