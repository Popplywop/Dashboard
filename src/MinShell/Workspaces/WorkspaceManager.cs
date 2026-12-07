using System.Diagnostics;
using System.IO;
using System.Text.Json;
using MinShell.Core;
using MinShell.Interop;
using MinShell.WindowManagement;

namespace MinShell.Workspaces;

/// <summary>
/// Own virtual desktops. Workspaces are global across monitors; windows that are not on the active
/// workspace are hidden with SW_HIDE (and kept managed by the tracker, see WindowTracker).
///
/// Safety net: every time the hidden set changes it is written to %LOCALAPPDATA%\MinShell\hidden-windows.json
/// so that a crash cannot leave windows invisible forever (RecoverOrphanedWindows at next start / --restore).
/// All members run on the UI thread (RestoreAllWindows is additionally tolerant of crash-handler threads).
/// </summary>
public sealed class WorkspaceManager : IWorkspaceManager
{
    private const string Area = "Workspaces";
    private const int MaxWorkspaces = 20;
    private const long OwnActionWindowMs = 1000;

    private static readonly string HiddenFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinShell", "hidden-windows.json");

    private sealed record HiddenEntry(long Hwnd, uint Pid, string Title, string Class);

    private readonly WindowTracker _tracker;
    private readonly ConfigService _config;
    private readonly Dictionary<IntPtr, int> _assign = new();
    private readonly Dictionary<int, IntPtr> _lastFocus = new();
    private readonly Dictionary<IntPtr, long> _ownActionTick = new();      // hwnd -> tick of our last hide/show
    private readonly Dictionary<IntPtr, long> _externalSwitchTick = new(); // loop guard for self-showing windows
    private int _active;
    private bool _started;
    private string _lastPersisted = "";

    public WorkspaceManager(IWindowTracker tracker, ConfigService config)
    {
        _tracker = tracker as WindowTracker
                   ?? throw new ArgumentException("WorkspaceManager requires the MinShell WindowTracker", nameof(tracker));
        _config = config;
    }

    public event Action? Changed;

    public int Count => Math.Clamp(_config.Current.Workspaces.Count, 1, MaxWorkspaces);
    public int ActiveIndex => _active;

    // ------------------------------------------------------------------ crash recovery (static)

    /// <summary>
    /// Re-shows windows a previous (crashed) run left hidden. Safe to call before anything else.
    /// A window is only touched when it still exists, still belongs to the recorded process and is still hidden.
    /// </summary>
    public static void RecoverOrphanedWindows()
    {
        try
        {
            if (!File.Exists(HiddenFilePath)) { Log.Info(Area, "Recovery: no hidden-windows file, nothing to recover"); return; }
            var json = File.ReadAllText(HiddenFilePath);
            var entries = JsonSerializer.Deserialize<List<HiddenEntry>>(json) ?? new();
            Log.Info(Area, $"Recovery: {entries.Count} window(s) recorded as hidden by a previous run");
            foreach (var e in entries)
            {
                try
                {
                    var hwnd = new IntPtr(e.Hwnd);
                    if (!Native.IsWindow(hwnd)) { Log.Info(Area, $"Recovery: 0x{e.Hwnd:X} '{e.Title}' no longer exists"); continue; }
                    Native.GetWindowThreadProcessId(hwnd, out var pid);
                    if (pid != e.Pid || Native.GetWindowClass(hwnd) != e.Class)
                    { Log.Warn(Area, $"Recovery: 0x{e.Hwnd:X} '{e.Title}' was reused by another window (pid {pid}), skipping"); continue; }
                    if (Native.IsWindowVisible(hwnd)) { Log.Info(Area, $"Recovery: 0x{e.Hwnd:X} '{e.Title}' is already visible"); continue; }
                    Native.ShowWindow(hwnd, Native.SW_SHOWNA);
                    Log.Info(Area, $"Recovery: re-showed 0x{e.Hwnd:X} '{e.Title}' [{e.Class}] pid {e.Pid}");
                }
                catch (Exception ex) { Log.Error(Area, $"Recovery of 0x{e.Hwnd:X} failed", ex); }
            }
        }
        catch (Exception ex) { Log.Error(Area, "Recovery failed", ex); }
        finally
        {
            try { File.Delete(HiddenFilePath); } catch (Exception ex) { Log.Warn(Area, "Could not delete hidden-windows file", ex); }
        }
    }

    // ------------------------------------------------------------------ lifecycle

    public void Start()
    {
        if (_started) return;
        _started = true;
        _active = 0;
        _tracker.WindowAdded += OnWindowAdded;
        _tracker.WindowRemoved += OnWindowRemoved;
        _tracker.FocusChanged += OnFocusChanged;
        _tracker.ShownExternally += OnShownExternally;
        _config.Changed += OnConfigChanged;

        foreach (var h in _tracker.ManagedWindows) Guarded("assign initial window", () => Assign(h, "initial"));
        Persist();
        Log.Info(Area, $"Started: {Count} workspaces, active #{_active + 1}, {_assign.Count} windows assigned");
        RaiseChanged();
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        _tracker.WindowAdded -= OnWindowAdded;
        _tracker.WindowRemoved -= OnWindowRemoved;
        _tracker.FocusChanged -= OnFocusChanged;
        _tracker.ShownExternally -= OnShownExternally;
        _config.Changed -= OnConfigChanged;
        Log.Info(Area, "Stopped");
    }

    // ------------------------------------------------------------------ queries

    public IReadOnlyList<WorkspaceInfo> GetWorkspaces()
    {
        var names = _config.Current.Workspaces.Names;
        var list = new List<WorkspaceInfo>(Count);
        for (var i = 0; i < Count; i++)
        {
            var name = i < names.Count && !string.IsNullOrWhiteSpace(names[i]) ? names[i] : (i + 1).ToString();
            list.Add(new WorkspaceInfo(i, name, i == _active, _assign.Count(kv => kv.Value == i)));
        }
        return list;
    }

    public int? WorkspaceOf(IntPtr hwnd) => _assign.TryGetValue(hwnd, out var ws) ? ws : null;

    // ------------------------------------------------------------------ switching / moving

    public void SwitchTo(int index) => SwitchInternal(index, IntPtr.Zero, "command");

    private void SwitchInternal(int index, IntPtr focusHwnd, string why)
    {
        if (index < 0 || index >= Count) { Log.Warn(Area, $"SwitchTo({index}) ignored: out of range (0..{Count - 1})"); return; }
        var sw = Stopwatch.StartNew();
        var prev = _active;
        _active = index;

        var windows = _tracker.ManagedWindows;
        var toShow = new List<IntPtr>();
        var toHide = new List<IntPtr>();
        foreach (var w in windows)
        {
            if (!_assign.TryGetValue(w, out var ws)) { _assign[w] = ws = index; } // raced with WindowAdded
            if (ws == index) { if (_tracker.IsHiddenByUs(w)) toShow.Add(w); }
            else if (!_tracker.IsHiddenByUs(w) && Native.IsWindowVisible(w)) toHide.Add(w);
        }

        // Shows before hides so the screen is never empty in between (less flicker).
        foreach (var w in toShow) ShowWindowNow(w, $"switching to workspace {index + 1}");
        var showMs = sw.ElapsedMilliseconds;
        var hidden = 0;
        foreach (var w in toHide) if (HideWindowNow(w, $"switching away to workspace {index + 1}")) hidden++;
        Persist();

        var target = focusHwnd != IntPtr.Zero ? focusHwnd : PickFocus(index);
        if (target != IntPtr.Zero)
        {
            Log.Debug(Area, $"Focusing {Native.Describe(target)}");
            Native.ForceForeground(target);
        }
        else Log.Debug(Area, $"No window to focus on workspace {index + 1}");

        Log.Info(Area, $"Workspace {prev + 1} -> {index + 1} ({why}): showed {toShow.Count}, hid {hidden}/{toHide.Count}, " +
                       $"show phase {showMs} ms, total {sw.ElapsedMilliseconds} ms");
        RaiseChanged();
    }

    public void MoveWindowTo(IntPtr hwnd, int index, bool follow = false)
    {
        if (index < 0 || index >= Count) { Log.Warn(Area, $"MoveWindowTo({index}) ignored: out of range"); return; }
        if (!_assign.TryGetValue(hwnd, out var from)) { Log.Warn(Area, $"MoveWindowTo: window not managed: 0x{hwnd.ToInt64():X}"); return; }
        _assign[hwnd] = index;
        Log.Info(Area, $"Move {Native.Describe(hwnd)} workspace {from + 1} -> {index + 1}{(follow ? " (following)" : "")}");

        if (follow) { SwitchInternal(index, hwnd, "move-to-workspace follow"); return; }

        if (index != _active) HideWindowNow(hwnd, $"moved to workspace {index + 1}");
        else if (_tracker.IsHiddenByUs(hwnd)) ShowWindowNow(hwnd, "moved to active workspace");
        Persist();

        // The moved window may have been focused: hand focus to something still visible here.
        if (_lastFocus.TryGetValue(from, out var lf) && lf == hwnd) _lastFocus.Remove(from);
        if (index != _active && Native.GetForegroundWindow() is var fg && (fg == hwnd || fg == IntPtr.Zero || !Native.IsWindowVisible(fg)))
        {
            var next = PickFocus(_active);
            if (next != IntPtr.Zero) Native.ForceForeground(next);
        }
        RaiseChanged();
    }

    /// <summary>Remembered last-focused window of the workspace, else the top-most visible one in z-order.</summary>
    private IntPtr PickFocus(int index)
    {
        bool Usable(IntPtr w) => _assign.TryGetValue(w, out var ws) && ws == index
                                 && Native.IsWindow(w) && Native.IsWindowVisible(w) && !Native.IsIconic(w);
        if (_lastFocus.TryGetValue(index, out var last) && Usable(last)) return last;

        var found = IntPtr.Zero;
        Native.EnumWindows((h, _) => { if (Usable(h)) { found = h; return false; } return true; }, IntPtr.Zero); // top-down z-order
        return found;
    }

    // ------------------------------------------------------------------ hide / show primitives

    private bool HideWindowNow(IntPtr hwnd, string why)
    {
        if (!Native.IsWindow(hwnd)) return false;
        _ownActionTick[hwnd] = Environment.TickCount64;
        _tracker.SetHiddenByUs(hwnd, true); // set first: the HIDE event may be dispatched right after the call
        if (Native.WmIsHungAppWindow(hwnd)) Native.ShowWindowAsync(hwnd, Native.SW_HIDE); // never block the shell on a hung app
        else Native.ShowWindow(hwnd, Native.SW_HIDE);
        if (Native.IsWindowVisible(hwnd) && !Native.WmIsHungAppWindow(hwnd))
        {
            _tracker.SetHiddenByUs(hwnd, false);
            Log.Warn(Area, $"Hide FAILED (window still visible; elevated or refusing?) {Native.Describe(hwnd)}, last error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
            return false;
        }
        Log.Debug(Area, $"Hid ({why}): {Native.Describe(hwnd)}");
        return true;
    }

    private void ShowWindowNow(IntPtr hwnd, string why)
    {
        _ownActionTick[hwnd] = Environment.TickCount64;
        _tracker.SetHiddenByUs(hwnd, false); // clear first so the SHOW event is recognised as ours
        if (!Native.IsWindow(hwnd)) return;
        // SW_SHOWNA: show without activating and keep a minimised window minimised.
        if (Native.WmIsHungAppWindow(hwnd)) Native.ShowWindowAsync(hwnd, Native.SW_SHOWNA);
        else Native.ShowWindow(hwnd, Native.SW_SHOWNA);
        Log.Debug(Area, $"Showed ({why}): {Native.Describe(hwnd)}");
    }

    private bool RecentlyOwn(IntPtr hwnd) =>
        _ownActionTick.TryGetValue(hwnd, out var t) && Environment.TickCount64 - t < OwnActionWindowMs;

    // ------------------------------------------------------------------ tracker events

    private void OnWindowAdded(IntPtr hwnd) => Guarded("window added", () =>
    {
        Assign(hwnd, "new window");
        Persist();
        RaiseChanged();
    });

    private void Assign(IntPtr hwnd, string reason)
    {
        var target = _active;
        var why = "active workspace";
        var proc = _tracker.GetProcessName(hwnd);
        foreach (var (key, value) in _config.Current.Workspaces.AssignRules)
        {
            if (!string.Equals(WindowTracker.StripExe(key), proc, StringComparison.OrdinalIgnoreCase)) continue;
            if (value >= 1 && value <= Count) { target = value - 1; why = $"rule '{key}' -> {value}"; }
            else Log.Warn(Area, $"Assign rule '{key}' -> {value} is out of range 1..{Count}, ignored");
            break;
        }
        _assign[hwnd] = target;
        Log.Info(Area, $"Assigned ({reason}) {Native.Describe(hwnd)} proc={proc} to workspace {target + 1} via {why}");
        if (target != _active && !_tracker.IsHiddenByUs(hwnd)) HideWindowNow(hwnd, $"assigned to workspace {target + 1} by {why}");
    }

    private void OnWindowRemoved(IntPtr hwnd) => Guarded("window removed", () =>
    {
        _assign.Remove(hwnd);
        _ownActionTick.Remove(hwnd);
        _externalSwitchTick.Remove(hwnd);
        foreach (var k in _lastFocus.Where(kv => kv.Value == hwnd).Select(kv => kv.Key).ToList()) _lastFocus.Remove(k);
        Persist(); // the tracker already dropped it from the hidden set
        RaiseChanged();
    });

    private void OnFocusChanged(IntPtr hwnd) => Guarded("focus changed", () =>
    {
        if (hwnd == IntPtr.Zero || !_assign.TryGetValue(hwnd, out var ws)) return;
        _lastFocus[ws] = hwnd;
        if (ws != _active && !RecentlyOwn(hwnd)) SwitchForExternalActivation(hwnd, ws, "became foreground");
    });

    private void OnShownExternally(IntPtr hwnd) => Guarded("window shown itself", () =>
    {
        if (!_assign.TryGetValue(hwnd, out var ws)) return; // not assigned yet: WindowAdded will handle it
        if (RecentlyOwn(hwnd)) { Log.Debug(Area, $"Ignoring show event within {OwnActionWindowMs} ms of our own action: 0x{hwnd.ToInt64():X}"); return; }
        _tracker.SetHiddenByUs(hwnd, false); // it is visible now, whoever did it
        if (ws == _active) { Persist(); return; }
        SwitchForExternalActivation(hwnd, ws, "showed itself");
    });

    private void SwitchForExternalActivation(IntPtr hwnd, int ws, string what)
    {
        var now = Environment.TickCount64;
        if (_externalSwitchTick.TryGetValue(hwnd, out var t) && now - t < 1000)
        {
            Log.Warn(Area, $"Loop guard: suppressing repeated switch for {Native.Describe(hwnd)}");
            return;
        }
        _externalSwitchTick[hwnd] = now;
        _tracker.SetHiddenByUs(hwnd, false);
        Log.Info(Area, $"Window on workspace {ws + 1} {what} while workspace {_active + 1} is active: {Native.Describe(hwnd)}");
        SwitchInternal(ws, hwnd, $"window {what}");
    }

    private void OnConfigChanged(ShellConfig _) =>
        UiThread.Post(() => Guarded("apply config", () =>
        {
            var max = Count - 1;
            foreach (var k in _assign.Where(kv => kv.Value > max).Select(kv => kv.Key).ToList())
            {
                Log.Info(Area, $"Config shrank workspaces to {Count}: moving {Native.Describe(k)} to {Count}");
                _assign[k] = max;
            }
            if (_active > max) SwitchInternal(max, IntPtr.Zero, "workspace count reduced");
            else RaiseChanged(); // names / count may have changed
            Log.Info(Area, $"Config applied: {Count} workspaces");
        }));

    // ------------------------------------------------------------------ restore / persistence

    public void RestoreAllWindows()
    {
        try
        {
            var hidden = _tracker.HiddenSnapshot();
            Log.Info(Area, $"RestoreAllWindows: showing {hidden.Count} hidden window(s)");
            foreach (var h in hidden)
            {
                try { ShowWindowNow(h, "restore all"); }
                catch (Exception ex) { Log.Error(Area, $"Restore of 0x{h.ToInt64():X} failed", ex); }
            }
            // Everything is visible now, so make the bookkeeping match: all windows live on the active workspace.
            foreach (var k in _assign.Keys.ToList()) _assign[k] = _active;
            Persist();
            RaiseChanged();
        }
        catch (Exception ex) { Log.Error(Area, "RestoreAllWindows failed", ex); }
    }

    /// <summary>Writes the hidden set to disk (or deletes the file when empty), only when it changed.</summary>
    private void Persist()
    {
        try
        {
            var entries = new List<HiddenEntry>();
            foreach (var h in _tracker.HiddenSnapshot())
            {
                if (!Native.IsWindow(h)) continue;
                Native.GetWindowThreadProcessId(h, out var pid);
                entries.Add(new HiddenEntry(h.ToInt64(), pid, Native.GetWindowTitle(h), Native.GetWindowClass(h)));
            }
            var json = entries.Count == 0 ? "" : JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true });
            if (json == _lastPersisted) return;
            _lastPersisted = json;

            if (entries.Count == 0)
            {
                if (File.Exists(HiddenFilePath)) File.Delete(HiddenFilePath);
                Log.Debug(Area, "Hidden-windows file cleared");
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(HiddenFilePath)!);
            var tmp = HiddenFilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, HiddenFilePath, true);
            Log.Debug(Area, $"Hidden-windows file updated: {entries.Count} window(s)");
        }
        catch (Exception ex) { Log.Error(Area, "Persisting hidden windows failed", ex); }
    }

    private void RaiseChanged() => Guarded("Changed handlers", () =>
    {
        if (!UiThread.CheckAccess()) { UiThread.Post(() => Guarded("Changed handlers", () => Changed?.Invoke())); return; }
        Changed?.Invoke();
    });

    private static void Guarded(string what, Action a) => Log.Guard(Area, what, a);
}
