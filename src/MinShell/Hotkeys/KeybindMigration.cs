using System.Text.RegularExpressions;
using MinShell.Core;

namespace MinShell.Hotkeys;

public sealed record KeybindMigrationResult(List<KeybindConfig> Keybinds, bool Replaced, IReadOnlyList<string> Conflicts);

/// <summary>
/// Moves users off the old alt-based default binds. Only an untouched default list is replaced: a customised list is
/// the user's own and is kept, with a warning for each bind that steals a native Windows shortcut.
/// </summary>
public static class KeybindMigration
{
    // Shortcuts apps and Windows rely on; the new defaults leave them alone.
    private static readonly HashSet<(KeyMods, int)> NativeCombos = new()
    {
        (KeyMods.Alt, 0x09), (KeyMods.Alt | KeyMods.Shift, 0x09), // alt+tab, alt+shift+tab
        (KeyMods.Alt, 'F'), (KeyMods.Alt, 'E'), (KeyMods.Alt, 'D'),
        (KeyMods.Alt, 0x20), (KeyMods.Alt, 0x0D), (KeyMods.Alt, 0x73), // space, enter, f4
    };

    public static bool IsLegacyDefault(IReadOnlyList<KeybindConfig> binds)
    {
        if (binds.Count == 0) return false;
        var legacy = KeybindConfig.LegacyDefaults();
        // alt+d was added after the first release, so lists written before it are still "default".
        var withoutAltD = legacy.Where(b => b.Keys != "alt+d").ToList();
        return SameMultiset(binds, legacy) || SameMultiset(binds, withoutAltD);
    }

    public static IReadOnlyList<string> NativeKeyConflicts(IEnumerable<KeybindConfig> binds)
    {
        var result = new List<string>();
        foreach (var b in binds)
            if (KeyParser.TryParse(b.Keys, out var mods, out var vk, out _) && NativeCombos.Contains((mods, vk)))
                result.Add(b.Keys);
        return result;
    }

    public static KeybindMigrationResult Migrate(List<KeybindConfig> binds) =>
        IsLegacyDefault(binds)
            ? new KeybindMigrationResult(KeybindConfig.Defaults(), true, Array.Empty<string>())
            : new KeybindMigrationResult(binds, false, NativeKeyConflicts(binds));

    private static bool SameMultiset(IReadOnlyList<KeybindConfig> a, IReadOnlyList<KeybindConfig> b)
    {
        if (a.Count != b.Count) return false;
        var counts = new Dictionary<(KeyMods, int, string), int>();
        foreach (var x in a)
        {
            if (!Normalize(x, out var k)) return false;
            counts[k] = counts.GetValueOrDefault(k) + 1;
        }
        foreach (var x in b)
        {
            if (!Normalize(x, out var k)) return false;
            if (!counts.TryGetValue(k, out var n) || n == 0) return false;
            counts[k] = n - 1;
        }
        return true;
    }

    private static bool Normalize(KeybindConfig b, out (KeyMods, int, string) key)
    {
        key = default;
        if (!KeyParser.TryParse(b.Keys, out var mods, out var vk, out _)) return false;
        var cmd = Regex.Replace((b.Command ?? "").Trim(), @"\s+", " ").ToLowerInvariant();
        key = (mods, vk, cmd);
        return true;
    }
}
