using System.Diagnostics;
using System.Text.Json;
using Dashboard.App.Web;
using Dashboard.Core.Layout;
using Dashboard.Core.Web;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Dashboard.App.Shell;

/// <summary>
/// One floating view: a borderless window hosting a WebView2. Serves https://app.local/* itself
/// (static files + /api/*) through WebResourceRequested, so there is no real server or port.
/// </summary>
internal sealed class ViewForm : Form
{
    public const string Origin = "https://app.local";
    private const int LogicalGap = 10;
    private const int LogicalSnapThreshold = 16;
    private const int LogicalResizeBorder = 6;

    private readonly ViewDefinition _view;
    private readonly CoreWebView2Environment _environment;
    private readonly ApiRouter _router;
    private readonly StaticFiles _files;
    private readonly ILogger _logger;
    private readonly NativeMethods.Backdrop _backdrop;
    private readonly Func<ViewForm, IEnumerable<Rectangle>> _neighbors;
    private readonly WebView2 _webView;
    private readonly HashSet<string> _subscriptions = new(StringComparer.Ordinal);
    private Rectangle _boundsBeforeSizeMove;

    public ViewForm(
        ViewDefinition view,
        Rectangle initialBounds,
        CoreWebView2Environment environment,
        ApiRouter router,
        StaticFiles files,
        ILogger logger,
        NativeMethods.Backdrop backdrop,
        Func<ViewForm, IEnumerable<Rectangle>> neighbors)
    {
        _view = view;
        _environment = environment;
        _router = router;
        _files = files;
        _logger = logger;
        _backdrop = backdrop;
        _neighbors = neighbors;

        Text = view.Title;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Bounds = initialBounds;
        MinimumSize = new Size(240, 160);
        // Black under an extended DWM frame is rendered as the system backdrop.
        BackColor = Color.Black;
        Padding = new Padding(LogicalToDeviceUnits(LogicalResizeBorder));

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.Transparent,
        };
        Controls.Add(_webView);
    }

    public ViewDefinition View => _view;

    /// <summary>The user hid the view (close button or Alt+F4).</summary>
    public event EventHandler? HideRequested;

    /// <summary>A move or resize finished (after snapping).</summary>
    public event EventHandler? LayoutCommitted;

    public bool IsSubscribed(string topic) => _subscriptions.Contains(topic);

    public async Task InitializeAsync()
    {
        await _webView.EnsureCoreWebView2Async(_environment);
        var core = _webView.CoreWebView2;

        var settings = core.Settings;
#if DEBUG
        settings.AreDevToolsEnabled = true;
        settings.AreDefaultContextMenusEnabled = true;
#else
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
#endif
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = true;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;

        core.AddWebResourceRequestedFilter(Origin + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.WebMessageReceived += OnWebMessageReceived;

        core.Navigate($"{Origin}/views/{_view.Id}/index.html");
    }

    /// <summary>Sends { topic, data } to the page. UI thread only.</summary>
    public void Push(string topic, object? data)
    {
        if (_webView.CoreWebView2 is null)
            return;
        var json = JsonSerializer.Serialize(new { topic, data }, ApiRouter.JsonOptions);
        _webView.CoreWebView2.PostWebMessageAsJson(json);
    }

    // ---- request handler: fake same-origin server -------------------------------------------

    private async void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var uri = new Uri(e.Request.Uri);
            if (uri.AbsolutePath.StartsWith(ApiRouter.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                // Copy the body on the UI thread; the COM stream should not be read after an await.
                MemoryStream? body = null;
                if (e.Request.Content is { } content)
                {
                    body = new MemoryStream();
                    content.CopyTo(body);
                    body.Position = 0;
                }

                var result = await _router.HandleAsync(e.Request.Method, uri, body);
                var headers = "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff";
                if (result.ContentType is not null)
                    headers = $"Content-Type: {result.ContentType}\r\n{headers}";
                e.Response = _environment.CreateWebResourceResponse(
                    result.Body is null ? null : new MemoryStream(result.Body),
                    result.StatusCode, result.ReasonPhrase, headers);
            }
            else
            {
                var file = e.Request.Method is "GET" or "HEAD" ? _files.Get(uri.AbsolutePath) : null;
                e.Response = file is null
                    ? _environment.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain")
                    : _environment.CreateWebResourceResponse(
                        new MemoryStream(file.Content), 200, "OK",
                        $"Content-Type: {file.ContentType}\r\n" +
                        $"Content-Security-Policy: {StaticFiles.ContentSecurityPolicy}\r\n" +
                        "X-Content-Type-Options: nosniff\r\n" +
                        "Cache-Control: no-cache");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Method} {Uri} failed", e.Request.Method, e.Request.Uri);
            e.Response = _environment.CreateWebResourceResponse(null, 500, "Internal Server Error", "Content-Type: text/plain");
        }
        finally
        {
            deferral.Complete();
        }
    }

    // ---- navigation lockdown ------------------------------------------------------------------

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (IsAppUrl(e.Uri))
        {
            _subscriptions.Clear(); // page is (re)loading; it will subscribe again
            return;
        }
        e.Cancel = true;
        OpenExternal(e.Uri);
    }

    private void OnFrameNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!IsAppUrl(e.Uri))
            e.Cancel = true;
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true; // never open popups
        if (!IsAppUrl(e.Uri))
            OpenExternal(e.Uri);
    }

    private static bool IsAppUrl(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && uri.Scheme == Uri.UriSchemeHttps
           && string.Equals(uri.Host, "app.local", StringComparison.OrdinalIgnoreCase)
           && uri.IsDefaultPort;

    private void OpenExternal(string url)
    {
        // Only hand http(s) links to the shell; never file:, ms-*, or other protocol handlers.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            _logger.LogWarning("Blocked navigation to {Url}", url);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not open {Url}", uri);
        }
    }

    // ---- messages from the page ---------------------------------------------------------------

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsAppUrl(e.Source))
            return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var typeProp))
                return;
            var topic = root.TryGetProperty("topic", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

            switch (typeProp.GetString())
            {
                case "drag":
                    NativeMethods.BeginWindowDrag(Handle);
                    break;
                case "close":
                    HideRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case "subscribe" when !string.IsNullOrEmpty(topic):
                    _subscriptions.Add(topic);
                    break;
                case "unsubscribe" when !string.IsNullOrEmpty(topic):
                    _subscriptions.Remove(topic);
                    break;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Bad web message from view {Id}", _view.Id);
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
}
