using System.Runtime.InteropServices;
using MinShell.Core;
using MinShell.Interop;

namespace MinShell.Bar;

/// <summary>
/// One bar on one monitor: the native half. A non-activating, topmost tool window positioned with SetWindowPos in
/// physical pixels. It knows nothing about what is drawn inside; Dashboard.App subclasses it and adds a WebView2
/// that renders the bar page. Layout, widgets and styling all live in that page.
/// </summary>
public class BarWindow : Form
{
    private const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;

    protected BarConfig Config { get; }

    public BarMonitor Monitor { get; private set; }
    public IntPtr Hwnd { get; private set; }
    public bool HiddenForFullscreen { get; private set; }
    /// <summary>The full strip (including margin) this bar was last placed into, in physical pixels.</summary>
    public RECT LastOuter { get; private set; }
    public bool AppBarRegistered { get; set; }
    /// <summary>Registered window message for appbar callbacks.</summary>
    public uint AppBarMessage { get; set; }

    /// <summary>(window, ABN_* code, lParam). Raised on the UI thread.</summary>
    public event Action<BarWindow, int, IntPtr>? AppBarNotification;
    /// <summary>The window moved to a monitor with another DPI (or the DPI changed).</summary>
    public event Action<BarWindow>? BarDpiChanged;
    /// <summary>explorer.exe (re)created its taskbar: appbar registrations were lost and must be redone.</summary>
    public event Action<BarWindow>? TaskbarCreated;

    private static readonly uint TaskbarCreatedMessage = Native.RegisterWindowMessage("TaskbarCreated");

    public BarWindow(BarMonitor monitor, BarConfig config)
    {
        Monitor = monitor;
        Config = config;
        Text = "MinShell Bar";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        // Black under an extended DWM frame is drawn transparent (or as the backdrop), so the page decides the look.
        BackColor = Color.Black;
        Bounds = new Rectangle(monitor.Rect.Left, monitor.Rect.Top, Math.Max(100, monitor.Rect.Width), Math.Max(1, ThicknessPx));
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | 0x00000008 /* WS_EX_TOPMOST */);
            cp.ExStyle &= ~(int)Native.WS_EX_APPWINDOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Log.Guard("Bar", "apply DWM look", () => Dwm.Apply(Handle, Config.Backdrop, rounded: false));
    }

    // ---------------------------------------------------------------- native window setup

    /// <summary>Creates the HWND. Does not show.</summary>
    public void Initialize()
    {
        Hwnd = Handle; // forces handle creation
        Log.Debug("Bar", $"[{Monitor.Device}] window created hwnd=0x{Hwnd.ToInt64():X}");
    }

    /// <summary>Shows the window without activating it, then (re)applies the placement.</summary>
    public void ShowBar()
    {
        Show();
        Place(LastOuter);
        Log.Info("Bar", $"[{Monitor.Device}] bar shown at {BarPhysicalRect} dpi={Monitor.Dpi} ({Config.Position})");
    }

    /// <summary>Physical rect of the visible bar (inside the margin).</summary>
    public RECT BarPhysicalRect { get; private set; }

    /// <summary>Thickness in physical px of the strip this bar needs (height + margins on both sides).</summary>
    public int ThicknessPx
    {
        get
        {
            var scale = Monitor.Dpi / 96.0;
            return (int)Math.Round(Config.Height * scale) + 2 * (int)Math.Round(Math.Max(0, Config.Margin) * scale);
        }
    }

    /// <summary>Positions the bar inside the reserved <paramref name="outer"/> strip (physical pixels).</summary>
    public void Place(RECT outer)
    {
        if (Hwnd == IntPtr.Zero) return;
        LastOuter = outer;
        var scale = Monitor.Dpi / 96.0;
        var margin = (int)Math.Round(Math.Max(0, Config.Margin) * scale);
        var h = (int)Math.Round(Config.Height * scale);
        var x = outer.Left + margin;
        var w = Math.Max(1, outer.Width - 2 * margin);
        var y = Config.Position.Equals("bottom", StringComparison.OrdinalIgnoreCase)
            ? outer.Bottom - margin - h
            : outer.Top + margin;
        BarPhysicalRect = new RECT(x, y, x + w, y + h);
        if (!Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE))
            Log.Warn("Bar", $"[{Monitor.Device}] SetWindowPos failed, win32 error {Marshal.GetLastWin32Error()}");
        else
            Log.Debug("Bar", $"[{Monitor.Device}] placed at {BarPhysicalRect} (outer {outer}, dpi {Monitor.Dpi})");
    }

    /// <summary>Hide/show for fullscreen apps without activating anything.</summary>
    public void SetFullscreenHidden(bool hidden, string reason)
    {
        if (hidden == HiddenForFullscreen || Hwnd == IntPtr.Zero) return;
        HiddenForFullscreen = hidden;
        Native.ShowWindow(Hwnd, hidden ? Native.SW_HIDE : Native.SW_SHOWNA);
        if (!hidden) Place(LastOuter); // re-assert topmost + position
        Log.Info("Bar", $"[{Monitor.Device}] bar {(hidden ? "hidden" : "shown")} ({reason})");
    }

    /// <summary>Re-assert topmost without moving/activating (other topmost windows may have taken over).</summary>
    public void ReassertTopmost()
    {
        if (Hwnd == IntPtr.Zero || HiddenForFullscreen) return;
        Native.SetWindowPos(Hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    public void UpdateMonitor(BarMonitor m) => Monitor = m;

    // ---------------------------------------------------------------- messages

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE)
        {
            // Clicking the bar must never take focus from the user's window.
            m.Result = MA_NOACTIVATE;
            return;
        }

        base.WndProc(ref m);

        try
        {
            if (m.Msg == Native.BarApi.WM_DPICHANGED)
            {
                var dpi = (uint)((long)m.WParam & 0xFFFF);
                Log.Info("Bar", $"[{Monitor.Device}] WM_DPICHANGED -> {dpi} dpi");
                Monitor = Monitor with { Dpi = dpi };
                // WinForms has already applied the suggested rect; re-assert our physical placement afterwards.
                UiThread.Post(() => Log.Guard("Bar", "dpi re-place", () => BarDpiChanged?.Invoke(this)));
            }
            else if (TaskbarCreatedMessage != 0 && (uint)m.Msg == TaskbarCreatedMessage)
            {
                Log.Info("Bar", $"[{Monitor.Device}] TaskbarCreated broadcast received (explorer restarted)");
                TaskbarCreated?.Invoke(this);
            }
            else if (AppBarMessage != 0 && (uint)m.Msg == AppBarMessage)
            {
                var code = (int)m.WParam;
                Log.Debug("Bar", $"[{Monitor.Device}] appbar notification {code} lParam={m.LParam}");
                AppBarNotification?.Invoke(this, code, m.LParam);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Bar", $"[{Monitor.Device}] WndProc failed (msg 0x{m.Msg:X})", ex);
        }
    }

    // ---------------------------------------------------------------- teardown

    public void Teardown()
    {
        Log.Guard("Bar", "close bar window", Close);
        Log.Guard("Bar", "dispose bar window", Dispose);
        Log.Info("Bar", $"[{Monitor.Device}] bar closed");
    }
}

/// <summary>DWM look shared by the bar and launcher windows.</summary>
public static class Dwm
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_DONOTROUND = 1, DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    /// <summary>
    /// Extends the frame over the whole client area so black pixels show the backdrop: "none" = see-through (the page's
    /// own background colors show), "acrylic" / "mica" = system material (only while the window is active on Windows 11).
    /// </summary>
    public static void Apply(IntPtr hwnd, string? backdrop, bool rounded)
    {
        var dark = 1;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        var corner = rounded ? DWMWCP_ROUND : DWMWCP_DONOTROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
        var type = (backdrop ?? "").Trim().ToLowerInvariant() switch
        {
            "mica" => 2,
            "acrylic" => 3,
            "tabbed" => 4,
            _ => 1, // none
        };
        DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int));
    }
}
