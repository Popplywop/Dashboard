using MinShell.Core;
using MinShell.Interop;

namespace MinShell.WindowManagement;

/// <summary>
/// Registers workspace / focus / snap / window commands. Handlers run on the UI thread (CommandRegistry guarantees it)
/// and always read config.Current when executed, so config hot-reload applies immediately.
/// </summary>
public static class WindowCommands
{
    private const string Area = "WindowCmd";

    public static void Register(CommandRegistry commands, IWindowTracker tracker, IWorkspaceManager workspaces, ConfigService config)
    {
        commands.Register("workspace", "workspace <N> — switch to workspace N (1-based)", args =>
        {
            if (!TryIndex(args, workspaces, out var i, "workspace")) return;
            workspaces.SwitchTo(i);
        });
        commands.Register("workspace-next", "switch to the next workspace (wraps)", _ =>
            workspaces.SwitchTo((workspaces.ActiveIndex + 1) % workspaces.Count));
        commands.Register("workspace-prev", "switch to the previous workspace (wraps)", _ =>
            workspaces.SwitchTo((workspaces.ActiveIndex - 1 + workspaces.Count) % workspaces.Count));
        commands.Register("move-to-workspace", "move-to-workspace <N> [follow] — send the focused window to workspace N", args =>
        {
            if (!TryIndex(args, workspaces, out var i, "move-to-workspace")) return;
            var w = Target(tracker, "move-to-workspace");
            if (w == IntPtr.Zero) return;
            workspaces.MoveWindowTo(w, i, args.Skip(1).Any(a => a.Equals("follow", StringComparison.OrdinalIgnoreCase)));
        });

        commands.Register("focus", "focus left|right|up|down — focus the nearest window in that direction", args =>
            Focus(tracker, workspaces, args.FirstOrDefault() ?? ""));

        commands.Register("snap",
            "snap left|right|top|bottom|top-left|top-right|bottom-left|bottom-right — snap the focused window (repeat left/right to cycle 1/2, 1/3, 2/3)",
            args =>
            {
                var w = Target(tracker, "snap");
                if (w != IntPtr.Zero) Snap(w, (args.FirstOrDefault() ?? "").ToLowerInvariant(), config);
            });

        commands.Register("maximize-toggle", "maximize or restore the focused window", _ =>
        {
            var w = Target(tracker, "maximize-toggle");
            if (w == IntPtr.Zero) return;
            var max = Native.IsZoomed(w);
            Log.Info(Area, $"{(max ? "Restoring" : "Maximizing")} {Native.Describe(w)}");
            Native.ShowWindow(w, max ? Native.SW_RESTORE : Native.SW_MAXIMIZE);
        });

        commands.Register("center", "center the focused window at the configured size", _ =>
        {
            var w = Target(tracker, "center");
            if (w == IntPtr.Zero) return;
            var mon = WindowGeometry.MonitorOf(w);
            if (mon == null) return;
            var snap = config.Current.Snap;
            var fw = Math.Clamp(snap.CenterWidth, 0.1, 1.0);
            var fh = Math.Clamp(snap.CenterHeight, 0.1, 1.0);
            var ww = (int)(mon.Work.Width * fw);
            var hh = (int)(mon.Work.Height * fh);
            var x = mon.Work.Left + (mon.Work.Width - ww) / 2;
            var y = mon.Work.Top + (mon.Work.Height - hh) / 2;
            Log.Info(Area, $"Center {Native.Describe(w)} on work area {mon.Work} at {fw:P0}x{fh:P0}");
            WindowGeometry.ApplyFrame(w, new RECT(x, y, x + ww, y + hh));
        });

        commands.Register("minimize", "minimize the focused window", _ =>
        {
            var w = Target(tracker, "minimize");
            if (w == IntPtr.Zero) return;
            Log.Info(Area, $"Minimizing {Native.Describe(w)}");
            Native.ShowWindowAsync(w, Native.SW_MINIMIZE);
        });

        commands.Register("close", "close the focused window (WM_CLOSE)", _ =>
        {
            var w = Target(tracker, "close");
            if (w == IntPtr.Zero) return;
            Log.Info(Area, $"Closing {Native.Describe(w)}");
            if (!Native.PostMessage(w, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
                Log.Warn(Area, $"PostMessage(WM_CLOSE) failed, error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
        });

        commands.Register("move-to-monitor", "move-to-monitor next|prev — move the focused window to another monitor", args =>
        {
            var w = Target(tracker, "move-to-monitor");
            if (w != IntPtr.Zero) MoveToMonitor(w, (args.FirstOrDefault() ?? "next").ToLowerInvariant());
        });

        commands.Register("list-windows", "log every managed window (workspace, process, rect) for debugging", _ =>
        {
            var list = tracker.ManagedWindows;
            Log.Info(Area, $"list-windows: {list.Count} managed window(s), active workspace {workspaces.ActiveIndex + 1}, focused 0x{tracker.FocusedWindow.ToInt64():X}");
            foreach (var w in list)
            {
                Native.GetWindowRect(w, out var r);
                var ws = workspaces.WorkspaceOf(w);
                var state = (Native.IsWindowVisible(w) ? "visible" : "hidden") +
                            (Native.IsIconic(w) ? ",minimized" : Native.IsZoomed(w) ? ",maximized" : "");
                Log.Info(Area, $"  {Native.Describe(w)} ws={(ws.HasValue ? ws.Value + 1 : -1)} proc={tracker.GetProcessName(w)} rect={r} {state}");
            }
        });
    }

    // ------------------------------------------------------------------ helpers

    private static bool TryIndex(string[] args, IWorkspaceManager ws, out int index, string cmd)
    {
        index = -1;
        if (args.Length == 0 || !int.TryParse(args[0], out var n) || n < 1 || n > ws.Count)
        {
            Log.Warn(Area, $"{cmd}: expected a workspace number 1..{ws.Count}, got '{string.Join(' ', args)}'");
            return false;
        }
        index = n - 1;
        return true;
    }

    /// <summary>The window commands act on: the focused managed window, else the last one that was focused and is still visible.</summary>
    private static IntPtr Target(IWindowTracker tracker, string cmd)
    {
        var w = tracker.FocusedWindow;
        if (w == IntPtr.Zero && tracker is WindowTracker wt) w = wt.LastManagedFocus;
        if (w == IntPtr.Zero || !Native.IsWindow(w) || !Native.IsWindowVisible(w))
        {
            Log.Warn(Area, $"{cmd}: no focused managed window to act on");
            return IntPtr.Zero;
        }
        return w;
    }

    // ------------------------------------------------------------------ focus

    private static void Focus(IWindowTracker tracker, IWorkspaceManager workspaces, string dir)
    {
        if (dir is not ("left" or "right" or "up" or "down")) { Log.Warn(Area, $"focus: unknown direction '{dir}'"); return; }
        var cur = Target(tracker, "focus");
        if (cur == IntPtr.Zero) return;
        var cr = WindowGeometry.GetFrame(cur);
        double cx = (cr.Left + cr.Right) / 2.0, cy = (cr.Top + cr.Bottom) / 2.0;

        IntPtr best = IntPtr.Zero;
        var bestScore = double.MaxValue;
        foreach (var w in tracker.ManagedWindows)
        {
            if (w == cur || workspaces.WorkspaceOf(w) != workspaces.ActiveIndex) continue;
            if (!Native.IsWindowVisible(w) || Native.IsIconic(w)) continue;
            var r = WindowGeometry.GetFrame(w);
            var dx = (r.Left + r.Right) / 2.0 - cx;
            var dy = (r.Top + r.Bottom) / 2.0 - cy;
            // primary = distance along the direction (must be positive), perp = off-axis distance (penalised).
            var (primary, perp) = dir switch { "left" => (-dx, dy), "right" => (dx, dy), "up" => (-dy, dx), _ => (dy, dx) };
            if (primary <= 0) continue;
            var score = primary + 2 * Math.Abs(perp);
            if (score < bestScore) { bestScore = score; best = w; }
        }

        if (best == IntPtr.Zero) { Log.Info(Area, $"focus {dir}: no window in that direction from {Native.Describe(cur)}"); return; }
        Log.Info(Area, $"focus {dir}: {Native.Describe(cur)} -> {Native.Describe(best)}");
        Native.ForceForeground(best);
    }

    // ------------------------------------------------------------------ snap

    private static void Snap(IntPtr hwnd, string dir, ConfigService config)
    {
        dir = dir.Replace("-", "");
        if (dir is not ("left" or "right" or "top" or "bottom" or "topleft" or "topright" or "bottomleft" or "bottomright"))
        { Log.Warn(Area, $"snap: unknown direction '{dir}'"); return; }

        var mon = WindowGeometry.MonitorOf(hwnd);
        if (mon == null) return;
        var gap = WindowGeometry.ScaleGap(Math.Max(0, config.Current.Snap.Gap), mon.Dpi);

        var stage = 0;
        if (dir is "left" or "right" && !Native.IsZoomed(hwnd) && !Native.IsIconic(hwnd))
        {
            // Stateless cycling: if the window already sits exactly in stage k, go to k+1.
            var frame = WindowGeometry.GetFrame(hwnd);
            for (var k = 0; k < 3; k++)
                if (WindowGeometry.Close(frame, SnapRect(mon.Work, gap, dir, k), 6)) { stage = (k + 1) % 3; break; }
        }

        var target = SnapRect(mon.Work, gap, dir, stage);
        Log.Info(Area, $"snap {dir} (stage {stage}) {Native.Describe(hwnd)} gap {gap}px dpi {mon.Dpi} work {mon.Work} -> {target}");
        WindowGeometry.ApplyFrame(hwnd, target);
    }

    /// <summary>Target visible frame for a snap direction inside the work area (gap on edges and between cells).</summary>
    private static RECT SnapRect(RECT work, int gap, string dir, int stage)
    {
        var inner = new RECT(work.Left + gap, work.Top + gap, work.Right - gap, work.Bottom - gap);
        // (start, span, cells) horizontally and vertically.
        (int s, int sp, int n) h = (0, 1, 1), v = (0, 1, 1);
        switch (dir)
        {
            case "left": h = stage switch { 0 => (0, 1, 2), 1 => (0, 1, 3), _ => (0, 2, 3) }; break;
            case "right": h = stage switch { 0 => (1, 1, 2), 1 => (2, 1, 3), _ => (1, 2, 3) }; break;
            case "top": v = (0, 1, 2); break;
            case "bottom": v = (1, 1, 2); break;
            case "topleft": h = (0, 1, 2); v = (0, 1, 2); break;
            case "topright": h = (1, 1, 2); v = (0, 1, 2); break;
            case "bottomleft": h = (0, 1, 2); v = (1, 1, 2); break;
            case "bottomright": h = (1, 1, 2); v = (1, 1, 2); break;
        }
        var (x0, x1) = WindowGeometry.Span(inner.Left, inner.Width, gap, h.s, h.sp, h.n);
        var (y0, y1) = WindowGeometry.Span(inner.Top, inner.Height, gap, v.s, v.sp, v.n);
        return new RECT(x0, y0, x1, y1);
    }

    // ------------------------------------------------------------------ monitors

    private static void MoveToMonitor(IntPtr hwnd, string which)
    {
        if (which is not ("next" or "prev")) { Log.Warn(Area, $"move-to-monitor: expected next|prev, got '{which}'"); return; }
        var monitors = WindowGeometry.GetMonitors();
        if (monitors.Count < 2) { Log.Info(Area, "move-to-monitor: only one monitor"); return; }
        var src = WindowGeometry.MonitorOf(hwnd);
        if (src == null) return;
        var idx = monitors.FindIndex(m => m.Handle == src.Handle);
        if (idx < 0) idx = 0;
        var dst = monitors[(idx + (which == "next" ? 1 : monitors.Count - 1)) % monitors.Count];

        var wasMax = Native.IsZoomed(hwnd);
        if (wasMax || Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        var f = WindowGeometry.GetFrame(hwnd);

        // Keep relative position and size within the work area.
        double fx = (f.Left - src.Work.Left) / (double)src.Work.Width, fy = (f.Top - src.Work.Top) / (double)src.Work.Height;
        double fw = f.Width / (double)src.Work.Width, fh = f.Height / (double)src.Work.Height;
        var x = dst.Work.Left + (int)Math.Round(fx * dst.Work.Width);
        var y = dst.Work.Top + (int)Math.Round(fy * dst.Work.Height);
        var w = (int)Math.Round(fw * dst.Work.Width);
        var h = (int)Math.Round(fh * dst.Work.Height);
        Log.Info(Area, $"move-to-monitor {which}: {Native.Describe(hwnd)} {src.Work} (dpi {src.Dpi}) -> {dst.Work} (dpi {dst.Dpi}), frame {f} -> ({x},{y} {w}x{h}), wasMaximized={wasMax}");
        WindowGeometry.ApplyFrame(hwnd, new RECT(x, y, x + w, y + h));
        if (wasMax) Native.ShowWindow(hwnd, Native.SW_MAXIMIZE);
    }
}
