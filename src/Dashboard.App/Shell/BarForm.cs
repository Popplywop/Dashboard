using Dashboard.App.Web;
using Microsoft.Extensions.Logging;
using MinShell.Bar;
using MinShell.Core;

namespace Dashboard.App.Shell;

/// <summary>
/// A status bar: MinShell's native bar window (placement, AppBar, fullscreen hiding) filled with the bar page
/// (wwwroot/views/bar). The page renders the widgets; this class only handles what a page cannot do itself:
/// the native right-click menu and forwarding tray-icon clicks with physical screen coordinates.
/// </summary>
internal sealed class BarForm : BarWindow
{
    private readonly PageHost _page;
    private readonly ITrayHost? _tray;
    private readonly Func<ContextMenuStrip> _menu;
    private readonly ILogger _logger;

    public BarForm(BarMonitor monitor, BarConfig config, WebContext context, ITrayHost? tray, Func<ContextMenuStrip> menu)
        : base(monitor, config)
    {
        _tray = tray;
        _menu = menu;
        _logger = context.LoggerFactory.CreateLogger("Page.bar");
        var position = Uri.EscapeDataString(config.Position);
        var device = Uri.EscapeDataString(monitor.Device);
        _page = new PageHost(this, context, $"/views/bar/index.html?position={position}&monitor={device}", "bar");
        _page.MessageReceived += OnPageMessage;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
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
            _logger.LogError(ex, "Bar page failed to load on {Device}", Monitor.Device);
        }
    }

    private void OnPageMessage(PageMessage message)
    {
        switch (message.Type)
        {
            case "menu":
                _menu().Show(Cursor.Position);
                break;
            case "tray-click":
                TrayClick(message);
                break;
        }
    }

    /// <summary>{ key, button: left|right|middle, double, x, y } with x/y the icon centre in CSS pixels of the page.</summary>
    private void TrayClick(PageMessage message)
    {
        var key = message.GetString("key");
        var icon = key is null ? null : _tray?.Icons.FirstOrDefault(i => i.Key == key);
        if (icon is null)
        {
            Log.Debug("Bar", $"Tray click for unknown icon '{key}' ignored");
            return;
        }
        var button = message.GetString("button") switch
        {
            "right" => TrayMouseButton.Right,
            "middle" => TrayMouseButton.Middle,
            _ => TrayMouseButton.Left,
        };
        // The page is laid out in CSS pixels at the monitor's scale; the tray protocol wants physical pixels.
        var scale = DeviceDpi / 96.0;
        var origin = PointToScreen(Point.Empty);
        var x = origin.X + (int)Math.Round((message.GetNumber("x") ?? 0) * scale);
        var y = origin.Y + (int)Math.Round((message.GetNumber("y") ?? 0) * scale);
        Log.Info("Bar", $"[{Monitor.Device}] tray click {button}{(message.GetBool("double") ? " (double)" : "")} on '{icon.ProcessName}' at physical ({x},{y})");
        _tray!.SendClick(icon, button, message.GetBool("double"), x, y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _page.Dispose();
        base.Dispose(disposing);
    }
}
