using Dashboard.App.Web;
using Dashboard.Core.Hosting;
using Dashboard.Core.Models;
using Dashboard.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using MinShell;
using MinShell.Bar;
using MinShell.Bar.Data;
using MinShell.Core;

namespace Dashboard.App.Shell;

/// <summary>
/// Never shown. Owns the shell (MinShell engine + bars + launcher), every dashboard ViewForm, the tray icon, the shared
/// WebView2 environment, layout persistence, and forwarding service events to the pages that subscribed to them.
/// Startup: shell core first (hotkeys and window management must work even if the web runtime fails), then the web
/// runtime, then bars and views. Closing this form is how the app exits; it always shuts the shell down.
/// </summary>
public sealed class MainForm : Form
{
    private const int DefaultWidth = 420;
    private const int DefaultHeight = 560;
    private const int WM_ENDSESSION = 0x0016;

    private readonly ShellHost _shell;
    private readonly WebContext _web;
    private readonly ViewRegistry _registry;
    private readonly GitHubService _gitHub;
    private readonly ILogger<MainForm> _logger;
    private readonly NativeMethods.Backdrop _backdrop;
    private readonly bool _shellEnabled;
    private readonly string? _configDir;
    private readonly string? _devToolsPortSetting;
    private readonly List<ViewDefinition> _views;
    private readonly Dictionary<string, ViewForm> _forms = new(StringComparer.OrdinalIgnoreCase);
    private readonly NotifyIcon _tray;
    private ContextMenuStrip? _barMenu;
    private ContextMenuStrip? _viewsMenu;
    private bool _started;

    public MainForm(
        ShellHost shell,
        WebContext web,
        ViewRegistry registry,
        GitHubService gitHub,
        IConfiguration configuration,
        ILogger<MainForm> logger)
    {
        _shell = shell;
        _web = web;
        _registry = registry;
        _gitHub = gitHub;
        _logger = logger;
        _backdrop = Enum.TryParse<NativeMethods.Backdrop>(configuration["Shell:Backdrop"], true, out var b)
            ? b : NativeMethods.Backdrop.Mica;
        _shellEnabled = configuration.GetValue("Shell:Enabled", true);
        _configDir = ConfigPaths.ResolveOverride(configuration["Shell:ConfigDir"]);
        _devToolsPortSetting = configuration["Shell:DevToolsPort"];
        _views = registry.Load();

        Text = "Dashboard";
        ShowInTaskbar = false;

        _tray = new NotifyIcon
        {
            Text = "Dashboard",
            Icon = SystemIcons.Application,
            ContextMenuStrip = BuildTrayMenu(),
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => BringViewsToFront();

        _gitHub.PullRequestsUpdated += OnPullRequestsUpdated;
        _gitHub.RefreshFailed += OnPullRequestsFailed;
        _shell.QuitRequested += Close;
    }

    // Stay hidden forever, but create the handle so BeginInvoke works and views can be owned.
    protected override void SetVisibleCore(bool value)
    {
        if (!_started)
        {
            _started = true;
            CreateHandle();
            base.SetVisibleCore(false);
            StartAsync();
            return;
        }
        base.SetVisibleCore(false);
    }

    private async void StartAsync()
    {
        RegisterViewCommands();
        _shell.Start(_shellEnabled, CreateLauncherWindow);
        WireShellPushes();

        try
        {
            CoreWebView2EnvironmentOptions? options = null;
            if (!BrowserArguments.TryParseDevToolsPort(_devToolsPortSetting, out var devToolsPort))
                _logger.LogError("Shell:DevToolsPort '{Value}' is not a port (1-65535); DevTools stays off", _devToolsPortSetting);
            else if (devToolsPort is { } port)
            {
                _logger.LogWarning("Remote debugging is open on 127.0.0.1:{Port} and exposes every page (for tests only)", port);
                options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = BrowserArguments.Build(port) };
            }
            _web.Environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: AppPaths.WebView2UserDataFolder(
                    _configDir, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                options: options);
        }
        catch (Exception ex)
        {
            // The shell keeps running (hotkeys, workspaces, IPC); only the pages are missing.
            _logger.LogCritical(ex, "WebView2 runtime unavailable; bars, launcher and views are disabled");
            MessageBox.Show($"The WebView2 runtime could not start, so the bar, launcher and views are unavailable:\n\n{ex.Message}",
                "Dashboard", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        _shell.StartBars(CreateBarWindow);
        try
        {
            foreach (var view in _views.Where(v => v.Visible))
                await ShowViewAsync(view);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Showing views failed");
        }
    }

    // ---- shell pages ---------------------------------------------------------------------------

    private BarWindow CreateBarWindow(BarMonitor monitor, BarConfig config)
        => new BarForm(monitor, config, _web, _shell.Tray,
            () => _barMenu ??= BuildBarMenu(),
            () => _viewsMenu ??= BuildViewsMenu());

    private LauncherForm? CreateLauncherWindow(MinShell.Launcher.LauncherService _)
        => _web.Environment is null ? null : new LauncherForm(_web, _shell.Config.Current.Launcher.Backdrop);

    /// <summary>Shell data -> pushes. Pages subscribe with on('bar.stats', ...) etc.</summary>
    private void WireShellPushes()
    {
        _shell.ConfigChanged += _ => _web.Hub.Publish("theme.changed", null);
        // The apps view lists what config.json names; it refetches rather than receiving the list, so the folder
        // scan only runs when a page actually wants it.
        _shell.ConfigChanged += _ => _web.Hub.Publish("apps.changed", null);
        // The rules view stays alive while hidden, so without this it would show (and could save back) the
        // rules as they were when it first loaded, losing edits made by remember-window or by hand.
        if (_shell.Rules is { } rules) rules.Changed += _ => _web.Hub.Publish("rules.changed", null);
        if (_shell.BarData is not { } data) return;
        data.StatsChanged += stats => _web.Hub.Publish("bar.stats", stats);
        data.WorkspacesChanged += list => _web.Hub.Publish("bar.workspaces", list);
        data.TitleChanged += title => _web.Hub.Publish("bar.title", title);
        data.TrayChanged += list => _web.Hub.Publish("bar.tray", list);
    }

    private ContextMenuStrip BuildBarMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer() };
        void Item(string text, string command)
            => menu.Items.Add(text, null, (_, _) => _shell.Commands.Execute(command, "bar-menu"));
        Item("Launcher", "launcher");
        var views = new ToolStripMenuItem("Views");
        views.DropDown = BuildViewsMenu();
        menu.Items.Add(views);
        menu.Items.Add(new ToolStripSeparator());
        Item("Open config", "open-config");
        Item("Open config folder", "open-config-folder");
        Item("Open log", "open-log");
        Item("Reload config", "reload-config");
        Item("Restore all windows", "emergency-restore");
        menu.Items.Add(new ToolStripSeparator());
        Item("Quit", "quit");
        return menu;
    }

    /// <summary>One checkable item per view, then show all / hide all. Opened by the bar's views widget.</summary>
    private ContextMenuStrip BuildViewsMenu()
    {
        // The window title lets the end-to-end tests find the open menu.
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), Text = "Dashboard views" };
        foreach (var view in _views)
        {
            var item = new ToolStripMenuItem(view.Title) { Tag = view };
            item.Click += (_, _) => ToggleView(view);
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Show all", null, (_, _) => _shell.Commands.Execute("views-show", "bar-menu"));
        menu.Items.Add("Hide all", null, (_, _) => _shell.Commands.Execute("views-hide", "bar-menu"));
        menu.Opening += (_, _) => CheckVisibleViews(menu.Items);
        return menu;
    }

    private static void CheckVisibleViews(ToolStripItemCollection items)
    {
        foreach (var item in items.OfType<ToolStripMenuItem>())
            if (item.Tag is ViewDefinition v)
                item.Checked = v.Visible;
    }

    // ---- views ---------------------------------------------------------------------------------

    private void RegisterViewCommands()
    {
        var c = _shell.Commands;
        c.Register("view", "view <id> — show or hide a dashboard view", args =>
            ToggleView(FindView(args)));
        c.Register("view-pin", "view-pin <id> — keep a dashboard view on top of every window, or stop", args =>
            TogglePin(FindView(args)));
        c.Register("views-show", "show every dashboard view", _ => ShowAllViews());
        c.Register("views-hide", "hide every dashboard view", _ => HideAllViews());
        c.Register("views-toggle", "hide the dashboard views if any is visible, else show them all", _ =>
        {
            if (_forms.Values.Any(f => f.Visible)) HideAllViews(); else ShowAllViews();
        });
    }

    private ViewDefinition FindView(string[] args)
        => _views.FirstOrDefault(v => args.Length > 0 && v.Id.Equals(args[0], StringComparison.OrdinalIgnoreCase))
           ?? throw new ArgumentException($"unknown view; known: {string.Join(", ", _views.Select(v => v.Id))}");

    /// <summary>A hidden view keeps the pin and is shown pinned next time.</summary>
    private void TogglePin(ViewDefinition view)
    {
        view.TopMost = !view.TopMost;
        if (_forms.TryGetValue(view.Id, out var form))
            form.ApplyTopMost();
        SaveLayout();
    }

    private async void ToggleView(ViewDefinition view)
    {
        if (view.Visible && _forms.ContainsKey(view.Id))
            HideView(view);
        else
        {
            await ShowViewAsync(view);
            SaveLayout();
        }
    }

    private async void ShowAllViews()
    {
        foreach (var view in _views)
            await ShowViewAsync(view);
        BringViewsToFront();
        SaveLayout();
    }

    private void HideAllViews()
    {
        foreach (var view in _views)
            HideView(view);
    }

    private async Task ShowViewAsync(ViewDefinition view)
    {
        view.Visible = true;
        if (_forms.TryGetValue(view.Id, out var existing))
        {
            existing.Show();
            existing.Activate();
            return;
        }
        if (_web.Environment is null)
            return;

        var form = new ViewForm(
            view,
            InitialBounds(view),
            _web,
            _backdrop,
            self => _forms.Values.Where(f => f != self && f.Visible).Select(f => f.Bounds))
        {
            Owner = this,
        };
        form.HideRequested += (_, _) => HideView(view);
        form.LayoutCommitted += (_, _) => SaveLayout();
        form.PinToggleRequested += (_, _) => TogglePin(view);
        _forms[view.Id] = form;

        form.Show();
        await form.InitializeAsync();
    }

    private void HideView(ViewDefinition view)
    {
        view.Visible = false;
        if (_forms.TryGetValue(view.Id, out var form))
            form.Hide();
        SaveLayout();
    }

    private Rectangle InitialBounds(ViewDefinition view)
    {
        if (view.Bounds is { Width: > 0, Height: > 0 } saved)
        {
            var rect = saved.ToRectangle();
            // Only restore if a reasonable part of it is still on some screen (monitors change).
            if (Screen.AllScreens.Any(s => Rectangle.Intersect(s.WorkingArea, rect) is { Width: >= 80, Height: >= 40 }))
                return rect;
        }

        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        var gap = LogicalToDeviceUnits(10);
        var width = LogicalToDeviceUnits(DefaultWidth);
        var height = Math.Min(LogicalToDeviceUnits(DefaultHeight), area.Height - 2 * gap);
        var index = _views.IndexOf(view);
        return new Rectangle(area.Left + gap + index * (width + gap), area.Top + gap, width, height);
    }

    private void BringViewsToFront()
    {
        foreach (var form in _forms.Values.Where(f => f.Visible))
            form.Activate();
    }

    private void SaveLayout()
    {
        foreach (var (id, form) in _forms)
        {
            var view = _views.First(v => v.Id == id);
            var bounds = form.WindowState == FormWindowState.Normal ? form.Bounds : form.RestoreBounds;
            view.Bounds = ViewBounds.From(bounds);
        }
        _registry.Save(_views);
    }

    // ---- push: service events -> subscribed pages ----------------------------------------------

    private void OnPullRequestsUpdated(object? sender, PullRequestFeed feed)
        => _web.Hub.Publish("prs.updated", feed);

    private void OnPullRequestsFailed(object? sender, string message)
        => _web.Hub.Publish("prs.failed", message);

    // ---- tray ----------------------------------------------------------------------------------

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripLabel("Views") { Enabled = false });
        foreach (var view in _views)
        {
            var item = new ToolStripMenuItem(view.Title) { Tag = view };
            item.Click += (_, _) => ToggleView(view);
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open config", null, (_, _) => _shell.Commands.Execute("open-config", "tray"));
        menu.Items.Add("Restore all windows", null, (_, _) => _shell.Commands.Execute("emergency-restore", "tray"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Close());

        // Reflect current visibility each time the menu opens.
        menu.Opening += (_, _) => CheckVisibleViews(menu.Items);
        return menu;
    }

    // ---- shutdown ------------------------------------------------------------------------------

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_ENDSESSION && m.WParam != IntPtr.Zero)
            _shell.OnSessionEnding("WM_ENDSESSION");
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveLayout();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _gitHub.PullRequestsUpdated -= OnPullRequestsUpdated;
        _gitHub.RefreshFailed -= OnPullRequestsFailed;
        _shell.QuitRequested -= Close;
        // Restores hidden windows, the Windows taskbar and the work area before anything else goes away.
        _shell.Shutdown();
        _tray.Visible = false;
        _tray.Dispose();
        _barMenu?.Dispose();
        _viewsMenu?.Dispose();
        base.OnFormClosed(e);
    }
}
