using System.Diagnostics;
using MinShell.Core;

namespace MinShell.Launcher;

/// <summary>The launcher's window (an HTML page in Dashboard.App). UI thread only.</summary>
public interface ILauncherWindow
{
    bool IsVisible { get; }
    void ShowLauncher(ShellConfig config);
    void HideLauncher();
    void ForceClose();
}

/// <summary>
/// The "start menu" replacement: indexes apps/files, answers queries and launches results.
/// Registers the commands "launcher" (toggle), "launcher-show" and "launcher-hide".
/// </summary>
public sealed class LauncherService : IDisposable
{
    private const string Area = "Launcher";
    private static readonly TimeSpan IndexMaxAge = TimeSpan.FromMinutes(5);
    private const int MaxIndexedFiles = 20000;
    private static readonly HashSet<string> AppExts = new(StringComparer.OrdinalIgnoreCase) { ".lnk", ".url", ".appref-ms" };
    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { "node_modules", ".git" };

    private readonly CommandRegistry _commands;
    private readonly ConfigService _config;
    private readonly Func<LauncherService, ILauncherWindow?> _windowFactory;
    private readonly LaunchHistory _history = new();
    private ILauncherWindow? _window;
    private List<ResultItem> _lastResults = new();
    private volatile IndexEntry[] _apps = Array.Empty<IndexEntry>();
    private volatile IndexEntry[] _files = Array.Empty<IndexEntry>();
    private Dictionary<string, IndexEntry> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _indexedAt = DateTime.MinValue;
    private int _building;
    private bool _disposed;

    /// <param name="windowFactory">Creates the window on first use; may return null while the web runtime is not ready.</param>
    public LauncherService(CommandRegistry commands, ConfigService config, Func<LauncherService, ILauncherWindow?> windowFactory)
    {
        _commands = commands;
        _config = config;
        _windowFactory = windowFactory;

        commands.Register("launcher", "Toggle the launcher", _ => Toggle());
        commands.Register("launcher-show", "Show the launcher", _ => Show());
        commands.Register("launcher-hide", "Hide the launcher", _ => Hide());

        _history.Load();
        RebuildIndexAsync("startup");
        Log.Info(Area, "Launcher service ready");
    }

    /// <summary>Creates the (hidden) window ahead of time so the first show is fast.</summary>
    public void Prewarm() => Log.Guard(Area, "pre-create window", () => EnsureWindow());

    // ---------------- window control ----------------

    private ILauncherWindow? EnsureWindow() => _window ??= _windowFactory(this);

    public void Toggle()
    {
        if (_window is { IsVisible: true }) Hide(); else Show();
    }

    public void Show()
    {
        if (_disposed) return;
        var w = EnsureWindow();
        if (w == null)
        {
            Log.Warn(Area, "Launcher window not available yet (web runtime still starting)");
            return;
        }
        if (DateTime.UtcNow - _indexedAt > IndexMaxAge) RebuildIndexAsync("stale (>5 min)");
        w.ShowLauncher(_config.Current);
        Log.Info(Area, "Launcher shown");
    }

    public void Hide()
    {
        if (_window is { IsVisible: true })
        {
            _window.HideLauncher();
            Log.Info(Area, "Launcher hidden");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Log.Guard(Area, "dispose window", () => { _window?.ForceClose(); _window = null; });
    }

    // ---------------- indexing ----------------

    private void RebuildIndexAsync(string reason)
    {
        if (Interlocked.Exchange(ref _building, 1) == 1) return;
        var cfg = _config.Current.Launcher;
        var extra = cfg.ExtraFolders.ToList();
        var userFiles = cfg.IndexUserFiles;
        Log.Info(Area, $"Index build started ({reason})");
        Task.Run(() =>
        {
            try
            {
                var sw = Stopwatch.StartNew();
                var apps = new List<IndexEntry>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                var roots = new List<string>
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
                };
                roots.AddRange(extra);
                foreach (var root in roots)
                {
                    var before = apps.Count;
                    ScanApps(root, apps, seen);
                    Log.Debug(Area, $"Indexed {apps.Count - before} apps from {root}");
                }
                var appMs = sw.ElapsedMilliseconds;

                var files = new List<IndexEntry>();
                if (userFiles)
                {
                    foreach (var sf in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments })
                        ScanFiles(Environment.GetFolderPath(sf), 0, files);
                    ScanFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), 0, files);
                }

                var byPath = new Dictionary<string, IndexEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in apps) byPath[e.Path] = e;
                foreach (var e in files) byPath[e.Path] = e;

                _byPath = byPath;
                _apps = apps.ToArray();
                _files = files.ToArray();
                _indexedAt = DateTime.UtcNow;
                Log.Info(Area, $"Index built: {apps.Count} apps ({appMs} ms), {files.Count} files/folders, total {sw.ElapsedMilliseconds} ms");
            }
            catch (Exception ex) { Log.Error(Area, "Index build failed", ex); }
            finally { Interlocked.Exchange(ref _building, 0); }
        });
    }

    private static void ScanApps(string root, List<IndexEntry> apps, HashSet<string> seen)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        try
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", opts))
            {
                if (!AppExts.Contains(Path.GetExtension(f))) continue;
                var name = Path.GetFileNameWithoutExtension(f);
                if (name.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(name + "|" + Path.GetExtension(f))) continue; // same shortcut in user + common menus
                apps.Add(IndexEntry.Create(name, f, EntryKind.App));
            }
        }
        catch (Exception ex) { Log.Warn(Area, $"Scanning {root} failed", ex); }
    }

    private static void ScanFiles(string root, int depth, List<IndexEntry> files)
    {
        if (depth > 3 || files.Count >= MaxIndexedFiles || string.IsNullOrEmpty(root)) return;
        try
        {
            var dir = new DirectoryInfo(root);
            if (!dir.Exists) return;
            foreach (var fi in dir.EnumerateFileSystemInfos())
            {
                if (files.Count >= MaxIndexedFiles) return;
                if ((fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                if ((fi.Attributes & FileAttributes.Directory) != 0)
                {
                    if (SkipDirs.Contains(fi.Name)) continue;
                    files.Add(IndexEntry.Create(fi.Name, fi.FullName, EntryKind.Folder));
                    if ((fi.Attributes & FileAttributes.ReparsePoint) == 0) ScanFiles(fi.FullName, depth + 1, files);
                }
                else files.Add(IndexEntry.Create(fi.Name, fi.FullName, EntryKind.File));
            }
        }
        catch (Exception ex) { Log.Debug(Area, $"Skipping {root}: {ex.Message}"); }
    }

    // ---------------- querying ----------------

    /// <summary>Runs a query and remembers the results so <see cref="LaunchResult"/> can refer to them by index. UI thread.</summary>
    public IReadOnlyList<ResultItem> Query(string text)
    {
        _lastResults = QueryCore(text);
        return _lastResults;
    }

    /// <summary>Hides the launcher and executes row <paramref name="index"/> of the last query. UI thread.</summary>
    public bool LaunchResult(int index, string typedText, bool openFolder)
    {
        if (index < 0 || index >= _lastResults.Count)
        {
            Log.Warn(Area, $"Launch of result {index} ignored: only {_lastResults.Count} result(s)");
            return false;
        }
        var item = _lastResults[index];
        // Hide first so focus returns to the previous app before the new process starts.
        Hide();
        Launch(item, typedText, openFolder);
        return true;
    }

    /// <summary>Icon of an indexed app/file/folder as PNG, or null. Only indexed paths are served. UI thread.</summary>
    public byte[]? GetIcon(string path)
    {
        if (!_byPath.TryGetValue(path, out var entry)) return null;
        return IconCache.Get(entry.Path, entry.Kind);
    }

    private List<ResultItem> QueryCore(string text)
    {
        var sw = Stopwatch.StartNew();
        var max = Math.Max(1, _config.Current.Launcher.MaxResults);
        List<ResultItem> results;
        string mode;

        if (text.StartsWith('>'))
        {
            mode = "commands";
            var q = text[1..].Trim().ToLowerInvariant();
            var firstWord = q.Split(' ', 2)[0];
            results = _commands.List()
                .Select(c => (c, s: FuzzyScorer.Score(c.Name.ToLowerInvariant(), FuzzyScorer.AcronymOf(c.Name), firstWord)))
                .Where(x => x.s > 0).OrderByDescending(x => x.s).ThenBy(x => x.c.Name)
                .Take(max)
                .Select(x => new ResultItem { Name = x.c.Name, Subtitle = x.c.Help, Kind = EntryKind.Command, Command = x.c.Name })
                .ToList();
        }
        else if (text.StartsWith('!'))
        {
            mode = "run";
            var cmd = text[1..].Trim();
            results = cmd.Length == 0 ? new() :
                new() { new ResultItem { Name = "Run: " + cmd, Subtitle = "Execute via the shell", Kind = EntryKind.Run, Command = cmd } };
        }
        else
        {
            mode = "search";
            var q = text.Trim().ToLowerInvariant();
            results = q.Length == 0 ? RecentItems(max) : Search(q, max);
        }
        // Typed text is not logged (privacy): only the mode, length and outcome.
        Log.Debug(Area, $"Query [{mode}] {text.Length} char(s) -> {results.Count} results in {sw.ElapsedMilliseconds} ms");
        return results;
    }

    private List<ResultItem> RecentItems(int max)
    {
        var list = new List<ResultItem>();
        foreach (var key in _history.Top(max * 2))
        {
            if (_byPath.TryGetValue(key, out var e)) list.Add(ToItem(e));
            if (list.Count >= max) break;
        }
        return list;
    }

    private List<ResultItem> Search(string q, int max)
    {
        var scored = new List<(IndexEntry e, int s)>();
        foreach (var e in _apps)
        {
            var s = FuzzyScorer.Score(e.NameLower, e.Acronym, q);
            if (s > 0) scored.Add((e, s + 300 + _history.Boost(e.Path))); // apps rank ahead of files
        }
        foreach (var e in _files)
        {
            var s = FuzzyScorer.Score(e.NameLower, e.Acronym, q);
            if (s > 0) scored.Add((e, s + _history.Boost(e.Path)));
        }
        return scored.OrderByDescending(x => x.s).ThenBy(x => x.e.Name.Length).Take(max).Select(x => ToItem(x.e)).ToList();
    }

    private static ResultItem ToItem(IndexEntry e) => new()
    {
        Name = e.Name, Path = e.Path, Kind = e.Kind,
        Subtitle = e.Path,
    };

    // ---------------- launching ----------------

    /// <summary>Executes a result. Called by the window after it hid itself.</summary>
    internal void Launch(ResultItem item, string typedText, bool openFolder)
    {
        try
        {
            switch (item.Kind)
            {
                case EntryKind.Command:
                    {
                        // If the user typed a full command line whose first word is a real command, run it as typed.
                        var line = typedText.TrimStart('>', ' ');
                        var first = line.Split(' ', 2)[0];
                        var exact = _commands.List().Any(c => c.Name.Equals(first, StringComparison.OrdinalIgnoreCase));
                        var toRun = exact ? line : item.Command!;
                        Log.Info(Area, $"Running command '{toRun}'");
                        _commands.Execute(toRun, "launcher");
                        break;
                    }
                case EntryKind.Run:
                    RunShell(item.Command!);
                    break;
                default:
                    if (openFolder) OpenContaining(item.Path!);
                    else
                    {
                        Log.Info(Area, $"Launching {item.Kind} '{item.Name}' ({item.Path})");
                        StartPath(item.Path!);
                        _history.Record_(item.Path!);
                    }
                    break;
            }
        }
        catch (Exception ex) { Log.Error(Area, $"Launch of '{item.Name}' failed", ex); }
    }

    private static void StartPath(string path)
    {
        var psi = new ProcessStartInfo(path) { UseShellExecute = true };
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) psi.WorkingDirectory = dir;
        Process.Start(psi);
    }

    private static void OpenContaining(string path)
    {
        Log.Info(Area, $"Opening containing folder of {path}");
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private static void RunShell(string commandLine)
    {
        Log.Info(Area, $"Shell run: {commandLine}");
        string file, args = "";
        var s = commandLine.Trim();
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            if (end < 0) { file = s.Trim('"'); }
            else { file = s[1..end]; args = s[(end + 1)..].Trim(); }
        }
        else
        {
            var sp = s.IndexOf(' ');
            if (sp < 0) file = s; else { file = s[..sp]; args = s[(sp + 1)..].Trim(); }
        }
        try
        {
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // Not a program/document: fall back to cmd so builtins (e.g. "echo", "dir") work too.
            Log.Warn(Area, $"Direct start of '{file}' failed ({ex.Message}); retrying via cmd.exe /c");
            Process.Start(new ProcessStartInfo("cmd.exe", "/c " + s) { UseShellExecute = true });
        }
    }
}
