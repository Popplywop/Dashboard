using System.Runtime.InteropServices;
using System.Text.Json;
using MinShell.Core;
using MinShell.Interop;

namespace MinShell.Launcher;

public enum EntryKind { App, File, Folder, Command, Run }

/// <summary>An indexed item (app shortcut, file or folder).</summary>
internal sealed class IndexEntry
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required EntryKind Kind { get; init; }
    public string NameLower { get; init; } = "";
    public string Acronym { get; init; } = "";

    public static IndexEntry Create(string name, string path, EntryKind kind) => new()
    {
        Name = name, Path = path, Kind = kind,
        NameLower = name.ToLowerInvariant(), Acronym = FuzzyScorer.AcronymOf(name),
    };
}

/// <summary>A row in the result list. The page loads its icon from /api/launcher/icon?path=... .</summary>
public sealed class ResultItem
{
    public required string Name { get; init; }
    public string Subtitle { get; init; } = "";
    public string? Path { get; init; }
    public EntryKind Kind { get; init; }
    /// <summary>For Command rows: the command name. For Run rows: the command line.</summary>
    public string? Command { get; init; }
    public bool HasIcon => Path != null && Kind is EntryKind.App or EntryKind.File or EntryKind.Folder;
}

/// <summary>Shell icons via SHGetFileInfo as PNG bytes, cached by extension (or by path for per-file icons).</summary>
internal static class IconCache
{
    private static readonly Dictionary<string, byte[]?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> PerFileExt = new(StringComparer.OrdinalIgnoreCase)
        { ".lnk", ".exe", ".url", ".appref-ms", ".ico", ".msc", "" };

    /// <summary>UI thread only.</summary>
    public static byte[]? Get(string path, EntryKind kind)
    {
        string key;
        var useAttrs = false;
        if (kind == EntryKind.Folder) { key = "<dir>"; useAttrs = true; }
        else
        {
            var ext = System.IO.Path.GetExtension(path);
            if (PerFileExt.Contains(ext)) key = path;
            else { key = "ext:" + ext; useAttrs = true; }
        }
        if (Cache.TryGetValue(key, out var cached)) return cached;
        var img = Load(path, kind == EntryKind.Folder, useAttrs);
        Cache[key] = img;
        return img;
    }

    private static byte[]? Load(string path, bool dir, bool useAttrs)
    {
        try
        {
            var info = new Native.Lch.SHFILEINFO();
            // Large (32 px) icons: the page draws them at 20 CSS px, which stays crisp up to 160% scaling.
            var flags = Native.Lch.SHGFI_ICON;
            if (useAttrs) flags |= Native.Lch.SHGFI_USEFILEATTRIBUTES;
            var attrs = dir ? Native.Lch.FILE_ATTRIBUTE_DIRECTORY : Native.Lch.FILE_ATTRIBUTE_NORMAL;
            var r = Native.Lch.SHGetFileInfo(path, attrs, ref info, (uint)Marshal.SizeOf<Native.Lch.SHFILEINFO>(), flags);
            if (r == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            {
                Log.Debug("Launcher", $"No icon for {path} (Win32 error {Marshal.GetLastWin32Error()})");
                return null;
            }
            try
            {
                return IconPng.FromHIcon(info.hIcon);
            }
            finally { Native.Lch.DestroyIcon(info.hIcon); }
        }
        catch (Exception ex)
        {
            Log.Warn("Launcher", $"Icon load failed for {path}", ex);
            return null;
        }
    }
}

/// <summary>Fuzzy matching: exact > prefix > word-start/acronym > contains > subsequence.</summary>
internal static class FuzzyScorer
{
    public static string AcronymOf(string name)
    {
        var sb = new System.Text.StringBuilder();
        var start = true;
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c)) { if (start) sb.Append(char.ToLowerInvariant(c)); start = false; }
            else start = true;
        }
        return sb.ToString();
    }

    /// <summary>0 = no match. Both inputs must be lower-case.</summary>
    public static int Score(string name, string acronym, string query)
    {
        if (query.Length == 0) return 1;
        if (query.IndexOf(' ') >= 0)
        {
            var whole = ScoreOne(name, acronym, query);
            var min = int.MaxValue;
            foreach (var tok in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var s = ScoreOne(name, acronym, tok);
                if (s == 0) return whole;
                min = Math.Min(min, s);
            }
            return Math.Max(whole, min == int.MaxValue ? 0 : min);
        }
        return ScoreOne(name, acronym, query);
    }

    private static int ScoreOne(string name, string acronym, string q)
    {
        if (name == q) return 1000;
        if (name.StartsWith(q, StringComparison.Ordinal)) return 800 - Math.Min(name.Length - q.Length, 100) / 5;
        for (var i = 1; i < name.Length; i++)
            if (!char.IsLetterOrDigit(name[i - 1]) && string.CompareOrdinal(name, i, q, 0, q.Length) == 0) return 650 - Math.Min(i, 50) / 5;
        if (q.Length >= 2 && acronym.StartsWith(q, StringComparison.Ordinal)) return 600;
        var idx = name.IndexOf(q, StringComparison.Ordinal);
        if (idx >= 0) return 400 - Math.Min(idx, 50) / 5;
        // subsequence
        var qi = 0; var gaps = 0; var last = -1; var first = -1;
        for (var i = 0; i < name.Length && qi < q.Length; i++)
        {
            if (name[i] != q[qi]) continue;
            if (last >= 0 && i != last + 1) gaps++;
            if (first < 0) first = i;
            last = i; qi++;
        }
        // Reject scattered matches ("note" inside a long title): the matched span must stay compact.
        if (qi != q.Length || last - first + 1 > q.Length * 2 + 1) return 0;
        return Math.Max(20, 150 - gaps * 10);
    }
}

/// <summary>Launch history persisted to %LOCALAPPDATA%\MinShell\launcher-history.json.</summary>
internal sealed class LaunchHistory
{
    public sealed class Record { public int Count { get; set; } public DateTime Last { get; set; } }

    private readonly string _file;

    /// <param name="fileName">File name under %LOCALAPPDATA%\MinShell, or a full path (tests).</param>
    public LaunchHistory(string fileName = "launcher-history.json") =>
        _file = System.IO.Path.IsPathRooted(fileName) ? fileName : System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinShell", fileName);
    private readonly object _lock = new();
    private Dictionary<string, Record> _data = new(StringComparer.OrdinalIgnoreCase);

    public void Load()
    {
        try
        {
            if (!File.Exists(_file)) { Log.Debug("Launcher", "No launch history yet"); return; }
            var d = JsonSerializer.Deserialize<Dictionary<string, Record>>(File.ReadAllText(_file));
            if (d != null) lock (_lock) _data = new Dictionary<string, Record>(d, StringComparer.OrdinalIgnoreCase);
            Log.Info("Launcher", $"Loaded launch history: {_data.Count} entries");
        }
        catch (Exception ex) { Log.Warn("Launcher", $"Could not read {_file}", ex); }
    }

    public int Boost(string key)
    {
        lock (_lock)
        {
            if (!_data.TryGetValue(key, out var r)) return 0;
            var b = Math.Min(r.Count, 30) * 8;
            if ((DateTime.UtcNow - r.Last).TotalDays < 7) b += 20;
            return b;
        }
    }

    public int Count(string key)
    {
        lock (_lock) return _data.TryGetValue(key, out var r) ? r.Count : 0;
    }

    public IReadOnlyList<string> Top(int n)
    {
        lock (_lock)
            return _data.OrderByDescending(kv => kv.Value.Count * 8 + (DateTime.UtcNow - kv.Value.Last).TotalDays switch { < 1 => 40, < 7 => 20, _ => 0 })
                .Take(n).Select(kv => kv.Key).ToList();
    }

    public void Record_(string key)
    {
        string json;
        lock (_lock)
        {
            if (!_data.TryGetValue(key, out var r)) _data[key] = r = new Record();
            r.Count++; r.Last = DateTime.UtcNow;
            json = JsonSerializer.Serialize(_data);
        }
        Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_file)!);
                File.WriteAllText(_file, json);
            }
            catch (Exception ex) { Log.Warn("Launcher", "Could not save launch history", ex); }
        });
    }
}
