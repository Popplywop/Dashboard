using MinShell.Core;
using MinShell.Interop;

namespace MinShell.WindowManagement;

/// <summary>A display with its work area (excludes the bar's appbar space) and DPI. All values physical pixels.</summary>
internal sealed record MonitorData(IntPtr Handle, RECT Bounds, RECT Work, uint Dpi, bool IsPrimary = false);

/// <summary>Monitor / frame helpers shared by the window commands.</summary>
internal static class WindowGeometry
{
    private const string Area = "WindowCmd";

    public static List<MonitorData> GetMonitors()
    {
        var list = new List<MonitorData>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref RECT __, IntPtr ___) =>
        {
            var m = FromHandle(h);
            if (m != null) list.Add(m);
            return true;
        }, IntPtr.Zero);
        list.Sort((a, b) => a.Bounds.Left != b.Bounds.Left ? a.Bounds.Left.CompareTo(b.Bounds.Left) : a.Bounds.Top.CompareTo(b.Bounds.Top));
        return list;
    }

    public static MonitorData? FromHandle(IntPtr h)
    {
        var info = MONITORINFOEX.Create();
        if (!Native.GetMonitorInfo(h, ref info))
        {
            Log.Warn(Area, $"GetMonitorInfo failed for 0x{h.ToInt64():X}, error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
            return null;
        }
        uint dpi = 96;
        try { if (Native.GetDpiForMonitor(h, Native.WmMDT_EFFECTIVE_DPI, out var dx, out _) == 0 && dx > 0) dpi = dx; }
        catch (Exception ex) { Log.Debug(Area, $"GetDpiForMonitor failed: {ex.Message}"); }
        return new MonitorData(h, info.rcMonitor, info.rcWork, dpi, (info.dwFlags & Native.MONITORINFOF_PRIMARY) != 0);
    }

    public static MonitorData? MonitorOf(IntPtr hwnd) =>
        FromHandle(Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST));

    /// <summary>Visible frame (what the user sees); falls back to the window rect when DWM does not answer.</summary>
    public static RECT GetFrame(IntPtr hwnd)
    {
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out RECT r, System.Runtime.InteropServices.Marshal.SizeOf<RECT>()) == 0)
            return r;
        Native.GetWindowRect(hwnd, out r);
        return r;
    }

    /// <summary>Invisible resize-border thickness on each side (GetWindowRect minus extended frame bounds).</summary>
    public static (int L, int T, int R, int B) GetInsets(IntPtr hwnd)
    {
        if (!Native.GetWindowRect(hwnd, out var wr)) return (0, 0, 0, 0);
        var fr = GetFrame(hwnd);
        return (fr.Left - wr.Left, fr.Top - wr.Top, wr.Right - fr.Right, wr.Bottom - fr.Bottom);
    }

    /// <summary>
    /// Places the VISIBLE frame of the window at <paramref name="target"/>, compensating the invisible borders.
    /// Two passes: the second corrects DPI-change resizes when the window crossed monitors.
    /// </summary>
    public static void ApplyFrame(IntPtr hwnd, RECT target)
    {
        if (Native.IsIconic(hwnd) || Native.IsZoomed(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
        for (var pass = 0; pass < 2; pass++)
        {
            var (l, t, r, b) = GetInsets(hwnd);
            var x = target.Left - l;
            var y = target.Top - t;
            var w = target.Width + l + r;
            var h = target.Height + t + b;
            if (!Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE))
                Log.Warn(Area, $"SetWindowPos failed for {Native.Describe(hwnd)}, error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
            if (Close(GetFrame(hwnd), target, 1)) break;
        }
        var actual = GetFrame(hwnd);
        Log.Info(Area, $"Placed {Native.Describe(hwnd)}: wanted {target}, got {actual}");
    }

    public static bool Close(RECT a, RECT b, int tol) =>
        Math.Abs(a.Left - b.Left) <= tol && Math.Abs(a.Top - b.Top) <= tol &&
        Math.Abs(a.Right - b.Right) <= tol && Math.Abs(a.Bottom - b.Bottom) <= tol;

    /// <summary>
    /// Maps a frame to the same relative position and size inside another work area. Clamped so the result fits
    /// the target (shrunk if larger, then shifted in): a window never lands partly off-screen after a move.
    /// </summary>
    public static RECT MapRelative(RECT frame, RECT fromWork, RECT toWork)
    {
        double fx = (frame.Left - fromWork.Left) / (double)Math.Max(1, fromWork.Width);
        double fy = (frame.Top - fromWork.Top) / (double)Math.Max(1, fromWork.Height);
        double fw = frame.Width / (double)Math.Max(1, fromWork.Width);
        double fh = frame.Height / (double)Math.Max(1, fromWork.Height);
        var w = Math.Min((int)Math.Round(fw * toWork.Width), toWork.Width);
        var h = Math.Min((int)Math.Round(fh * toWork.Height), toWork.Height);
        var x = toWork.Left + (int)Math.Round(fx * toWork.Width);
        var y = toWork.Top + (int)Math.Round(fy * toWork.Height);
        x = Math.Clamp(x, toWork.Left, toWork.Right - w);
        y = Math.Clamp(y, toWork.Top, toWork.Bottom - h);
        return new RECT(x, y, x + w, y + h);
    }

    public static int ScaleGap(int gap, uint dpi) => (int)Math.Round(gap * dpi / 96.0);

    /// <summary>
    /// Cell <paramref name="start"/>..<paramref name="start"/>+<paramref name="span"/> of an n-cell split of
    /// [origin, origin+total) with <paramref name="gap"/> between cells. Returns (begin, end) in absolute px.
    /// </summary>
    public static (int Begin, int End) Span(int origin, int total, int gap, int start, int span, int n)
    {
        var cell = (total - (n - 1) * gap) / (double)n;
        var begin = origin + (int)Math.Round(start * (cell + gap));
        var end = origin + (int)Math.Round((start + span) * cell + (start + span - 1) * gap);
        return (begin, end);
    }
}
