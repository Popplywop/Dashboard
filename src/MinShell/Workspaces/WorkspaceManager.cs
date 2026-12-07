using System.Diagnostics;
using System.IO;
using System.Text.Json;
using MinShell.Core;
using MinShell.Interop;
using MinShell.Rules;
using MinShell.Shell;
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
    private const long ReshowWindowMs = 2000;
    private const int MaxReshows = 3;

    private static readonly string HiddenFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinShell", "hidden-windows.json");

    private sealed record HiddenEntry(long Hwnd, uint Pid, string Title, string Class);

    private readonly WindowTracker _tracker;
    private readonly ConfigService _config;
    private readonly RulesStore? _rules;
    private readonly HashSet<IntPtr> _sticky = new();                      // shown on every workspace; _assign keeps the home
    private readonly Dictionary<IntPtr, long> _pending = new();            // hwnd -> tick; no rule matched yet, title may still change
    private readonly Dictionary<IntPtr, int> _assign = new();
    private readonly Dictionary<int, IntPtr> _lastFocus = new();
    private readonly Dictionary<IntPtr, long> _ownActionTick = new();      // hwnd -> tick of our last hide/show
    private readonly AttentionState _attention = new();
    private readonly Dictionary<IntPtr, Queue<long>> _reshowTicks = new(); // loop guard for windows that keep showing themselves
    private ShellHookWindow? _shellHook;
    private int _active;
    private bool _started;
    private string _lastPersisted = "";

    public WorkspaceManager(IWindowTracker tracker, ConfigService config, RulesStore? rules = null)
    {
        _tracker = tracker as WindowTracker
                   ?? throw new ArgumentException("WorkspaceManager requires the MinShell WindowTracker", nameof(tracker));
        _config = config;
        _rules = rules;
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
        _tracker.TitleChanged += OnTitleChanged;
        _config.Changed += OnConfigChanged;

        Guarded("start shell hook", () =>
        {
            _shellHook = new ShellHookWindow();
            _shellHook.Flash += HandleFlash;
            _shellHook.Redraw += HandleRedraw;
            _shellHook.Start();
        });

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
        _tracker.TitleChanged -= OnTitleChanged;
        _config.Changed -= OnConfigChanged;
        Guarded("stop shell hook", () => _shellHook?.Stop());
        _shellHook = null;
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
            list.Add(new WorkspaceInfo(i, name, i == _active, _assign.Count(kv => kv.Value == i), _attention.IsFlagged(i)));
        }
        return list;
    }

    public int? WorkspaceOf(IntPtr hwnd) => _assign.TryGetValue(hwnd, out var ws) ? ws : null;

    public bool IsOnWorkspace(IntPtr hwnd, int index) =>
        _sticky.Contains(hwnd) || (_assign.TryGetValue(hwnd, out var ws) && ws == index);

    public bool IsSticky(IntPtr hwnd) => _sticky.Contains(hwnd);

    /// <summary>Sticky windows stay visible on every workspace (and so appear in native alt+tab everywhere).</summary>
    public void SetSticky(IntPtr hwnd, bool sticky, string why)
    {
        if (!_assign.TryGetValue(hwnd, out var home)) { Log.Warn(Area, $"SetSticky: window not managed: 0x{hwnd.ToInt64():X}"); return; }
        if (sticky == _sticky.Contains(hwnd)) return;
        if (sticky)
        {
            _sticky.Add(hwnd);
            _attention.OnMadeSticky(hwnd); // visible everywhere now, nothing left to call attention to
            if (_tracker.IsHiddenByUs(hwnd)) ShowWindowNow(hwnd, "became sticky");
        }
        else
        {
            _sticky.Remove(hwnd);
            if (home != _active && !_tracker.IsHiddenByUs(hwnd) && Native.IsWindowVisible(hwnd)) HideWindowNow(hwnd, $"no longer sticky, home is workspace {home + 1}");
        }
        Log.Info(Area, $"Sticky {(sticky ? "on" : "off")} ({why}): {Native.Describe(hwnd)}");
        Persist();
        RaiseChanged();
    }

    // ------------------------------------------------------------------ switching / moving

    public void SwitchTo(int index) => SwitchInternal(index, IntPtr.Zero, "command");

    private void SwitchInternal(int index, IntPtr focusHwnd, string why)
    {
        if (index < 0 || index >= Count) { Log.Warn(Area, $"SwitchTo({index}) ignored: out of range (0..{Count - 1})"); return; }
        var sw = Stopwatch.StartNew();
        var prev = _active;
        _active = index;
        _attention.OnVisited(index);

        var windows = _tracker.ManagedWindows;
        var toShow = new List<IntPtr>();
        var toHide = new List<IntPtr>();
        foreach (var w in windows)
        {
            if (!_assign.TryGetValue(w, out var ws)) { _assign[w] = ws = index; } // raced with WindowAdded
            if (ws == index || _sticky.Contains(w)) { if (_tracker.IsHiddenByUs(w)) toShow.Add(w); }
            else if (!_tracker.IsHiddenByUs(w) && Native.IsWindowVisible(w)) toHide.Add(w);
        }

        // Shows before hides so the screen is never empty in between (less flicker).
        foreach (var w in toShow) ShowWindowNow(w, $"switching to workspace {index + 1}");
        var showMs = sw.ElapsedMilliseconds;
        var hidden = 0;
        foreach (var w in toHide) if (HideWindowNow(w, $"switching away to workspace {index + 1}")) hidden++;
        Persist();

        if (focusHwnd != IntPtr.Zero)
        {
            Log.Debug(Area, $"Focusing {Native.Describe(focusHwnd)}");
            Native.ForceForeground(focusHwnd);
        }
        else FocusActiveOrDesktop();

        Log.Info(Area, $"Workspace {prev + 1} -> {index + 1} ({why}): showed {toShow.Count}, hid {hidden}/{toHide.Count}, " +
                       $"show phase {showMs} ms, total {sw.ElapsedMilliseconds} ms");
        RaiseChanged();
    }

    public void MoveWindowTo(IntPtr hwnd, int index, bool follow = false)
    {
        if (_sticky.Contains(hwnd) && index >= 0 && index < Count)
        {
            // An explicit move means "put it on that workspace", which only makes sense for a non-sticky window.
            _sticky.Remove(hwnd);
            Log.Info(Area, $"Move clears sticky: {Native.Describe(hwnd)}");
        }
        MoveCore(hwnd, index, follow);
    }

    private void MoveCore(IntPtr hwnd, int index, bool follow)
    {
        if (index < 0 || index >= Count) { Log.Warn(Area, $"MoveWindowTo({index}) ignored: out of range"); return; }
        if (!_assign.TryGetValue(hwnd, out var from)) { Log.Warn(Area, $"MoveWindowTo: window not managed: 0x{hwnd.ToInt64():X}"); return; }
        _assign[hwnd] = index;
        _attention.OnMoved(hwnd);
        Log.Info(Area, $"Move {Native.Describe(hwnd)} workspace {from + 1} -> {index + 1}{(follow ? " (following)" : "")}");

        if (follow) { SwitchInternal(index, hwnd, "move-to-workspace follow"); return; }

        var sticky = _sticky.Contains(hwnd);
        if (index != _active && !sticky) HideWindowNow(hwnd, $"moved to workspace {index + 1}");
        else if (_tracker.IsHiddenByUs(hwnd)) ShowWindowNow(hwnd, "moved to active workspace");
        Persist();

        // The moved window may have been focused: hand focus to something still visible here.
        if (_lastFocus.TryGetValue(from, out var lf) && lf == hwnd) _lastFocus.Remove(from);
        if (index != _active && !sticky && Native.GetForegroundWindow() is var fg && (fg == hwnd || fg == IntPtr.Zero || !Native.IsWindowVisible(fg)))
            FocusActiveOrDesktop();
        RaiseChanged();
    }

    /// <summary>
    /// Focuses the active workspace's best window, or the desktop when it has none. Doing nothing instead would leave
    /// focus on the window we just hid, and keystrokes would go to a window the user cannot see.
    /// </summary>
    private void FocusActiveOrDesktop()
    {
        var target = PickFocus(_active);
        if (target == IntPtr.Zero)
        {
            target = ShellEnvironment.DesktopFocusTarget();
            Log.Debug(Area, $"No window to focus on workspace {_active + 1}; focusing the desktop");
        }
        if (target == IntPtr.Zero) return;
        Log.Debug(Area, $"Focusing {Native.Describe(target)}");
        Native.ForceForeground(target);
    }

    /// <summary>Remembered last-focused window of the workspace, else the top-most visible one in z-order.</summary>
    private IntPtr PickFocus(int index)
    {
        bool Usable(IntPtr w) => IsOnWorkspace(w, index)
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

    private WindowFacts FactsOf(IntPtr hwnd) =>
        new(_tracker.GetProcessName(hwnd), Native.GetWindowClass(hwnd), Native.GetWindowTitle(hwnd));

    private RuleOutcome Resolve(IntPtr hwnd) =>
        RuleResolver.Resolve(_rules?.Current ?? RuleSet.Empty, FactsOf(hwnd), _config.Current.Workspaces.AssignRules, Count);

    private void Assign(IntPtr hwnd, string reason)
    {
        var outcome = Resolve(hwnd);
        if (outcome.Ignore)
        {
            Log.Info(Area, $"Ignoring ({reason}) {Native.Describe(hwnd)} via {outcome.Source}");
            _tracker.Unmanage(hwnd, $"ignored by {outcome.Source}");
            return;
        }
        var target = outcome.Workspace ?? _active;
        var proc = _tracker.GetProcessName(hwnd);
        _assign[hwnd] = target;
        if (outcome.Sticky) _sticky.Add(hwnd);
        Log.Info(Area, $"Assigned ({reason}) {Native.Describe(hwnd)} proc={proc} to workspace {target + 1} via {(outcome.Workspace == null ? "active workspace" : outcome.Source)}" +
                       (outcome.Sticky ? " (sticky)" : ""));

        // Only for genuinely new windows: restarting the shell must not rearrange an existing desktop.
        // Placement comes before the hide below, because moving a hidden window would show it.
        if (reason == "new window")
        {
            if (outcome.Rule != null) { Log.Info(Area, $"Applying {outcome.Source} to {Native.Describe(hwnd)}"); RulePlacement.Apply(hwnd, outcome, _config); }
            else _pending[hwnd] = Environment.TickCount64;
        }
        if (target != _active && !outcome.Sticky && !_tracker.IsHiddenByUs(hwnd)) HideWindowNow(hwnd, $"assigned to workspace {target + 1} by {outcome.Source}");
    }

    /// <summary>Applies a resolved outcome to an already managed window (apply-rules, title change).</summary>
    private void ApplyOutcome(IntPtr hwnd, RuleOutcome o)
    {
        if (!_assign.TryGetValue(hwnd, out var current)) return;
        if (o.Ignore)
        {
            if (_tracker.IsHiddenByUs(hwnd)) ShowWindowNow(hwnd, $"ignored by {o.Source}");
            _sticky.Remove(hwnd);
            Log.Info(Area, $"Ignoring {Native.Describe(hwnd)} via {o.Source}");
            _tracker.Unmanage(hwnd, $"ignored by {o.Source}");
            return;
        }
        if (o.Rule != null) RulePlacement.Apply(hwnd, o, _config);
        // Sticky first when turning it on (no hide/show flicker), last when turning it off.
        if (o.Rule != null && o.Sticky) SetSticky(hwnd, true, o.Source);
        if (o.Workspace is { } ws && ws != current) MoveCore(hwnd, ws, follow: false);
        if (o.Rule != null && !o.Sticky) SetSticky(hwnd, false, o.Source);
    }

    /// <summary>The apply-rules command: re-evaluates every managed window. Windows no rule or assignRules entry touches stay as they are.</summary>
    public void ApplyRules()
    {
        var touched = 0;
        foreach (var w in _tracker.ManagedWindows)
        {
            Guarded("apply rules", () =>
            {
                var o = Resolve(w);
                if (o.Rule == null && o.Workspace == null) return;
                ApplyOutcome(w, o);
                touched++;
            });
        }
        Persist();
        RaiseChanged();
        Log.Info(Area, $"apply-rules: applied to {touched} of {_tracker.ManagedWindows.Count} window(s)");
    }

    private void OnTitleChanged(IntPtr hwnd) => Guarded("title changed", () =>
    {
        _attention.OnTitleChanged(hwnd); // keeps the badge; the policy lives in AttentionState
        if (!_pending.TryGetValue(hwnd, out var added)) return;
        if (!TitleGrace.ShouldReevaluate(added, Environment.TickCount64)) { _pending.Remove(hwnd); return; }
        var o = Resolve(hwnd);
        if (o.Rule == null) return;
        _pending.Remove(hwnd);
        Log.Info(Area, $"Title of {Native.Describe(hwnd)} now matches {o.Source}");
        ApplyOutcome(hwnd, o);
        Persist();
        RaiseChanged();
    });

    private void OnWindowRemoved(IntPtr hwnd) => Guarded("window removed", () =>
    {
        _assign.Remove(hwnd);
        _sticky.Remove(hwnd);
        _pending.Remove(hwnd);
        _attention.OnRemoved(hwnd);
        _ownActionTick.Remove(hwnd);
        _reshowTicks.Remove(hwnd);
        foreach (var k in _lastFocus.Where(kv => kv.Value == hwnd).Select(kv => kv.Key).ToList()) _lastFocus.Remove(k);
        Persist(); // the tracker already dropped it from the hidden set
        RaiseChanged();
    });

    private void OnFocusChanged(IntPtr hwnd) => Guarded("focus changed", () =>
    {
        if (hwnd == IntPtr.Zero || !_assign.TryGetValue(hwnd, out var ws)) return;
        if (_sticky.Contains(hwnd)) return; // on every workspace: nothing to switch to, and it is no workspace's remembered focus
        if (ws != _active)
        {
            // A window of another workspace got the foreground by itself (e.g. one we could not hide). Do not pull
            // the user over there; badge the workspace instead.
            if (!RecentlyOwn(hwnd) && _attention.OnForegroundAttempt(hwnd, ws, _active, false)) AttentionChanged(hwnd, ws, "took the foreground");
            return;
        }
        _lastFocus[ws] = hwnd;
    });

    private void OnShownExternally(IntPtr hwnd) => Guarded("window shown itself", () =>
    {
        if (!_assign.TryGetValue(hwnd, out var ws)) return; // not assigned yet: WindowAdded will handle it
        var onActiveOrSticky = ws == _active || _sticky.Contains(hwnd);
        var recentlyOwn = RecentlyOwn(hwnd);
        // Only counted when it matters: it records a tick.
        var tooOften = !onActiveOrSticky && ReshowedTooOften(hwnd);
        var action = SelfShowPolicy.Decide(onActiveOrSticky, recentlyOwn, Native.IsWindowVisible(hwnd), tooOften);

        switch (action)
        {
            case SelfShowAction.Ignore:
                Log.Debug(Area, $"Ignoring show event (within {OwnActionWindowMs} ms of our own action, or already hidden again): 0x{hwnd.ToInt64():X}");
                return;
            case SelfShowAction.Track:
                _tracker.SetHiddenByUs(hwnd, false); // it is visible now, whoever did it
                Persist();
                return;
            case SelfShowAction.LeaveVisible:
            case SelfShowAction.LeaveVisibleWithAttention:
                _tracker.SetHiddenByUs(hwnd, false);
                if (action == SelfShowAction.LeaveVisibleWithAttention && _attention.OnShownItself(hwnd, ws, _active, false))
                    AttentionChanged(hwnd, ws, "showed itself");
                Log.Warn(Area, $"Window keeps showing itself, leaving it visible: {Native.Describe(hwnd)}");
                Persist();
                return;
            case SelfShowAction.HideWithAttention:
                _tracker.SetHiddenByUs(hwnd, false);
                if (_attention.OnShownItself(hwnd, ws, _active, false)) AttentionChanged(hwnd, ws, "showed itself");
                HideWindowNow(hwnd, $"showed itself while workspace {ws + 1} is not active");
                break;
            case SelfShowAction.HideQuietly:
                Log.Debug(Area, $"Re-hid window that showed itself within {OwnActionWindowMs} ms of our own action: {Native.Describe(hwnd)}");
                HideWindowNow(hwnd, $"showed itself right after our own action while workspace {ws + 1} is not active");
                break;
        }
        Persist();
        // An app that shows itself usually activates itself too: do not leave focus on a window that is gone again.
        if (Native.GetForegroundWindow() is var fg && (fg == hwnd || fg == IntPtr.Zero || !Native.IsWindowVisible(fg)))
            FocusActiveOrDesktop();
    });

    private bool ReshowedTooOften(IntPtr hwnd)
    {
        var now = Environment.TickCount64;
        if (!_reshowTicks.TryGetValue(hwnd, out var q)) _reshowTicks[hwnd] = q = new Queue<long>();
        while (q.Count > 0 && now - q.Peek() > ReshowWindowMs) q.Dequeue();
        q.Enqueue(now);
        return q.Count > MaxReshows;
    }

    private void AttentionChanged(IntPtr hwnd, int ws, string what)
    {
        Log.Info(Area, $"Attention on workspace {ws + 1}: {Native.Describe(hwnd)} {what} while workspace {_active + 1} is active");
        RaiseChanged();
    }

    private void HandleFlash(IntPtr hwnd) => Guarded("window flash", () =>
    {
        if (!_assign.TryGetValue(hwnd, out var ws)) return;
        if (_attention.OnFlash(hwnd, ws, _active, _sticky.Contains(hwnd))) AttentionChanged(hwnd, ws, "is flashing");
    });

    /// <summary>Routed through the policy on purpose: it decides that a redraw (also sent for title changes) never clears a badge.</summary>
    private void HandleRedraw(IntPtr hwnd) => Guarded("window redraw", () =>
    {
        if (_attention.OnRedraw(hwnd)) RaiseChanged();
    });

    private void OnConfigChanged(ShellConfig _) =>
        UiThread.Post(() => Guarded("apply config", () =>
        {
            var max = Count - 1;
            foreach (var k in _assign.Where(kv => kv.Value > max).Select(kv => kv.Key).ToList())
            {
                Log.Info(Area, $"Config shrank workspaces to {Count}: moving {Native.Describe(k)} to {Count}");
                _assign[k] = max;
            }
            _attention.OnWorkspaceCountChanged(Count);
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
            _sticky.Clear();
            _attention.OnRestoreAll();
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
