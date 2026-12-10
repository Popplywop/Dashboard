using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using MinShell.Core;
using MinShell.Launcher;

namespace MinShell.Apps;

/// <summary>One program in the apps view. <see cref="Id"/> is stable across rebuilds, so pages refer to it.</summary>
public sealed record AppEntry(string Id, string Name, string Path, string? Args, bool Admin, int Launches);

public enum AppLaunchOutcome { Started, Cancelled, NotFound }

/// <summary>Turns the "apps" config section into the list the view shows.</summary>
public static class AppCatalog
{
    private const string Area = "Apps";

    /// <summary>Stops a recursive scan of a huge folder (say, C:\) from hanging the view.</summary>
    public const int MaxFolderEntries = 2000;

    /// <summary>
    /// Listed items first (missing files are skipped), then the .exe files of each folder. A program that is already
    /// in the list is not added again. Sorted by launch count, then name.
    /// </summary>
    public static List<AppEntry> Build(AppsConfig config, Func<string, int> launches)
    {
        var entries = new List<AppEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in config.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Path)) continue;
            var path = Expand(item.Path);
            if (!File.Exists(path))
            {
                Log.Warn(Area, $"apps.items: {path} does not exist; skipped");
                continue;
            }
            var args = string.IsNullOrWhiteSpace(item.Args) ? null : item.Args.Trim();
            var id = IdOf(path, args, item.Admin);
            if (!ids.Add(id)) continue;
            paths.Add(path);
            var name = string.IsNullOrWhiteSpace(item.Name) ? Path.GetFileNameWithoutExtension(path) : item.Name.Trim();
            entries.Add(new AppEntry(id, name, path, args, item.Admin, launches(id)));
        }

        foreach (var folder in config.Folders)
        {
            if (string.IsNullOrWhiteSpace(folder.Path)) continue;
            var root = Expand(folder.Path);
            if (!Directory.Exists(root))
            {
                Log.Warn(Area, $"apps.folders: {root} does not exist; skipped");
                continue;
            }
            var found = 0;
            foreach (var path in EnumerateExes(root, folder.Recursive))
            {
                if (found >= MaxFolderEntries)
                {
                    Log.Warn(Area, $"apps.folders: stopped after {MaxFolderEntries} programs in {root}");
                    break;
                }
                var name = Path.GetFileNameWithoutExtension(path);
                // Inno Setup and friends drop unins000.exe next to the program; nobody wants a tile for it.
                if (name.StartsWith("unins", StringComparison.OrdinalIgnoreCase)) continue;
                if (!paths.Add(path)) continue;
                var id = IdOf(path, null, false);
                ids.Add(id);
                entries.Add(new AppEntry(id, name, path, null, false, launches(id)));
                found++;
            }
        }

        return entries
            .OrderByDescending(e => e.Launches)
            .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static IEnumerable<string> EnumerateExes(string root, bool recursive)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        try
        {
            return Directory.EnumerateFiles(root, "*.exe", opts)
                .Select(Path.GetFullPath)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Warn(Area, $"Scanning {root} failed", ex);
            return [];
        }
    }

    private static string Expand(string path) => Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()));

    /// <summary>Path, arguments and elevation identify an entry: the same exe may be listed twice with different args.</summary>
    internal static string IdOf(string path, string? args, bool admin)
    {
        var key = $"{path.ToLowerInvariant()}\n{args}\n{admin}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
    }
}

/// <summary>
/// Backs the apps view: builds the list from config, launches entries by id and serves their icons.
/// Pages only ever pass ids, so they can start nothing that config.json does not list. UI thread.
/// </summary>
public sealed class AppsService
{
    private const string Area = "Apps";

    private readonly ConfigService _config;
    private readonly LaunchHistory _history;
    private readonly Func<ProcessStartInfo, Process?> _start;
    private Dictionary<string, AppEntry> _byId = new(StringComparer.Ordinal);

    public AppsService(ConfigService config)
        : this(config, new LaunchHistory("apps-history.json"), Process.Start) { }

    internal AppsService(ConfigService config, LaunchHistory history, Func<ProcessStartInfo, Process?> start)
    {
        _config = config;
        _history = history;
        _start = start;
        _history.Load();
    }

    /// <summary>Rescans the configured folders, so new programs show up on every call.</summary>
    public IReadOnlyList<AppEntry> List()
    {
        var sw = Stopwatch.StartNew();
        var entries = AppCatalog.Build(_config.Current.Apps, _history.Count);
        _byId = entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        Log.Debug(Area, $"Listed {entries.Count} apps in {sw.ElapsedMilliseconds} ms");
        return entries;
    }

    /// <summary>Starts the entry. Throws when Windows cannot start it; a declined UAC prompt is not an error.</summary>
    public AppLaunchOutcome Launch(string id)
    {
        // The page may hold a list from before a config edit; one rebuild catches up.
        if (!_byId.TryGetValue(id, out var entry))
        {
            List();
            if (!_byId.TryGetValue(id, out entry)) return AppLaunchOutcome.NotFound;
        }

        var psi = new ProcessStartInfo(entry.Path)
        {
            UseShellExecute = true,
            Arguments = entry.Args ?? "",
            WorkingDirectory = Path.GetDirectoryName(entry.Path) ?? "",
        };
        if (entry.Admin) psi.Verb = "runas";

        try
        {
            Log.Info(Area, $"Launching '{entry.Name}' ({entry.Path}){(entry.Admin ? " as admin" : "")}");
            _start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC prompt declined
        {
            Log.Info(Area, $"Launch of '{entry.Name}' cancelled at the UAC prompt");
            return AppLaunchOutcome.Cancelled;
        }
        _history.Record_(id);
        return AppLaunchOutcome.Started;
    }

    /// <summary>Icon of a listed entry as PNG, or null.</summary>
    public byte[]? GetIcon(string id)
        => _byId.TryGetValue(id, out var entry) ? IconCache.Get(entry.Path, EntryKind.App) : null;
}
