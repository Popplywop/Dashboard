using System.IO;

namespace MinShell.Core;

/// <summary>Where the user's config lives, and the one-time move from the old MinShell folder.</summary>
public static class ConfigPaths
{
    private const string Area = "Config";

    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dashboard");

    public static string LegacyDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".minshell");

    /// <summary>
    /// Turns the --Shell:ConfigDir value into a full path (quotes trimmed, %VARS% expanded, relative paths resolved
    /// against the current directory); null when not set.
    /// </summary>
    public static string? ResolveOverride(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim().Trim('"').Trim();
        if (trimmed.Length == 0) return null;
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(trimmed));
    }

    /// <summary>
    /// Copies <paramref name="legacyDir"/> to <paramref name="newDir"/> when the new folder does not exist yet.
    /// The legacy folder is never modified, so the user can fall back to the old build. Returns true only when a copy
    /// was made. An existing new folder (even an empty one) always wins, so the copy never runs twice.
    /// </summary>
    public static bool MigrateLegacy(string legacyDir, string newDir)
    {
        if (Directory.Exists(newDir) || !Directory.Exists(legacyDir)) return false;

        // Copy beside the target and rename at the end: a crash mid-copy leaves only a temp folder, not a
        // half-filled newDir that would block the retry on the next start.
        var temp = newDir.TrimEnd('\\', '/') + ".migrating";
        try
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            var count = CopyTree(legacyDir, temp);
            Directory.Move(temp, newDir);
            Log.Info(Area, $"Migrated config: copied {count} file(s) from {legacyDir} to {newDir} (the old folder was left untouched)");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(Area, $"Migrating {legacyDir} to {newDir} failed; starting with defaults", ex);
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { /* best effort */ }
            return false;
        }
    }

    private static int CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        var count = 0;
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            count++;
        }
        foreach (var dir in Directory.GetDirectories(from))
            count += CopyTree(dir, Path.Combine(to, Path.GetFileName(dir)));
        return count;
    }
}
