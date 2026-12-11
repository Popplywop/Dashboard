using Dashboard.App.Web;
using Microsoft.Extensions.Logging;
using MinShell.Bar;
using MinShell.Core;
using MinShell.Interop;

namespace Dashboard.App.Shell;

/// <summary>
/// A status bar: MinShell's native bar window (placement, AppBar, fullscreen hiding) filled with the bar page
/// (wwwroot/views/bar). The page renders the widgets; this class only handles what a page cannot do itself:
/// the native right-click and views menus and forwarding tray-icon clicks with physical screen coordinates.
/// </summary>
internal sealed class BarForm : BarWindow
{
    private readonly PageHost _page;
    private readonly ITrayHost? _tray;
    private readonly Func<ContextMenuStrip> _menu;
    private readonly Func<ContextMenuStrip> _viewsMenu;
    private readonly ILogger _logger;

    public BarForm(BarMonitor monitor, BarConfig config, WebContext context, ITrayHost? tray, Func<ContextMenuStrip> menu,
        Func<ContextMenuStrip> viewsMenu)
        : base(monitor, config)
    {
        _tray = tray;
        _menu = menu;
        _viewsMenu = viewsMenu;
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
                ShowMenu(_menu(), Cursor.Position, ToolStripDropDownDirection.Default);
                break;
            case "tray-click":
                TrayClick(message);
                break;
            case "views-menu":
                ShowViewsMenu(message);
                break;
        }
    }

    /// <summary>{ x, y }: the views widget's edge facing the screen, in CSS pixels of the page.</summary>
    private void ShowViewsMenu(PageMessage message)
    {
        var at = ToScreen(message.GetNumber("x") ?? 0, message.GetNumber("y") ?? 0);
        // Open away from the screen edge the bar sits on.
        var direction = Config.Position.Equals("bottom", StringComparison.OrdinalIgnoreCase)
            ? ToolStripDropDownDirection.AboveRight
            : ToolStripDropDownDirection.BelowRight;
        ShowMenu(_viewsMenu(), at, direction);
    }

    /// <summary>
    /// The bar never takes activation, so a menu shown from it would get no keyboard input (Escape, arrows) until
    /// clicked. Making the menu itself foreground gives it the keys; it still closes when focus moves elsewhere.
    /// </summary>
    private static void ShowMenu(ContextMenuStrip menu, Point at, ToolStripDropDownDirection direction)
    {
        menu.Show(at, direction);
        Native.ForceForeground(menu.Handle);
    }

    /// <summary>The page is laid out in CSS pixels at the monitor's scale; screen coordinates are physical pixels.</summary>
    private Point ToScreen(double x, double y)
    {
        var scale = DeviceDpi / 96.0;
        var origin = PointToScreen(Point.Empty);
        return new Point(origin.X + (int)Math.Round(x * scale), origin.Y + (int)Math.Round(y * scale));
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
        // The tray protocol wants physical pixels.
        var at = ToScreen(message.GetNumber("x") ?? 0, message.GetNumber("y") ?? 0);
        var (x, y) = (at.X, at.Y);
        Log.Info("Bar", $"[{Monitor.Device}] tray click {button}{(message.GetBool("double") ? " (double)" : "")} on '{icon.ProcessName}' at physical ({x},{y})");
        _tray!.SendClick(icon, button, message.GetBool("double"), x, y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _page.Dispose();
        base.Dispose(disposing);
    }
}
