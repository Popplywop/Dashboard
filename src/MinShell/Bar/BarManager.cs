using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using MinShell.Core;
using MinShell.Interop;
using MinShell.Shell;

namespace MinShell.Bar;

/// <summary>A physical monitor as seen by the bar. Rects are physical pixels in virtual-screen coordinates.</summary>
public sealed record BarMonitor(IntPtr Handle, string Device, RECT Rect, RECT Work, bool Primary, uint Dpi);

/// <summary>
/// Owns one <see cref="BarWindow"/> per monitor and reserves screen space for them:
///  * explorer running  -> each bar is an AppBar (SHAppBarMessage), the OS shrinks maximized windows for us;
///  * MinShell is shell  -> we set the monitor work area ourselves (SPI_SETWORKAREA) and restore it on Stop.
/// Fullscreen apps hide the bar on their monitor. What the bar shows is an HTML page; see Dashboard.App.
/// </summary>
public sealed class BarManager : IBarManager
{
    private readonly ConfigService _config;
    private readonly IWindowTracker _tracker;
    private readonly Func<BarMonitor, BarConfig, BarWindow> _createWindow;

    private readonly List<BarWindow> _bars = new();
    /// <summary>device -> (work area before we touched it, work area we applied). Shell (non-appbar) mode only.</summary>
    private readonly Dictionary<string, (RECT Original, RECT Applied)> _workAreas = new();

    private ShellConfig _cfg;
    private System.Windows.Forms.Timer? _timer;
    private System.Windows.Forms.Timer? _displayDebounce;
    private long _tick;
    private bool _started, _stopped, _appBarMode, _rebuilding;
    private uint _appBarMessage;
    private string _barConfigJson = "";
    private bool _explorerRestartPending;

    private static string WorkAreaStateFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinShell", "workarea-state.json");
    private sealed record WorkAreaEntry(string Device, int[] Original, int[] Applied);

    /// <param name="createWindow">Creates the (not yet shown) window for one monitor.</param>
    public BarManager(ConfigService config, IWindowTracker tracker, Func<BarMonitor, BarConfig, BarWindow> createWindow)
    {
        _config = config; _tracker = tracker; _createWindow = createWindow;
        _cfg = config.Current;
    }

    /// <summary>Bars currently shown (UI thread).</summary>
    public IReadOnlyList<BarWindow> Bars => _bars;

    // ---------------------------------------------------------------- lifecycle

    public void Start()
    {
        if (_started) return;
        _started = true;
        _cfg = _config.Current;
        _barConfigJson = SerializeBar(_cfg);
        Log.Info("Bar", $"BarManager starting (enabled={_cfg.Bar.Enabled}, position={_cfg.Bar.Position}, monitors={_cfg.Bar.Monitors})");

        _appBarMessage = Native.RegisterWindowMessage("MinShell.AppBar");
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _tracker.FocusChanged += OnFocusChanged;

        _timer = UiThread.CreateTimer(1000, OnTimerTick, "Bar", "timer tick");
        _timer.Start();

        Rebuild("start");
    }

    public void ApplyConfig(ShellConfig config)
    {
        if (!_started || _stopped) return;
        var json = SerializeBar(config);
        _cfg = config;
        if (json == _barConfigJson)
        {
            // Keybind/workspace/launcher edits must not tear down and recreate every bar (flicker, lost hover state).
            Log.Info("Bar", "Config reloaded; bar settings unchanged, bars kept");
            return;
        }
        _barConfigJson = json;
        Log.Info("Bar", "Bar settings changed; applying new config to bars");
        Rebuild("config change");
    }

    private static string SerializeBar(ShellConfig c) => JsonSerializer.Serialize(c.Bar, ConfigService.JsonOptions);

    /// <summary>Crash/exit-path helper: puts every work area we changed back. Safe from any thread; never throws.</summary>
    public void EmergencyRestoreWorkAreas()
    {
        try { RestoreAllWorkAreas(); }
        catch (Exception ex) { Log.Error("Bar", "EmergencyRestoreWorkAreas failed", ex); }
    }

    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        Log.Info("Bar", "BarManager stopping");
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        Log.Guard("Bar", "unhook focus", () => _tracker.FocusChanged -= OnFocusChanged);
        _timer?.Stop();
        _displayDebounce?.Stop();
        TearDownBars();
        RestoreAllWorkAreas();
        Log.Info("Bar", "BarManager stopped");
    }

    // ---------------------------------------------------------------- build / teardown

    private void Rebuild(string reason)
    {
        if (_rebuilding) return;
        _rebuilding = true;
        try
        {
            using var _ = new LogTimer("Bar", $"rebuild bars ({reason})");
            TearDownBars();

            if (!_cfg.Bar.Enabled)
            {
                Log.Info("Bar", "Bar disabled in config; no bars created");
                RestoreAllWorkAreas();
                return;
            }

            _appBarMode = ShellEnvironment.IsExplorerShellRunning();
            Log.Info("Bar", $"Space reservation mode: {(_appBarMode ? "AppBar (explorer running)" : "work area (MinShell is the shell)")}");

            var all = EnumerateMonitors();
            foreach (var m in all)
                Log.Info("Bar", $"Monitor {m.Device}: rect={m.Rect} work={m.Work} dpi={m.Dpi} primary={m.Primary}");

            var targets = _cfg.Bar.Monitors.Equals("primary", StringComparison.OrdinalIgnoreCase)
                ? all.Where(m => m.Primary).ToList()
                : all;
            if (targets.Count == 0 && all.Count > 0) targets = new List<BarMonitor> { all[0] };

            var reserved = new HashSet<string>();

            foreach (var mon in targets)
            {
                try { CreateBar(mon, reserved); }
                catch (Exception ex) { Log.Error("Bar", $"Creating bar on {mon.Device} failed", ex); }
            }

            // Work areas we changed earlier for monitors that no longer get a bar go back to normal.
            foreach (var dev in _workAreas.Keys.Where(d => !reserved.Contains(d)).ToList())
                RestoreWorkArea(dev);

            UpdateFullscreen(null);
            Log.Info("Bar", $"{_bars.Count} bar(s) active");
        }
        catch (Exception ex)
        {
            Log.Error("Bar", "Rebuild failed", ex);
        }
        finally { _rebuilding = false; }
    }

    private void CreateBar(BarMonitor mon, HashSet<string> reserved)
    {
        var bar = _createWindow(mon, _cfg.Bar);
        bar.AppBarMessage = _appBarMessage;
        bar.AppBarNotification += OnAppBarNotification;
        bar.BarDpiChanged += OnBarDpiChanged;
        bar.TaskbarCreated += OnTaskbarCreated;
        bar.Initialize();
        _bars.Add(bar);

        var outer = ComputeStrip(bar, mon);
        if (_appBarMode)
        {
            outer = RegisterAppBar(bar, outer);
        }
        else
        {
            ApplyWorkArea(bar, mon);
            reserved.Add(mon.Device);
        }
        bar.Place(outer);
        bar.ShowBar();
        Log.Info("Bar", $"Bar created on {mon.Device}: physical rect {bar.BarPhysicalRect}, dpi {mon.Dpi}, reserved={(_appBarMode ? bar.AppBarRegistered : true)}");
    }

    private void TearDownBars()
    {
        foreach (var bar in _bars.ToList())
        {
            Log.Guard("Bar", "unregister appbar", () => UnregisterAppBar(bar));
            bar.AppBarNotification -= OnAppBarNotification;
            bar.BarDpiChanged -= OnBarDpiChanged;
            bar.TaskbarCreated -= OnTaskbarCreated;
            Log.Guard("Bar", "teardown bar", bar.Teardown);
        }
        _bars.Clear();
    }

    // ---------------------------------------------------------------- geometry

    private static uint EdgeFor(BarConfig cfg) =>
        cfg.Position.Equals("bottom", StringComparison.OrdinalIgnoreCase) ? Native.BarApi.ABE_BOTTOM : Native.BarApi.ABE_TOP;

    /// <summary>The strip at the configured edge of the monitor, thickness = bar height + margins.</summary>
    private RECT ComputeStrip(BarWindow bar, BarMonitor mon)
    {
        var t = bar.ThicknessPx;
        return EdgeFor(_cfg.Bar) == Native.BarApi.ABE_BOTTOM
            ? new RECT(mon.Rect.Left, mon.Rect.Bottom - t, mon.Rect.Right, mon.Rect.Bottom)
            : new RECT(mon.Rect.Left, mon.Rect.Top, mon.Rect.Right, mon.Rect.Top + t);
    }

    private static List<BarMonitor> EnumerateMonitors()
    {
        var list = new List<BarMonitor>();
        Native.MonitorEnumProc cb = (IntPtr h, IntPtr hdc, ref RECT r, IntPtr data) =>
        {
            var info = MONITORINFOEX.Create();
            if (!Native.GetMonitorInfo(h, ref info))
            {
                Log.Warn("Bar", $"GetMonitorInfo failed for 0x{h.ToInt64():X}, win32 {Marshal.GetLastWin32Error()}");
                return true;
            }
            uint dpi = 96;
            if (Native.GetDpiForMonitor(h, 0, out var dx, out _) == 0 && dx > 0) dpi = dx;
            else Log.Warn("Bar", $"GetDpiForMonitor failed for {info.szDevice}, assuming 96");
            list.Add(new BarMonitor(h, info.szDevice, info.rcMonitor, info.rcWork, (info.dwFlags & Native.MONITORINFOF_PRIMARY) != 0, dpi));
            return true;
        };
        if (!Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero))
            Log.Warn("Bar", $"EnumDisplayMonitors failed, win32 {Marshal.GetLastWin32Error()}");
        GC.KeepAlive(cb);
        return list.OrderByDescending(m => m.Primary).ThenBy(m => m.Rect.Left).ToList();
    }

    private BarMonitor? RefreshMonitor(BarMonitor old)
    {
        var info = MONITORINFOEX.Create();
        if (!Native.GetMonitorInfo(old.Handle, ref info)) return null;
        uint dpi = old.Dpi;
        if (Native.GetDpiForMonitor(old.Handle, 0, out var dx, out _) == 0 && dx > 0) dpi = dx;
        return old with { Rect = info.rcMonitor, Work = info.rcWork, Dpi = dpi };
    }

    // ---------------------------------------------------------------- AppBar mode

    /// <summary>ABM_NEW + QUERYPOS + SETPOS. Returns the (possibly adjusted) outer strip.</summary>
    private RECT RegisterAppBar(BarWindow bar, RECT desired)
    {
        var data = BarAppBarData.Create(bar.Hwnd);
        data.uCallbackMessage = bar.AppBarMessage;
        if (Native.BarApi.SHAppBarMessage(Native.BarApi.ABM_NEW, ref data) == UIntPtr.Zero)
        {
            Log.Warn("Bar", $"[{bar.Monitor.Device}] ABM_NEW failed; bar will be topmost but will not reserve space");
            return desired;
        }
        bar.AppBarRegistered = true;
        Log.Info("Bar", $"[{bar.Monitor.Device}] ABM_NEW ok (callback msg 0x{bar.AppBarMessage:X})");
        return SetAppBarPos(bar, desired);
    }

    private RECT SetAppBarPos(BarWindow bar, RECT desired, bool force = false)
    {
        var edge = EdgeFor(_cfg.Bar);
        var t = bar.ThicknessPx;
        var data = BarAppBarData.Create(bar.Hwnd);
        data.uEdge = edge;
        data.rc = desired;
        Native.BarApi.SHAppBarMessage(Native.BarApi.ABM_QUERYPOS, ref data);
        // QUERYPOS may shift the rect away from other appbars; restore our thickness on the proper edge.
        if (edge == Native.BarApi.ABE_BOTTOM) data.rc.Top = data.rc.Bottom - t;
        else data.rc.Bottom = data.rc.Top + t;
        // Our own SETPOS triggers ABN_POSCHANGED; skip the call when nothing changed to avoid a notification storm.
        if (!force && RectEq(data.rc, bar.LastOuter))
        {
            Log.Debug("Bar", $"[{bar.Monitor.Device}] ABM_SETPOS skipped, rect unchanged {data.rc}");
            return data.rc;
        }
        Native.BarApi.SHAppBarMessage(Native.BarApi.ABM_SETPOS, ref data);
        Log.Info("Bar", $"[{bar.Monitor.Device}] ABM_SETPOS edge={(edge == Native.BarApi.ABE_BOTTOM ? "bottom" : "top")} rc={data.rc} (requested {desired})");
        return data.rc;
    }

    private void UnregisterAppBar(BarWindow bar)
    {
        if (!bar.AppBarRegistered) return;
        bar.AppBarRegistered = false;
        var data = BarAppBarData.Create(bar.Hwnd);
        Native.BarApi.SHAppBarMessage(Native.BarApi.ABM_REMOVE, ref data);
        Log.Info("Bar", $"[{bar.Monitor.Device}] ABM_REMOVE sent");
    }

    private void OnAppBarNotification(BarWindow bar, int code, IntPtr lParam) => Log.Guard("Bar", "appbar notification", () =>
    {
        switch (code)
        {
            case Native.BarApi.ABN_POSCHANGED:
                Log.Debug("Bar", $"[{bar.Monitor.Device}] ABN_POSCHANGED");
                Reposition(bar, "ABN_POSCHANGED");
                break;
            case Native.BarApi.ABN_FULLSCREENAPP:
                Log.Info("Bar", $"[{bar.Monitor.Device}] ABN_FULLSCREENAPP active={(lParam != IntPtr.Zero)}");
                UpdateFullscreen(lParam != IntPtr.Zero);
                break;
        }
    });

    /// <summary>
    /// explorer.exe restarted: its appbar list is gone, so our ABM_NEW registrations (and the reserved space) are lost.
    /// Rebuild from scratch shortly afterwards (never inside the window's own message handler).
    /// </summary>
    private void OnTaskbarCreated(BarWindow bar)
    {
        if (_explorerRestartPending || _stopped) return;
        _explorerRestartPending = true;
        Task.Delay(800).ContinueWith(_ => UiThread.Post(() => Log.Guard("Bar", "rebuild after explorer restart", () =>
        {
            _explorerRestartPending = false;
            if (!_stopped) Rebuild("explorer restarted (TaskbarCreated)");
        })));
    }

    private void OnBarDpiChanged(BarWindow bar) => Log.Guard("Bar", "dpi changed", () => Reposition(bar, "DPI change", force: true));

    /// <summary>Recomputes the strip for one bar (monitor info refreshed) and moves it there.</summary>
    private void Reposition(BarWindow bar, string reason, bool force = false)
    {
        if (_rebuilding || _stopped || !_bars.Contains(bar)) return;
        var mon = RefreshMonitor(bar.Monitor);
        if (mon == null)
        {
            Log.Warn("Bar", $"[{bar.Monitor.Device}] monitor vanished during reposition ({reason}); waiting for display change");
            return;
        }
        bar.UpdateMonitor(mon);
        var desired = ComputeStrip(bar, mon);
        RECT outer;
        if (_appBarMode && bar.AppBarRegistered)
        {
            outer = SetAppBarPos(bar, desired, force);
        }
        else
        {
            if (!_appBarMode) ApplyWorkArea(bar, mon);
            outer = desired;
        }
        if (force || !RectEq(outer, bar.LastOuter))
        {
            Log.Info("Bar", $"[{mon.Device}] reposition ({reason}) -> {outer}");
            bar.Place(outer);
        }
    }

    // ---------------------------------------------------------------- work-area mode

    /// <summary>Shrinks the monitor's work area by the bar strip; remembers the original for Stop().</summary>
    private void ApplyWorkArea(BarWindow bar, BarMonitor mon)
    {
        var current = mon.Work;
        // If the current work area is exactly what we applied before, the "original" is still the saved one.
        var original = _workAreas.TryGetValue(mon.Device, out var saved) && RectEq(saved.Applied, current)
            ? saved.Original
            : current;

        var t = bar.ThicknessPx;
        var target = original;
        if (EdgeFor(_cfg.Bar) == Native.BarApi.ABE_BOTTOM) target.Bottom = Math.Min(target.Bottom, mon.Rect.Bottom - t);
        else target.Top = Math.Max(target.Top, mon.Rect.Top + t);

        _workAreas[mon.Device] = (original, target);
        // Persist BEFORE changing: SPI_SETWORKAREA lasts for the whole session, so if we die the next start (or --restore) must know the original.
        SaveWorkAreaState();
        if (RectEq(target, current))
        {
            Log.Debug("Bar", $"[{mon.Device}] work area already {target}");
            return;
        }
        if (Native.BarApi.SystemParametersInfoRect(Native.BarApi.SPI_SETWORKAREA, 0, ref target, Native.BarApi.SPIF_SENDCHANGE))
            Log.Info("Bar", $"[{mon.Device}] work area {current} -> {target} (original {original})");
        else
            Log.Warn("Bar", $"[{mon.Device}] SPI_SETWORKAREA {target} failed, win32 error {Marshal.GetLastWin32Error()}");
    }

    private void RestoreWorkArea(string device)
    {
        if (!_workAreas.Remove(device, out var saved)) return;
        SaveWorkAreaState();
        var rect = saved.Original;
        if (Native.BarApi.SystemParametersInfoRect(Native.BarApi.SPI_SETWORKAREA, 0, ref rect, Native.BarApi.SPIF_SENDCHANGE))
            Log.Info("Bar", $"[{device}] work area restored to {rect}");
        else
            Log.Warn("Bar", $"[{device}] restoring work area {rect} failed, win32 error {Marshal.GetLastWin32Error()}");
    }

    private void RestoreAllWorkAreas()
    {
        foreach (var dev in _workAreas.Keys.ToList()) RestoreWorkArea(dev);
    }

    private void SaveWorkAreaState()
    {
        try
        {
            if (_workAreas.Count == 0) { if (File.Exists(WorkAreaStateFile)) File.Delete(WorkAreaStateFile); return; }
            var list = _workAreas.Select(kv => new WorkAreaEntry(kv.Key,
                new[] { kv.Value.Original.Left, kv.Value.Original.Top, kv.Value.Original.Right, kv.Value.Original.Bottom },
                new[] { kv.Value.Applied.Left, kv.Value.Applied.Top, kv.Value.Applied.Right, kv.Value.Applied.Bottom })).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(WorkAreaStateFile)!);
            File.WriteAllText(WorkAreaStateFile, JsonSerializer.Serialize(list));
            Log.Debug("Bar", $"Work-area state saved ({list.Count} monitor(s))");
        }
        catch (Exception ex) { Log.Warn("Bar", "Could not persist work-area state", ex); }
    }

    /// <summary>
    /// Shell mode only: a previous run that died (kill, crash) leaves the shrunken work area in place for the whole
    /// session. Called at startup and by --restore: puts the recorded original back when the monitor still has
    /// exactly the work area we applied. Never throws.
    /// </summary>
    public static void RecoverWorkAreas()
    {
        try
        {
            if (!File.Exists(WorkAreaStateFile)) { Log.Debug("Bar", "Work-area recovery: no state file"); return; }
            var list = JsonSerializer.Deserialize<List<WorkAreaEntry>>(File.ReadAllText(WorkAreaStateFile)) ?? new();
            var monitors = EnumerateMonitors();
            foreach (var e in list)
            {
                try
                {
                    if (e.Original is not { Length: 4 } o || e.Applied is not { Length: 4 } a) continue;
                    var mon = monitors.FirstOrDefault(m => m.Device == e.Device);
                    if (mon == null) { Log.Info("Bar", $"Work-area recovery: monitor {e.Device} is gone, skipping"); continue; }
                    var applied = new RECT(a[0], a[1], a[2], a[3]);
                    if (!RectEq(mon.Work, applied)) { Log.Info("Bar", $"Work-area recovery: {e.Device} work area {mon.Work} differs from the one we applied {applied}; leaving it alone"); continue; }
                    var rect = new RECT(o[0], o[1], o[2], o[3]);
                    if (Native.BarApi.SystemParametersInfoRect(Native.BarApi.SPI_SETWORKAREA, 0, ref rect, Native.BarApi.SPIF_SENDCHANGE))
                        Log.Info("Bar", $"Work-area recovery: {e.Device} restored to {rect}");
                    else
                        Log.Warn("Bar", $"Work-area recovery: SPI_SETWORKAREA {rect} failed, win32 error {Marshal.GetLastWin32Error()}");
                }
                catch (Exception ex) { Log.Error("Bar", $"Work-area recovery of {e.Device} failed", ex); }
            }
        }
        catch (Exception ex) { Log.Error("Bar", "Work-area recovery failed", ex); }
        finally
        {
            try { File.Delete(WorkAreaStateFile); } catch (Exception ex) { Log.Warn("Bar", "Could not delete work-area state file", ex); }
        }
    }

    private static bool RectEq(RECT a, RECT b) =>
        a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

    // ---------------------------------------------------------------- fullscreen detection

    private void OnFocusChanged(IntPtr hwnd) => Log.Guard("Bar", "focus changed", () => UpdateFullscreen(null));

    /// <summary>
    /// Hides each bar whose monitor is covered by the foreground window. <paramref name="hint"/> comes from
    /// ABN_FULLSCREENAPP (true = a fullscreen app opened, false = closed); null = just re-evaluate.
    /// </summary>
    private void UpdateFullscreen(bool? hint)
    {
        if (_bars.Count == 0) return;
        IntPtr coveredMonitor = IntPtr.Zero;
        string why = "";
        if (hint != false)
        {
            var fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && !IsOwnWindow(fg) && TryGetCoveredMonitor(fg, out var mon))
            {
                coveredMonitor = mon;
                why = $"fullscreen window {Native.Describe(fg)}";
            }
            else if (hint == true && fg != IntPtr.Zero && !IsOwnWindow(fg))
            {
                // The OS says a fullscreen app is active even though the rect check is inconclusive.
                coveredMonitor = Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST);
                why = $"ABN_FULLSCREENAPP for {Native.Describe(fg)}";
            }
        }
        foreach (var bar in _bars)
        {
            var hide = coveredMonitor != IntPtr.Zero && bar.Monitor.Handle == coveredMonitor;
            bar.SetFullscreenHidden(hide, hide ? why : "no fullscreen window on this monitor");
        }
    }

    private bool IsOwnWindow(IntPtr hwnd)
    {
        if (_bars.Any(b => b.Hwnd == hwnd)) return true;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == Environment.ProcessId;
    }

    private static bool TryGetCoveredMonitor(IntPtr hwnd, out IntPtr monitor)
    {
        monitor = IntPtr.Zero;
        if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return false;
        var cls = Native.GetWindowClass(hwnd);
        // The desktop itself (and the Windows taskbar) always "cover" the screen; they are not fullscreen apps.
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (!Native.GetWindowRect(hwnd, out var wr)) return false;
        var h = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var info = MONITORINFOEX.Create();
        if (!Native.GetMonitorInfo(h, ref info)) return false;
        var m = info.rcMonitor;
        if (wr.Left <= m.Left && wr.Top <= m.Top && wr.Right >= m.Right && wr.Bottom >= m.Bottom)
        {
            monitor = h;
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- timer / display changes

    private void OnTimerTick()
    {
        try
        {
            _tick++;
            // Notifications can miss borderless-fullscreen windows; a cheap poll covers them in both modes.
            UpdateFullscreen(null);
            if (_tick % 5 == 0)
                foreach (var bar in _bars) bar.ReassertTopmost();
        }
        catch (Exception ex)
        {
            Log.Error("Bar", "Timer tick failed", ex);
        }
    }

    /// <summary>SystemEvents fires on its own thread; debounce and marshal to the UI thread.</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Log.Info("Bar", "Display settings changed");
        try
        {
            UiThread.Post(() => Log.Guard("Bar", "display change", () =>
            {
                if (_stopped) return;
                _displayDebounce ??= UiThread.CreateTimer(600, OnDisplayDebounce, "Bar", "display debounce");
                _displayDebounce.Stop();
                _displayDebounce.Start();
            }));
        }
        catch (Exception ex) { Log.Warn("Bar", "Could not marshal display change", ex); }
    }

    private void OnDisplayDebounce()
    {
        _displayDebounce?.Stop();
        Log.Guard("Bar", "recreate bars after display change", () =>
        {
            if (!_stopped) Rebuild("display change");
        });
    }
}
