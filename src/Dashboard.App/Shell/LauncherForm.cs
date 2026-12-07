using System.Runtime.InteropServices;
using Dashboard.App.Web;
using Microsoft.Extensions.Logging;
using MinShell.Bar;
using MinShell.Core;
using MinShell.Interop;
using MinShell.Launcher;

namespace Dashboard.App.Shell;

/// <summary>
/// The launcher: a borderless, topmost card hosting wwwroot/views/launcher. Searching, keyboard navigation and
/// rendering are the page's job; this window positions itself on the cursor's monitor, grabs the foreground,
/// follows the page's height and hides when it loses activation.
/// </summary>
internal sealed class LauncherForm : Form, ILauncherWindow
{
    private const string Area = "Launcher";
    private const int CardWidth = 640;
    private const int InitialHeight = 72;

    private readonly PageHost _page;
    private readonly ILogger _logger;
    private readonly string _backdrop;
    private DateTime _shownAt;
    private int _activateRetries;
    private bool _closing, _pageReady, _showPending;
    private double _pageHeight = InitialHeight;

    public LauncherForm(WebContext context, string backdrop)
    {
        _backdrop = backdrop;
        _logger = context.LoggerFactory.CreateLogger("Page.launcher");
        Text = "Launcher";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.Black;
        Size = new Size(CardWidth, InitialHeight);

        _page = new PageHost(this, context, "/views/launcher/index.html", "launcher");
        _page.MessageReceived += OnPageMessage;
        _page.Loaded += () =>
        {
            _pageReady = true;
            if (_showPending) { _showPending = false; ShowNow(); }
        };
        _ = InitializePageAsync();
    }

    private async Task InitializePageAsync()
    {
        try
        {
            await _page.InitializeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Launcher page failed to load");
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)Native.WS_EX_TOOLWINDOW; // keep out of Alt+Tab
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Log.Guard(Area, "apply DWM look", () => Dwm.Apply(Handle, _backdrop, rounded: true));
    }

    // ---------------- ILauncherWindow ----------------

    bool ILauncherWindow.IsVisible => Visible;

    public void ShowLauncher(ShellConfig config)
    {
        if (!_pageReady)
        {
            // First use right after startup: show as soon as the page has loaded.
            _showPending = true;
            Log.Debug(Area, "Launcher page still loading; show queued");
            return;
        }
        ShowNow();
    }

    private void ShowNow()
    {
        _page.Push("launcher.show", null); // page clears the box and shows recent items
        PositionOnCursorMonitor();
        _shownAt = DateTime.UtcNow;
        _activateRetries = 0;
        Show();
        PositionOnCursorMonitor();
        TakeFocus();
        // Late retry in case the foreground lock won the first round.
        BeginInvoke(() => Log.Guard(Area, "late focus", () =>
        {
            if (Visible && Form.ActiveForm != this) { Log.Debug(Area, "Not active after show, forcing foreground again"); TakeFocus(); }
        }));
    }

    public void HideLauncher()
    {
        _showPending = false;
        Hide();
    }

    public void ForceClose()
    {
        _closing = true;
        Close();
    }

    private void TakeFocus()
    {
        Native.ForceForeground(Handle);
        Activate();
        _page.WebView.Focus();
        _page.Push("launcher.focus", null);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Log.Guard(Area, "deactivated", () =>
        {
            if (!Visible) return;
            // During the first moments after Show the foreground change may still be settling: retry instead of hiding.
            if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 300 && _activateRetries < 2)
            {
                _activateRetries++;
                Log.Debug(Area, $"Deactivated right after show; re-activating (try {_activateRetries})");
                BeginInvoke(() => Log.Guard(Area, "re-activate", () => { if (Visible) TakeFocus(); }));
                return;
            }
            Log.Info(Area, "Lost activation; hiding launcher");
            Hide();
        });
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_closing && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; // Alt+F4 just hides it
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    // ---------------- page messages ----------------

    private void OnPageMessage(PageMessage message)
    {
        switch (message.Type)
        {
            case "hide":
                Hide();
                Log.Info(Area, "Launcher hidden");
                break;
            case "resize" when message.GetNumber("height") is { } height:
                _pageHeight = Math.Clamp(height, 40, 900);
                ApplyHeight();
                break;
        }
    }

    private void ApplyHeight()
    {
        var px = (int)Math.Ceiling(_pageHeight * DeviceDpi / 96.0);
        if (Height != px)
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, Width, px, Native.SWP_NOACTIVATE | Native.SWP_NOMOVE);
    }

    /// <summary>Centre horizontally on the monitor under the cursor, ~25% from the top (physical pixels, DPI-correct).</summary>
    private void PositionOnCursorMonitor()
    {
        Native.Lch.GetCursorPos(out var pt);
        var mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
        var mi = MONITORINFOEX.Create();
        if (!Native.GetMonitorInfo(mon, ref mi))
        {
            Log.Warn(Area, $"GetMonitorInfo failed, Win32 error {Marshal.GetLastWin32Error()}");
            return;
        }
        uint dpi = 96;
        if (Native.GetDpiForMonitor(mon, 0, out var dx, out _) == 0 && dx > 0) dpi = dx;
        var scale = dpi / 96.0;
        var widthPx = (int)Math.Round(CardWidth * scale);
        var heightPx = (int)Math.Ceiling(_pageHeight * scale);
        var x = mi.rcWork.Left + (mi.rcWork.Width - widthPx) / 2;
        var y = mi.rcWork.Top + (int)(mi.rcWork.Height * 0.25);
        if (!Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, widthPx, heightPx, Native.SWP_NOACTIVATE))
            Log.Warn(Area, $"SetWindowPos failed, Win32 error {Marshal.GetLastWin32Error()}");
        Log.Debug(Area, $"Positioned at ({x},{y}) {widthPx}x{heightPx} on monitor {mi.rcMonitor} dpi {dpi}");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _page.Dispose();
        base.Dispose(disposing);
    }
}
