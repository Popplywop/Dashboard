namespace MinShell.Core;

// ---------------------------------------------------------------------------
// Service contracts shared between subsystems. Implementations live in their
// own folders; App.xaml.cs wires them together. Events may fire on any thread
// unless stated; UI consumers must marshal with UiThread.
// ---------------------------------------------------------------------------

/// <summary>Tracks top-level, user-facing windows via SetWinEventHook. (Windows/WindowTracker.cs)</summary>
public interface IWindowTracker
{
    /// <summary>A new manageable window appeared (shown/created). UI thread.</summary>
    event Action<IntPtr>? WindowAdded;
    /// <summary>A managed window was destroyed. UI thread.</summary>
    event Action<IntPtr>? WindowRemoved;
    /// <summary>Foreground window changed (IntPtr.Zero when none). UI thread.</summary>
    event Action<IntPtr>? FocusChanged;
    /// <summary>Title of a managed window changed. UI thread.</summary>
    event Action<IntPtr>? TitleChanged;

    IntPtr FocusedWindow { get; }
    IReadOnlyList<IntPtr> ManagedWindows { get; }
    bool IsManageable(IntPtr hwnd);
    string GetTitle(IntPtr hwnd);
    string GetProcessName(IntPtr hwnd);
    void Start();
    void Stop();
}

public sealed record WorkspaceInfo(int Index, string Name, bool IsActive, int WindowCount, bool Attention);

/// <summary>Own virtual desktops: windows not on the active workspace are hidden. (Workspaces/WorkspaceManager.cs)</summary>
public interface IWorkspaceManager
{
    int Count { get; }
    /// <summary>0-based.</summary>
    int ActiveIndex { get; }
    IReadOnlyList<WorkspaceInfo> GetWorkspaces();
    /// <summary>Raised on the UI thread whenever the active workspace or window membership changes.</summary>
    event Action? Changed;
    void SwitchTo(int index);
    void MoveWindowTo(IntPtr hwnd, int index, bool follow = false);
    int? WorkspaceOf(IntPtr hwnd);
    /// <summary>Assigned to <paramref name="index"/>, or sticky (shown on every workspace).</summary>
    bool IsOnWorkspace(IntPtr hwnd, int index);
    /// <summary>Show every window MinShell hid. Called on exit, crash and emergency-restore.</summary>
    void RestoreAllWindows();
    void Start();
    void Stop();
}

public sealed class TrayIcon
{
    public required IntPtr OwnerHwnd { get; init; }
    public required uint Id { get; init; }
    public Guid? Guid { get; set; }
    public uint CallbackMessage { get; set; }
    public uint Version { get; set; }
    /// <summary>The icon as PNG bytes (served to the bar page), or null.</summary>
    public byte[]? IconPng { get; set; }
    /// <summary>Bumped whenever the icon image changes, so the page can bust its image cache.</summary>
    public int IconRevision { get; set; }
    public string Tooltip { get; set; } = "";
    public bool Hidden { get; set; }
    public string ProcessName { get; set; } = "";
    public string Key => Guid?.ToString() ?? $"{OwnerHwnd:X}:{Id}";
}

public enum TrayMouseButton { Left, Right, Middle }

/// <summary>Notification-area host: receives Shell_NotifyIcon calls when MinShell is the shell. (Shell/TrayHost.cs)</summary>
public interface ITrayHost
{
    bool IsActive { get; }
    IReadOnlyList<TrayIcon> Icons { get; }
    /// <summary>UI thread.</summary>
    event Action? IconsChanged;
    /// <summary>Forward a click on the bar to the icon's owning app. screenX/Y in physical pixels.</summary>
    void SendClick(TrayIcon icon, TrayMouseButton button, bool doubleClick, int screenX, int screenY);
    void Start();
    void Stop();
}

/// <summary>Global keybinds via a low-level keyboard hook. (Hotkeys/HotkeyService.cs)</summary>
public interface IHotkeyService
{
    void Apply(IEnumerable<KeybindConfig> keybinds);
    void Start();
    void Stop();
}

/// <summary>The status bar(s), one per monitor. (Bar/BarManager.cs)</summary>
public interface IBarManager
{
    void Start();
    void ApplyConfig(ShellConfig config);
    void Stop();
}
