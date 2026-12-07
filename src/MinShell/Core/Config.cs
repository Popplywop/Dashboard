using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MinShell.Core;

// ---------------------------------------------------------------------------
// Config schema. File: %USERPROFILE%\.dashboard\config.json (JSON with comments).
// Written with defaults on first run; hot-reloaded on save.
// ---------------------------------------------------------------------------

public sealed class ShellConfig
{
    public GeneralConfig General { get; set; } = new();
    public BarConfig Bar { get; set; } = new();
    public WorkspacesConfig Workspaces { get; set; } = new();
    public SnapConfig Snap { get; set; } = new();
    public LauncherConfig Launcher { get; set; } = new();
    public List<KeybindConfig> Keybinds { get; set; } = KeybindConfig.Defaults();
}

public sealed class GeneralConfig
{
    /// <summary>Debug | Info | Warn | Error</summary>
    public string LogLevel { get; set; } = "Debug";
    /// <summary>When explorer.exe is running (not shell mode), hide its taskbar while MinShell runs.</summary>
    public bool HideWindowsTaskbar { get; set; } = true;
    /// <summary>Commands executed once at startup, e.g. "exec C:\\tools\\foo.exe".</summary>
    public List<string> StartupCommands { get; set; } = new();
    /// <summary>Program used by the "explorer" command to open a file manager window.</summary>
    public string FileManager { get; set; } = "explorer.exe";
    /// <summary>Program used by the "terminal" command.</summary>
    public string Terminal { get; set; } = "wt.exe";
}

public sealed class BarConfig
{
    public bool Enabled { get; set; } = true;
    /// <summary>top | bottom</summary>
    public string Position { get; set; } = "top";
    public double Height { get; set; } = 30;
    /// <summary>Outer margin (px) around the bar; >0 gives a floating-pill look.</summary>
    public double Margin { get; set; } = 0;
    public double CornerRadius { get; set; } = 0;
    public double Padding { get; set; } = 8;
    /// <summary>Window material behind the page: none (see-through; the CSS background shows) | acrylic | mica.
    /// Windows 11 draws acrylic/mica only for the active window, and the bar never activates, so "none" is the default.</summary>
    public string Backdrop { get; set; } = "none";
    public string FontFamily { get; set; } = "Segoe UI Variable Text, Segoe UI";
    public double FontSize { get; set; } = 12;
    /// <summary>Colors: #AARRGGBB, #RRGGBB, or any CSS color (they become CSS variables, see theme.css).</summary>
    public string Background { get; set; } = "#E6101216";
    public string Foreground { get; set; } = "#E4E4E7";
    public string Accent { get; set; } = "#7AA2F7";
    public string Muted { get; set; } = "#71717A";
    public string Warning { get; set; } = "#F7768E";
    /// <summary>"all" | "primary"</summary>
    public string Monitors { get; set; } = "all";
    /// <summary>Widget ids, laid out left / center / right.
    /// Known: launcher, workspaces, window-title, clock, date, cpu, memory, network, volume, battery, tray, views.
    /// Custom widgets can be added in the user web folder (see README).</summary>
    public List<string> Left { get; set; } = new() { "launcher", "workspaces", "window-title" };
    public List<string> Center { get; set; } = new() { "clock" };
    public List<string> Right { get; set; } = new() { "tray", "cpu", "memory", "network", "volume", "battery", "date" };
    public string ClockFormat { get; set; } = "HH:mm";
    public string DateFormat { get; set; } = "ddd d MMM";
    /// <summary>Hide workspaces that have no windows (except the active one).</summary>
    public bool HideEmptyWorkspaces { get; set; } = false;
}

public sealed class WorkspacesConfig
{
    public int Count { get; set; } = 9;
    /// <summary>Optional display names, index 0 = workspace 1. Missing entries use the number.</summary>
    public List<string> Names { get; set; } = new();
    /// <summary>Process names (without .exe) that are never managed / never hidden.</summary>
    public List<string> IgnoreProcesses { get; set; } = new() { "MinShell" };
    /// <summary>Process name -> workspace number (1-based) rules applied when a window first appears.</summary>
    public Dictionary<string, int> AssignRules { get; set; } = new();
}

public sealed class SnapConfig
{
    /// <summary>Gap in px between snapped windows and screen edges.</summary>
    public int Gap { get; set; } = 8;
    /// <summary>Center command size as fraction of work area.</summary>
    public double CenterWidth { get; set; } = 0.6;
    public double CenterHeight { get; set; } = 0.7;
}

public sealed class LauncherConfig
{
    public int MaxResults { get; set; } = 8;
    /// <summary>Extra folders indexed (in addition to Start Menu folders).</summary>
    public List<string> ExtraFolders { get; set; } = new();
    /// <summary>Index files in the user's profile folders (Desktop, Documents, Downloads) for file search.</summary>
    public bool IndexUserFiles { get; set; } = true;
    /// <summary>Window material behind the launcher page: acrylic | mica | none.</summary>
    public string Backdrop { get; set; } = "acrylic";
}

public sealed class KeybindConfig
{
    /// <summary>e.g. "alt+shift+1", "win+enter", "ctrl+alt+shift+x"</summary>
    public string Keys { get; set; } = "";
    /// <summary>Command line, e.g. "workspace 1", "snap left", "exec notepad.exe"</summary>
    public string Command { get; set; } = "";

    public KeybindConfig() { }
    public KeybindConfig(string keys, string command) { Keys = keys; Command = command; }

    public static List<KeybindConfig> Defaults()
    {
        var list = new List<KeybindConfig>();
        for (var i = 1; i <= 9; i++)
        {
            list.Add(new($"alt+{i}", $"workspace {i}"));
            list.Add(new($"alt+shift+{i}", $"move-to-workspace {i}"));
        }
        list.AddRange(new KeybindConfig[]
        {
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
        });
        return list;
    }
}

/// <summary>Loads/saves config and raises <see cref="Changed"/> when the file is edited.</summary>
public sealed class ConfigService : IDisposable
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounce;

    public ConfigService(string? configDirectory = null) =>
        ConfigDirectory = configDirectory ?? ConfigPaths.DefaultDirectory;

    public string ConfigDirectory { get; }
    public string ConfigPath => Path.Combine(ConfigDirectory, "config.json");
    public string RulesPath => Path.Combine(ConfigDirectory, "rules.json");
    /// <summary>User override folder for the dashboard pages.</summary>
    public string WwwDirectory => Path.Combine(ConfigDirectory, "www");

    public ShellConfig Current { get; private set; } = new();

    /// <summary>Raised on a background thread after a successful reload. Marshal to UI yourself.</summary>
    public event Action<ShellConfig>? Changed;

    public ShellConfig Load()
    {
        Directory.CreateDirectory(ConfigDirectory);
        if (!File.Exists(ConfigPath))
        {
            Log.Info("Config", $"No config found, writing defaults to {ConfigPath}");
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(new ShellConfig(), JsonOptions));
        }
        try
        {
            var json = File.ReadAllText(ConfigPath);
            var cfg = JsonSerializer.Deserialize<ShellConfig>(json, JsonOptions) ?? new ShellConfig();
            // An empty keybinds array is honoured; a missing one gets defaults via the initializer.
            Current = cfg;
            Log.SetLevel(cfg.General.LogLevel);
            Log.Info("Config", $"Loaded {ConfigPath}: {cfg.Keybinds.Count} keybinds, {cfg.Workspaces.Count} workspaces, bar {(cfg.Bar.Enabled ? cfg.Bar.Position : "disabled")}");
        }
        catch (Exception ex)
        {
            Log.Error("Config", $"Failed to parse {ConfigPath}; keeping previous config", ex);
        }
        return Current;
    }

    public void Watch()
    {
        _watcher = new FileSystemWatcher(ConfigDirectory, "config.json")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            EnableRaisingEvents = true,
        };
        _debounce = new System.Threading.Timer(_ => Reload(), null, Timeout.Infinite, Timeout.Infinite);
        FileSystemEventHandler onChange = (_, e) =>
        {
            Log.Debug("Config", $"File event {e.ChangeType} on {e.Name}");
            _debounce.Change(300, Timeout.Infinite);
        };
        _watcher.Changed += onChange;
        _watcher.Created += onChange;
        _watcher.Renamed += (_, e) => onChange(_, e);
        Log.Info("Config", "Watching config for changes");
    }

    public void Reload()
    {
        Log.Info("Config", "Reloading config");
        Load();
        Log.Guard("Config", "Changed handlers", () => Changed?.Invoke(Current));
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
    }
}
