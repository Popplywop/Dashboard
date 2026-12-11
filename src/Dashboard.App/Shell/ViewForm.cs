using Dashboard.App.Web;
using Dashboard.Core.Layout;

namespace Dashboard.App.Shell;

/// <summary>
/// One floating dashboard view: a borderless, resizable window hosting its page (wwwroot/views/{id}/index.html).
/// Dragged by its header, resized from its edges, snapped to neighbours and screen edges on release.
/// Pinned views (the header's pin button or <c>view-pin</c>) stay above every other window.
/// </summary>
internal sealed class ViewForm : Form
{
    private const int LogicalGap = 10;
    private const int LogicalSnapThreshold = 16;
    private const int LogicalResizeBorder = 6;

    private readonly ViewDefinition _view;
    private readonly NativeMethods.Backdrop _backdrop;
    private readonly Func<ViewForm, IEnumerable<Rectangle>> _neighbors;
    private readonly PageHost _page;
    private Rectangle _boundsBeforeSizeMove;

    public ViewForm(
        ViewDefinition view,
        Rectangle initialBounds,
        WebContext context,
        NativeMethods.Backdrop backdrop,
        Func<ViewForm, IEnumerable<Rectangle>> neighbors)
    {
        _view = view;
        _backdrop = backdrop;
        _neighbors = neighbors;

        Text = view.Title;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Bounds = initialBounds;
        TopMost = view.TopMost;
        MinimumSize = new Size(240, 160);
        // Black under an extended DWM frame is rendered as the system backdrop.
        BackColor = Color.Black;
        Padding = new Padding(LogicalToDeviceUnits(LogicalResizeBorder));

        _page = new PageHost(this, context, $"/views/{view.Id}/index.html", view.Id);
        _page.MessageReceived += OnPageMessage;
        // Also after F5: the reloaded page has lost the pin button's state.
        _page.Loaded += PushState;
    }

    public ViewDefinition View => _view;

    /// <summary>The user hid the view (close button or Alt+F4).</summary>
    public event EventHandler? HideRequested;

    /// <summary>The user pressed the header's pin button.</summary>
    public event EventHandler? PinToggleRequested;

    /// <summary>A move or resize finished (after snapping).</summary>
    public event EventHandler? LayoutCommitted;

    public Task InitializeAsync() => _page.InitializeAsync();

    /// <summary>Applies <see cref="ViewDefinition.TopMost"/> to the window and tells the page.</summary>
    public void ApplyTopMost()
    {
        TopMost = _view.TopMost;
        PushState();
    }

    private void PushState() => _page.Push("view.state", new { topMost = _view.TopMost });

    private void OnPageMessage(PageMessage message)
    {
        switch (message.Type)
        {
            case "drag":
                NativeMethods.BeginWindowDrag(Handle);
                break;
            case "close":
                HideRequested?.Invoke(this, EventArgs.Empty);
                break;
            case "pin":
                PinToggleRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    // ---- window chrome: backdrop, resize border, snapping -------------------------------------

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyWindows11Look(Handle, _backdrop);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Padding = new Padding(LogicalToDeviceUnits(LogicalResizeBorder));
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == NativeMethods.WM_NCHITTEST && (int)m.Result == NativeMethods.HTCLIENT)
        {
            // The WebView covers everything except the padding; the padding acts as the resize border.
            var lp = m.LParam.ToInt64();
            var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
            var b = Padding.Left;
            bool left = p.X < b, right = p.X >= ClientSize.Width - b, top = p.Y < b, bottom = p.Y >= ClientSize.Height - b;
            m.Result = (top, bottom, left, right) switch
            {
                (true, _, true, _) => NativeMethods.HTTOPLEFT,
                (true, _, _, true) => NativeMethods.HTTOPRIGHT,
                (_, true, true, _) => NativeMethods.HTBOTTOMLEFT,
                (_, true, _, true) => NativeMethods.HTBOTTOMRIGHT,
                (true, _, _, _) => NativeMethods.HTTOP,
                (_, true, _, _) => NativeMethods.HTBOTTOM,
                (_, _, true, _) => NativeMethods.HTLEFT,
                (_, _, _, true) => NativeMethods.HTRIGHT,
                _ => NativeMethods.HTCLIENT,
            };
        }
    }

    protected override void OnResizeBegin(EventArgs e)
    {
        base.OnResizeBegin(e);
        _boundsBeforeSizeMove = Bounds;
    }

    /// <summary>Fires at the end of both moves and resizes (WM_EXITSIZEMOVE).</summary>
    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        var workArea = Screen.FromRectangle(Bounds).WorkingArea;
        var others = _neighbors(this).ToList();
        var gap = LogicalToDeviceUnits(LogicalGap);
        var threshold = LogicalToDeviceUnits(LogicalSnapThreshold);

        var snapped = Size == _boundsBeforeSizeMove.Size
            ? Snapper.SnapMove(Bounds, others, workArea, gap, threshold)
            : Snapper.SnapResize(Bounds, _boundsBeforeSizeMove, others, workArea, gap, threshold);
        if (snapped != Bounds)
            Bounds = snapped;

        LayoutCommitted?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            // Alt+F4 on a view hides it; the app keeps running in the tray.
            e.Cancel = true;
            HideRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _page.Dispose();
        base.Dispose(disposing);
    }
}
