using System.Diagnostics;
using System.Text.Json;
using Dashboard.Core.Web;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Dashboard.App.Web;

/// <summary>What every page window needs: the shared WebView2 environment, the API, static files and the push hub.</summary>
public sealed class WebContext(ApiRouter router, StaticFiles files, PushHub hub, ILoggerFactory loggerFactory)
{
    public ApiRouter Router { get; } = router;
    public StaticFiles Files { get; } = files;
    public PushHub Hub { get; } = hub;
    public ILoggerFactory LoggerFactory { get; } = loggerFactory;

    /// <summary>One environment (one user data folder, one browser process) shared by every page. Set once at startup.</summary>
    public CoreWebView2Environment? Environment { get; set; }
}

/// <summary>A message the page posted with <c>send(type, payload)</c>, other than subscribe/unsubscribe.</summary>
public sealed record PageMessage(string Type, JsonElement Payload)
{
    public string? GetString(string name)
        => Payload.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public double? GetNumber(string name)
        => Payload.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    public bool GetBool(string name)
        => Payload.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

/// <summary>
/// Hosts one page of https://app.local/* in a WebView2 docked into a window. Serves the page itself (static files +
/// /api/*) through WebResourceRequested, so there is no real server or port. Locks navigation to the app origin,
/// tracks the page's push subscriptions and forwards its other messages to the owning window.
/// Used by dashboard views, the bars and the launcher alike. UI thread only.
/// </summary>
public sealed class PageHost : IDisposable
{
    public const string Origin = "https://app.local";

    private readonly WebContext _context;
    private readonly string _path;
    private readonly ILogger _logger;
    private readonly HashSet<string> _subscriptions = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <param name="owner">The window the WebView fills.</param>
    /// <param name="path">Page path, e.g. /views/prs/index.html.</param>
    public PageHost(Control owner, WebContext context, string path, string name)
    {
        _context = context;
        _path = path;
        Name = name;
        _logger = context.LoggerFactory.CreateLogger($"Page.{name}");
        WebView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.Transparent,
        };
        owner.Controls.Add(WebView);
        context.Hub.Register(this);
    }

    public string Name { get; }
    public WebView2 WebView { get; }
    public bool IsReady => WebView.CoreWebView2 is not null;

    /// <summary>The page posted a message (UI thread).</summary>
    public event Action<PageMessage>? MessageReceived;

    /// <summary>The page finished loading (also after F5).</summary>
    public event Action? Loaded;

    public bool IsSubscribed(string topic) => _subscriptions.Contains(topic);

    public async Task InitializeAsync()
    {
        var environment = _context.Environment ?? throw new InvalidOperationException("WebView2 environment not created yet");
        await WebView.EnsureCoreWebView2Async(environment);
        if (_disposed) return;
        var core = WebView.CoreWebView2;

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
        core.NavigationCompleted += (_, e) => { if (e.IsSuccess) Loaded?.Invoke(); };
        core.FrameNavigationStarting += OnFrameNavigationStarting;
        core.NewWindowRequested += OnNewWindowRequested;
        core.WebMessageReceived += OnWebMessageReceived;

        core.Navigate(Origin + _path);
    }

    /// <summary>Sends { topic, data } to the page whether or not it subscribed. UI thread only.</summary>
    public void Push(string topic, object? data)
        => PushJson(JsonSerializer.Serialize(new { topic, data }, ApiRouter.JsonOptions));

    /// <summary>Sends an already serialized { topic, data } message. UI thread only.</summary>
    internal void PushJson(string json)
    {
        if (_disposed || WebView.CoreWebView2 is null)
            return;
        WebView.CoreWebView2.PostWebMessageAsJson(json);
    }

    public void Reload() => WebView.CoreWebView2?.Reload();

    // ---- request handler: fake same-origin server -------------------------------------------

    private async void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var environment = _context.Environment!;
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

                var result = await _context.Router.HandleAsync(e.Request.Method, uri, body);
                var headers = "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff";
                if (result.ContentType is not null)
                    headers = $"Content-Type: {result.ContentType}\r\n{headers}";
                e.Response = environment.CreateWebResourceResponse(
                    result.Body is null ? null : new MemoryStream(result.Body),
                    result.StatusCode, result.ReasonPhrase, headers);
            }
            else
            {
                var file = e.Request.Method is "GET" or "HEAD" ? _context.Files.Get(uri.AbsolutePath) : null;
                e.Response = file is null
                    ? environment.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain")
                    : environment.CreateWebResourceResponse(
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
            e.Response = environment.CreateWebResourceResponse(null, 500, "Internal Server Error", "Content-Type: text/plain");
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
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var typeProp)
                || typeProp.ValueKind != JsonValueKind.String)
                return;
            var type = typeProp.GetString()!;
            var topic = root.TryGetProperty("topic", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

            switch (type)
            {
                case "subscribe" when !string.IsNullOrEmpty(topic):
                    _subscriptions.Add(topic);
                    break;
                case "unsubscribe" when !string.IsNullOrEmpty(topic):
                    _subscriptions.Remove(topic);
                    break;
                default:
                    MessageReceived?.Invoke(new PageMessage(type, root.Clone()));
                    break;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Bad web message from page {Name}", Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Handling a web message from page {Name} failed", Name);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _context.Hub.Unregister(this);
        WebView.Dispose();
    }
}
