using MinShell.Core;
using MinShell.Interop;
using MinShell.WindowManagement;

namespace MinShell.Rules;

/// <summary>Win32 side of a rule: monitor, snap and maximize. UI thread.</summary>
internal static class RulePlacement
{
    private const string Area = "Rules";

    public static void Apply(IntPtr hwnd, RuleOutcome o, ConfigService config)
    {
        if (o.Monitor == null && o.Snap == null && !o.Maximize) return;
        // ShowWindow(SW_RESTORE/SW_MAXIMIZE) and SetWindowPos would reveal a window the workspaces hid.
        if (!Native.IsWindowVisible(hwnd))
        {
            Log.Info(Area, $"Placement skipped (window is hidden on another workspace): {Native.Describe(hwnd)} via {o.Source}");
            return;
        }

        if (o.Monitor != null) MoveToMonitor(hwnd, o.Monitor, o.Source);
        if (o.Snap != null) WindowCommands.Snap(hwnd, o.Snap.ToLowerInvariant(), config);
        if (o.Maximize) Native.ShowWindow(hwnd, Native.SW_MAXIMIZE);
    }

    private static void MoveToMonitor(IntPtr hwnd, MonitorSelector sel, string source)
    {
        var monitors = WindowGeometry.GetMonitors();
        var bounds = monitors.Select(m => m.Bounds).ToList();
        var primary = monitors.FindIndex(m => m.IsPrimary);
        var idx = MonitorOrder.Resolve(sel, bounds, primary);
        if (idx == null)
        {
            Log.Info(Area, $"Monitor {(sel.IsPrimary ? "primary" : sel.Index.ToString())} from {source} does not exist; leaving {Native.Describe(hwnd)} where it is");
            return;
        }
        var dst = monitors[idx.Value];
        var src = WindowGeometry.MonitorOf(hwnd);
        if (src == null || src.Handle == dst.Handle) return;

        var wasMax = Native.IsZoomed(hwnd);
        if (wasMax || Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        var target = WindowGeometry.MapRelative(WindowGeometry.GetFrame(hwnd), src.Work, dst.Work);
        Log.Info(Area, $"Rule {source}: moving {Native.Describe(hwnd)} {src.Work} -> {dst.Work}, frame -> {target}");
        WindowGeometry.ApplyFrame(hwnd, target);
        if (wasMax) Native.ShowWindow(hwnd, Native.SW_MAXIMIZE);
    }
}
