using Dashboard.App.Web;
using Dashboard.Core.Models;
using Dashboard.Core.Services;
using Dashboard.Core.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;

namespace Dashboard.App.Shell;

/// <summary>
/// Never shown. Owns every ViewForm, the tray icon (show/hide views, exit), the shared WebView2
/// environment, layout persistence, and forwarding service events to subscribed views.
/// </summary>
public sealed class MainForm : Form
{
    private const int DefaultWidth = 420;
    private const int DefaultHeight = 560;

    private readonly ViewRegistry _registry;
    private readonly GitHubService _gitHub;
    private readonly ApiRouter _router;
    private readonly StaticFiles _files;
    private readonly ILogger<MainForm> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly NativeMethods.Backdrop _backdrop;
    private readonly List<ViewDefinition> _views;
    private readonly Dictionary<string, ViewForm> _forms = new(StringComparer.OrdinalIgnoreCase);
    private readonly NotifyIcon _tray;
    private CoreWebView2Environment? _environment;
    private bool _started;

    public MainForm(
        ViewRegistry registry,
        GitHubService gitHub,
        ApiRouter router,
        StaticFiles files,
        IConfiguration configuration,
        ILoggerFactory loggerFactory)
    {
        _registry = registry;
        _gitHub = gitHub;
        _router = router;
        _files = files;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<MainForm>();
        _backdrop = Enum.TryParse<NativeMethods.Backdrop>(configuration["Shell:Backdrop"], true, out var b)
            ? b : NativeMethods.Backdrop.Mica;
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
        try
        {
            // One environment (one user data folder, one browser process) shared by every view.
            _environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: Path.Combine(ViewRegistry.DataFolder, "WebView2"));

            foreach (var view in _views.Where(v => v.Visible))
                await ShowViewAsync(view);
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "Startup failed");
            MessageBox.Show($"Dashboard failed to start:\n\n{ex.Message}", "Dashboard",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    // ---- views ---------------------------------------------------------------------------------

    private async Task ShowViewAsync(ViewDefinition view)
    {
        view.Visible = true;
        if (_forms.TryGetValue(view.Id, out var existing))
        {
            existing.Show();
            existing.Activate();
            return;
        }
        if (_environment is null)
            return;

        var form = new ViewForm(
            view,
            InitialBounds(view),
            _environment,
            _router,
            _files,
            _loggerFactory.CreateLogger($"View.{view.Id}"),
            _backdrop,
            self => _forms.Values.Where(f => f != self && f.Visible).Select(f => f.Bounds))
        {
            Owner = this,
        };
        form.HideRequested += (_, _) => HideView(view);
        form.LayoutCommitted += (_, _) => SaveLayout();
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

    // ---- push: service events -> subscribed views (UI thread only) ----------------------------

    private void OnPullRequestsUpdated(object? sender, IReadOnlyList<PullRequest> prs)
        => Broadcast("prs.updated", prs);

    private void Broadcast(string topic, object? data)
    {
        if (IsDisposed || !IsHandleCreated)
            return;
        BeginInvoke(() =>
        {
            foreach (var form in _forms.Values)
                if (form.Visible && form.IsSubscribed(topic))
                    form.Push(topic, data);
        });
    }

    // ---- tray ----------------------------------------------------------------------------------

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripLabel("Views") { Enabled = false });
        foreach (var view in _views)
        {
            var item = new ToolStripMenuItem(view.Title) { Tag = view };
            item.Click += async (_, _) =>
            {
                if (view.Visible && _forms.ContainsKey(view.Id))
                    HideView(view);
                else
                {
                    await ShowViewAsync(view);
                    SaveLayout();
                }
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Close());

        // Reflect current visibility each time the menu opens.
        menu.Opening += (_, _) =>
        {
            foreach (var item in menu.Items.OfType<ToolStripMenuItem>())
                if (item.Tag is ViewDefinition v)
                    item.Checked = v.Visible;
        };
        return menu;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveLayout();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _gitHub.PullRequestsUpdated -= OnPullRequestsUpdated;
        _tray.Visible = false;
        _tray.Dispose();
        base.OnFormClosed(e);
    }
}
