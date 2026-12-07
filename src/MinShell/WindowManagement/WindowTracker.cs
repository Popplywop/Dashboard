using System.IO;
using MinShell.Core;
using MinShell.Interop;
using MinShell.Rules;

namespace MinShell.WindowManagement;

/// <summary>
/// Tracks top-level user-facing windows through SetWinEventHook (out-of-context, installed on the UI thread,
/// so every callback and every event we raise is on the UI thread).
///
/// Interplay with the WorkspaceManager: windows the manager hides with SW_HIDE fire EVENT_OBJECT_HIDE.
/// Those are recorded in the hidden-by-us set and stay managed. Only EVENT_OBJECT_DESTROY, !IsWindow
/// or a hide/cloak done by the application itself removes a window.
/// A slow reconcile sweep repairs anything the hooks may have missed.
/// </summary>
public sealed class WindowTracker : IWindowTracker
{
    private const string Area = "Tracker";

    // Window classes that are shell/system plumbing, never user windows.
    private static readonly HashSet<string> DenyClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
        "Windows.UI.Composition.DesktopWindowContentBridge", "ForegroundStaging", "ApplicationManager_DesktopShellWindow",
        "TaskListThumbnailWnd", "TaskListOverlayWnd", "Shell_InputSwitchTopLevelWindow", "tooltips_class32", "#32768",
        "SysShadow", "EdgeUiInputTopWndClass", "Xaml_WindowedPopupClass", "MultitaskingViewFrame",
        "ImmersiveLauncher", "SearchPane", "NativeHWNDHost",
        "Windows.Internal.Shell.TabProxyWindow", "MSCTFIME UI", "IME",
    };

    private readonly ConfigService _config;
    private readonly RulesStore? _rules;
    private readonly List<IntPtr> _managed = new();
    private readonly HashSet<IntPtr> _managedSet = new();
    private readonly HashSet<IntPtr> _hiddenByUs = new();
    private readonly object _hiddenLock = new();
    private readonly Dictionary<uint, string> _procNames = new();
    private readonly List<IntPtr> _hooks = new();
    private readonly Dictionary<IntPtr, long> _titleLogTick = new(); // rate limit for animated titles (spinners etc.)
    private readonly uint _ownPid = (uint)Environment.ProcessId;

    private Native.WmWinEventProc? _proc;   // kept in a field: the GC must not collect the hook delegate
    private System.Windows.Forms.Timer? _reconcileTimer;
    private IntPtr _focused;
    private bool _started;

    public WindowTracker(ConfigService config, RulesStore? rules = null) { _config = config; _rules = rules; }

    public event Action<IntPtr>? WindowAdded;
    public event Action<IntPtr>? WindowRemoved;
    public event Action<IntPtr>? FocusChanged;
    public event Action<IntPtr>? TitleChanged;

    /// <summary>
    /// A managed window we hid became visible again without us (app activated itself, e.g. from a
    /// notification). The WorkspaceManager decides what to do. UI thread.
    /// </summary>
    internal event Action<IntPtr>? ShownExternally;

    /// <summary>Managed window that was foreground most recently (survives focus moving to the bar/launcher).</summary>
    internal IntPtr LastManagedFocus { get; private set; }

    public IntPtr FocusedWindow => _focused;
    public IReadOnlyList<IntPtr> ManagedWindows => _managed.ToArray();

    // ------------------------------------------------------------------ hidden-by-us bookkeeping

    internal bool IsHiddenByUs(IntPtr hwnd) { lock (_hiddenLock) return _hiddenByUs.Contains(hwnd); }

    internal void SetHiddenByUs(IntPtr hwnd, bool hidden)
    {
        lock (_hiddenLock) { if (hidden) _hiddenByUs.Add(hwnd); else _hiddenByUs.Remove(hwnd); }
    }

    internal IReadOnlyList<IntPtr> HiddenSnapshot() { lock (_hiddenLock) return _hiddenByUs.ToArray(); }

    // ------------------------------------------------------------------ lifecycle

    public void Start()
    {
        if (_started) return;
        _started = true;
        _proc = OnWinEvent;

        InstallHook(Native.WmEvents.OBJECT_DESTROY, Native.WmEvents.OBJECT_HIDE, "destroy/show/hide");
        InstallHook(Native.WmEvents.SYSTEM_FOREGROUND, Native.WmEvents.SYSTEM_FOREGROUND, "foreground");
        InstallHook(Native.WmEvents.OBJECT_NAMECHANGE, Native.WmEvents.OBJECT_NAMECHANGE, "namechange");
        InstallHook(Native.WmEvents.SYSTEM_MINIMIZESTART, Native.WmEvents.SYSTEM_MINIMIZEEND, "minimize");
        InstallHook(Native.WmEvents.OBJECT_CLOAKED, Native.WmEvents.OBJECT_UNCLOAKED, "cloak");

        using (new LogTimer(Area, "initial window enumeration"))
        {
            Native.EnumWindows((h, _) => { Log.Guard(Area, "initial enum", () => TryAdd(h, "initial scan")); return true; }, IntPtr.Zero);
        }
        Log.Info(Area, $"Started: {_managed.Count} managed windows, process names resolved for {_procNames.Count} pids");

        var fg = Native.GetForegroundWindow();
        if (_managedSet.Contains(fg)) { _focused = fg; LastManagedFocus = fg; }

        _reconcileTimer = UiThread.CreateTimer(5000, Reconcile, Area, "reconcile");
        _reconcileTimer.Start();
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        _reconcileTimer?.Stop();
        foreach (var h in _hooks)
            if (!Native.WmUnhookWinEvent(h))
                Log.Warn(Area, $"UnhookWinEvent failed, error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
        _hooks.Clear();
        Log.Info(Area, "Stopped, hooks removed");
    }

    private void InstallHook(uint min, uint max, string what)
    {
        var h = Native.WmSetWinEventHook(min, max, IntPtr.Zero, _proc!, 0, 0,
            Native.WmEvents.WINEVENT_OUTOFCONTEXT | Native.WmEvents.WINEVENT_SKIPOWNPROCESS);
        if (h == IntPtr.Zero)
            Log.Error(Area, $"SetWinEventHook({what}) failed, error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
        else
        {
            _hooks.Add(h);
            Log.Info(Area, $"WinEvent hook installed: {what} (0x{min:X}-0x{max:X})");
        }
    }

    // ------------------------------------------------------------------ event handling

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (hwnd == IntPtr.Zero || idObject != Native.WmEvents.OBJID_WINDOW || idChild != 0) return;
            switch (evt)
            {
                case Native.WmEvents.OBJECT_SHOW: HandleShown(hwnd); break;
                case Native.WmEvents.OBJECT_HIDE: HandleHidden(hwnd); break;
                case Native.WmEvents.OBJECT_DESTROY: Remove(hwnd, "destroyed"); break;
                case Native.WmEvents.SYSTEM_FOREGROUND: HandleForeground(hwnd); break;
                case Native.WmEvents.OBJECT_NAMECHANGE:
                    if (_managedSet.Contains(hwnd))
                    {
                        // Some apps animate their title every second; log at most one change per window per 10 s.
                        var now = Environment.TickCount64;
                        if (!_titleLogTick.TryGetValue(hwnd, out var last) || now - last > 10_000)
                        {
                            _titleLogTick[hwnd] = now;
                            Log.Debug(Area, $"Title changed (further changes of this window not logged for 10 s): {Native.Describe(hwnd)}");
                        }
                        TitleChanged?.Invoke(hwnd);
                    }
                    else TryAdd(hwnd, "title appeared", logReject: false);
                    break;
                case Native.WmEvents.SYSTEM_MINIMIZESTART:
                    if (_managedSet.Contains(hwnd)) Log.Debug(Area, $"Minimized: {Native.Describe(hwnd)}");
                    break;
                case Native.WmEvents.SYSTEM_MINIMIZEEND:
                    if (_managedSet.Contains(hwnd)) Log.Debug(Area, $"Restored from minimize: {Native.Describe(hwnd)}");
                    else TryAdd(hwnd, "restored from minimize", logReject: false);
                    break;
                case Native.WmEvents.OBJECT_CLOAKED:
                    // Cloaking by someone else (native virtual desktops, suspended UWP). Minimised UWP apps are
                    // cloaked too, so keep those.
                    if (_managedSet.Contains(hwnd) && !IsHiddenByUs(hwnd) && !Native.IsIconic(hwnd))
                        Remove(hwnd, "cloaked");
                    break;
                case Native.WmEvents.OBJECT_UNCLOAKED: TryAdd(hwnd, "uncloaked", logReject: false); break;
            }
        }
        catch (Exception ex) { Log.Error(Area, $"WinEvent 0x{evt:X} for 0x{hwnd.ToInt64():X} failed", ex); }
    }

    private void HandleShown(IntPtr hwnd)
    {
        if (_managedSet.Contains(hwnd))
        {
            // A window we hid is visible again and we did not do it (our own shows clear the flag first).
            if (IsHiddenByUs(hwnd) && Native.IsWindowVisible(hwnd))
            {
                Log.Info(Area, $"Hidden window showed itself: {Native.Describe(hwnd)}");
                ShownExternally?.Invoke(hwnd);
            }
            return;
        }
        TryAdd(hwnd, "shown");
    }

    private void HandleHidden(IntPtr hwnd)
    {
        if (!_managedSet.Contains(hwnd)) return;
        if (IsHiddenByUs(hwnd)) { Log.Debug(Area, $"Hide event for window hidden by workspaces (kept): 0x{hwnd.ToInt64():X}"); return; }
        if (Native.IsWindowVisible(hwnd)) return; // stale event, window was shown again
        Remove(hwnd, "hidden by the application itself");
    }

    private void HandleForeground(IntPtr hwnd)
    {
        if (!_managedSet.Contains(hwnd)) TryAdd(hwnd, "became foreground", logReject: false);
        var next = _managedSet.Contains(hwnd) ? hwnd : IntPtr.Zero;
        if (next != IntPtr.Zero) LastManagedFocus = next;
        if (next == _focused) return;
        _focused = next;
        Log.Debug(Area, $"Focus -> {(next == IntPtr.Zero ? $"unmanaged 0x{hwnd.ToInt64():X} [{Native.GetWindowClass(hwnd)}]" : Native.Describe(next))}");
        FocusChanged?.Invoke(next);
    }

    // ------------------------------------------------------------------ membership

    private bool TryAdd(IntPtr hwnd, string reason, bool logReject = true)
    {
        if (_managedSet.Contains(hwnd)) return false;
        var rejection = Evaluate(hwnd);
        if (rejection != null)
        {
            if (logReject) Log.Debug(Area, $"Not managing 0x{hwnd.ToInt64():X} ({reason}): {rejection}");
            return false;
        }
        _managedSet.Add(hwnd);
        _managed.Add(hwnd);
        Log.Info(Area, $"Managing window ({reason}): {Native.Describe(hwnd)} proc={GetProcessName(hwnd)}");
        WindowAdded?.Invoke(hwnd);
        return true;
    }

    private void Remove(IntPtr hwnd, string reason)
    {
        if (!_managedSet.Remove(hwnd)) return;
        _managed.Remove(hwnd);
        var wasHidden = IsHiddenByUs(hwnd);
        SetHiddenByUs(hwnd, false);
        _titleLogTick.Remove(hwnd);
        if (_focused == hwnd) _focused = IntPtr.Zero;
        if (LastManagedFocus == hwnd) LastManagedFocus = IntPtr.Zero;
        Log.Info(Area, $"Unmanaging window ({reason}{(wasHidden ? ", was hidden by workspaces" : "")}): 0x{hwnd.ToInt64():X}");
        WindowRemoved?.Invoke(hwnd);
    }

    /// <summary>Stops managing a window that became ignored (a rule changed or its title now matches one).</summary>
    internal void Unmanage(IntPtr hwnd, string reason) => Remove(hwnd, reason);

    /// <summary>Repairs missed events: drops dead/invisible windows, picks up windows we never heard about.</summary>
    private void Reconcile()
    {
        foreach (var h in _managed.ToArray())
        {
            if (!Native.IsWindow(h)) { Remove(h, "reconcile: window no longer exists"); continue; }
            if (IsHiddenByUs(h)) continue;
            if (!Native.IsWindowVisible(h)) Remove(h, "reconcile: not visible");
            else if (Native.IsCloaked(h) && !Native.IsIconic(h)) Remove(h, "reconcile: cloaked");
        }
        Native.EnumWindows((h, _) => { Log.Guard(Area, "reconcile enum", () => TryAdd(h, "reconcile: missed event", logReject: false)); return true; }, IntPtr.Zero);
        if (_procNames.Count > 1024) _procNames.Clear(); // pid reuse safety / bounded memory
    }

    // ------------------------------------------------------------------ queries

    public bool IsManageable(IntPtr hwnd)
    {
        if (_managedSet.Contains(hwnd) && IsHiddenByUs(hwnd)) return Native.IsWindow(hwnd);
        return Evaluate(hwnd) == null;
    }

    /// <summary>Returns null when the window is manageable, otherwise the reason it is not.</summary>
    private string? Evaluate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return "not a window";
        if (!Native.IsWindowVisible(hwnd)) return "not visible";
        var style = Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64() & 0xFFFFFFFFL;
        var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64() & 0xFFFFFFFFL;
        if ((style & Native.WS_CHILD) != 0) return "child window";
        if (Native.GetAncestor(hwnd, Native.WmGA_ROOT) != hwnd) return "not top-level";
        if (Native.IsCloaked(hwnd)) return "cloaked";
        if (Native.GetWindowTextLength(hwnd) <= 0) return "no title";

        var appWindow = (ex & Native.WS_EX_APPWINDOW) != 0;
        if (Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero && !appWindow) return "has owner";
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 && !appWindow) return "tool window";

        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == _ownPid) return "own process";

        var cls = Native.GetWindowClass(hwnd);
        if (DenyClasses.Contains(cls)) return $"denied class {cls}";

        var proc = GetProcessName(hwnd);
        foreach (var ignored in _config.Current.Workspaces.IgnoreProcesses)
            if (string.Equals(StripExe(ignored), proc, StringComparison.OrdinalIgnoreCase))
                return $"ignored process {proc}";

        if (_rules != null)
        {
            var outcome = RuleResolver.Resolve(_rules.Current, new WindowFacts(proc, cls, Native.GetWindowTitle(hwnd)),
                new Dictionary<string, int>(), 1);
            if (outcome.Ignore) return $"ignored by {outcome.Source}";
        }
        return null;
    }

    internal static string StripExe(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    public string GetTitle(IntPtr hwnd) => Native.GetWindowTitle(hwnd);

    public string GetProcessName(IntPtr hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return "";
        if (_procNames.TryGetValue(pid, out var cached)) return cached;

        var name = "";
        var h = Native.WmOpenProcess(Native.WmPROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h != IntPtr.Zero)
        {
            try
            {
                var sb = new System.Text.StringBuilder(1024);
                var size = sb.Capacity;
                if (Native.WmQueryFullProcessImageName(h, 0, sb, ref size))
                    name = Path.GetFileNameWithoutExtension(sb.ToString());
            }
            finally { Native.WmCloseHandle(h); }
        }
        if (name.Length == 0)
        {
            try { name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
            catch (Exception ex) { Log.Debug(Area, $"Process name lookup failed for pid {pid}: {ex.Message}"); }
        }
        if (name.Length > 0) _procNames[pid] = name;
        return name;
    }
}
