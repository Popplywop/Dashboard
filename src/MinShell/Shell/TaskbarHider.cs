using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using MinShell.Core;
using MinShell.Interop;

namespace MinShell.Shell;

/// <summary>
/// Explorer mode only: hides the Windows taskbar while MinShell runs.
/// The taskbar is first switched to auto-hide (so Windows releases its work-area reservation),
/// then hidden with SW_HIDE. The original auto-hide state is persisted to
/// %LOCALAPPDATA%\MinShell\taskbar-state.json so <see cref="ForceShow"/> can repair things after a crash.
/// </summary>
public sealed class TaskbarHider
{
    private sealed class SavedState { public int AppBarState { get; set; } }

    private static string StateFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MinShell", "taskbar-state.json");

    private System.Windows.Forms.Timer? _timer;
    private readonly HashSet<long> _knownTaskbars = new();
    private bool _hidden;
    private int _originalState;

    public void Hide()
    {
        try
        {
            if (_hidden) { Log.Debug("Taskbar", "Hide() called while already hidden"); return; }

            var windows = FindTaskbars();
            if (windows.Count == 0)
            {
                Log.Warn("Taskbar", "No Shell_TrayWnd found; nothing to hide");
                return;
            }

            // If a state file survives from a crashed run, the *current* state is the one we set;
            // keep the saved original instead of overwriting it.
            var saved = LoadState();
            if (saved != null)
            {
                _originalState = saved.AppBarState;
                Log.Info("Taskbar", $"Found leftover state file; keeping original appbar state {_originalState}");
            }
            else
            {
                _originalState = GetState(windows[0]);
                SaveState(_originalState);
                Log.Info("Taskbar", $"Saved original appbar state {_originalState} (autohide={(_originalState & Native.Sh.ABS_AUTOHIDE) != 0})");
            }

            ApplyHide(windows);
            _hidden = true;

            _knownTaskbars.Clear();
            foreach (var w in windows) _knownTaskbars.Add(w.ToInt64());

            _timer = UiThread.CreateTimer(1000, Tick, "Taskbar", "re-hide tick");
            _timer.Start();
            Log.Info("Taskbar", $"Hid {windows.Count} taskbar window(s); watchdog timer running");
        }
        catch (Exception ex)
        {
            Log.Error("Taskbar", "Hide failed", ex);
        }
    }

    public void Show()
    {
        try
        {
            if (!_hidden)
            {
                Log.Debug("Taskbar", "Show() called but taskbar was not hidden by this instance");
                return;
            }
            _hidden = false;
            RestoreAll(_originalState); // first: this is the part that matters
            DeleteState();
            Log.Info("Taskbar", "Taskbar restored");
            try { _timer?.Stop(); } catch (Exception ex) { Log.Debug("Taskbar", $"Stopping watchdog timer failed (wrong thread during crash exit?): {ex.Message}"); }
            _timer = null;
        }
        catch (Exception ex)
        {
            Log.Error("Taskbar", "Show failed", ex);
        }
    }

    /// <summary>Crash/--restore recovery: restores the saved auto-hide state and shows every taskbar window.</summary>
    public static void ForceShow()
    {
        try
        {
            var saved = LoadState();
            int? state = saved?.AppBarState; // unknown original state: leave the user's auto-hide setting alone
            Log.Info("Taskbar", $"ForceShow: state file {(saved != null ? "found" : "absent")}, restoring appbar state {(state?.ToString() ?? "unchanged")}");
            RestoreAll(state);
            DeleteState();
        }
        catch (Exception ex)
        {
            Log.Error("Taskbar", "ForceShow failed", ex);
        }
    }

    // ------------------------------------------------------------------ watchdog

    private void Tick()
    {
        var windows = FindTaskbars();
        var acted = false;

        // A taskbar we haven't seen means explorer restarted ("TaskbarCreated"): re-apply auto-hide.
        var fresh = windows.Where(w => !_knownTaskbars.Contains(w.ToInt64())).ToList();
        if (fresh.Count > 0)
        {
            Log.Info("Taskbar", $"New taskbar window(s) detected ({string.Join(", ", fresh.Select(w => "0x" + w.ToInt64().ToString("X")))}); re-applying hide");
            foreach (var w in fresh) _knownTaskbars.Add(w.ToInt64());
            SetState(windows[0], _originalState | Native.Sh.ABS_AUTOHIDE);
            acted = true;
        }

        foreach (var w in windows)
        {
            if (Native.IsWindowVisible(w))
            {
                Native.ShowWindow(w, Native.SW_HIDE);
                acted = true;
                Log.Debug("Taskbar", $"Re-hid taskbar 0x{w.ToInt64():X} (explorer had shown it)");
            }
        }
        _ = acted;
    }

    // ------------------------------------------------------------------ helpers

    private static void ApplyHide(List<IntPtr> windows)
    {
        // Auto-hide first so the work area is released, then hide the windows themselves.
        SetState(windows[0], GetState(windows[0]) | Native.Sh.ABS_AUTOHIDE);
        foreach (var w in windows)
        {
            Native.ShowWindow(w, Native.SW_HIDE);
            Log.Debug("Taskbar", $"SW_HIDE {Native.Describe(w)}");
        }
    }

    private static void RestoreAll(int? state)
    {
        var windows = FindTaskbars();
        if (windows.Count == 0)
        {
            Log.Warn("Taskbar", "RestoreAll: no taskbar windows found (explorer not running?)");
            return;
        }
        if (state.HasValue) SetState(windows[0], state.Value);
        foreach (var w in windows)
        {
            Native.ShowWindow(w, Native.SW_SHOW);
            Log.Debug("Taskbar", $"SW_SHOW {Native.Describe(w)}");
        }
    }

    /// <summary>Primary taskbar first, then secondaries; only windows owned by another process (explorer).</summary>
    private static List<IntPtr> FindTaskbars()
    {
        var result = new List<IntPtr>();
        var me = (uint)Environment.ProcessId;
        foreach (var h in Native.ShFindTopLevelByClass("Shell_TrayWnd"))
            if (Native.ShGetWindowPid(h) != me) result.Add(h);
        foreach (var h in Native.ShFindTopLevelByClass("Shell_SecondaryTrayWnd"))
            if (Native.ShGetWindowPid(h) != me) result.Add(h);
        return result;
    }

    private static int GetState(IntPtr taskbar)
    {
        var abd = new Native.ShAppBarData { cbSize = (uint)Marshal.SizeOf<Native.ShAppBarData>(), hWnd = taskbar };
        return (int)(ulong)Native.ShAppBarMessage(Native.Sh.ABM_GETSTATE, ref abd);
    }

    private static void SetState(IntPtr taskbar, int state)
    {
        var abd = new Native.ShAppBarData
        {
            cbSize = (uint)Marshal.SizeOf<Native.ShAppBarData>(),
            hWnd = taskbar,
            lParam = new IntPtr(state),
        };
        Native.ShAppBarMessage(Native.Sh.ABM_SETSTATE, ref abd);
        Log.Debug("Taskbar", $"ABM_SETSTATE {state} (autohide={(state & Native.Sh.ABS_AUTOHIDE) != 0})");
    }

    private static SavedState? LoadState()
    {
        try
        {
            if (!File.Exists(StateFile)) return null;
            return JsonSerializer.Deserialize<SavedState>(File.ReadAllText(StateFile));
        }
        catch (Exception ex)
        {
            Log.Warn("Taskbar", $"Could not read {StateFile}", ex);
            return null;
        }
    }

    private static void SaveState(int state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
            File.WriteAllText(StateFile, JsonSerializer.Serialize(new SavedState { AppBarState = state }));
        }
        catch (Exception ex)
        {
            Log.Warn("Taskbar", $"Could not write {StateFile}", ex);
        }
    }

    private static void DeleteState()
    {
        try { if (File.Exists(StateFile)) File.Delete(StateFile); }
        catch (Exception ex) { Log.Warn("Taskbar", $"Could not delete {StateFile}", ex); }
    }
}
