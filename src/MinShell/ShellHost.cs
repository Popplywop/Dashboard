using System.Diagnostics;
using MinShell.Apps;
using MinShell.Bar;
using MinShell.Bar.Data;
using MinShell.Core;
using MinShell.Hotkeys;
using MinShell.Interop;
using MinShell.Launcher;
using MinShell.Rules;
using MinShell.Shell;
using MinShell.WindowManagement;
using MinShell.Workspaces;

namespace MinShell;

/// <summary>
/// The shell engine's composition root (was MinShell's App.xaml.cs). Startup order matters:
///   log -> single instance -> config -> environment -> recover orphans
///   -> tracker -> workspaces -> commands -> tray -> taskbar hide -> launcher -> hotkeys -> ipc   (<see cref="Start"/>)
///   -> bars                                                                                     (<see cref="StartBars"/>, once the web runtime is up)
/// Shutdown runs in reverse and ALWAYS restores hidden windows, the Windows taskbar and the work area.
/// All members are UI thread only unless stated.
/// </summary>
public sealed class ShellHost
{
    private Mutex? _instanceMutex;
    private WindowTracker? _tracker;
    private WorkspaceManager? _workspaces;
    private HotkeyService? _hotkeys;
    private TrayHost? _tray;
    private TaskbarHider? _taskbarHider;
    private BarManager? _bars;
    private BarDataService? _barData;
    private LauncherService? _launcher;
    private IpcServer? _ipc;
    private bool _shutdownDone, _started;

    public CommandRegistry Commands { get; } = new();
    public ConfigService Config { get; }

    /// <param name="configDirectory">Overrides %USERPROFILE%\.dashboard (--Shell:ConfigDir); null for the default.</param>
    public ShellHost(string? configDirectory = null) => Config = new ConfigService(configDirectory);

    /// <summary>False when the shell is disabled (Shell:Enabled=false): only commands and IPC run.</summary>
    public bool ShellEnabled { get; private set; }

    /// <summary>rules.json; null until the shell started (and when it is disabled).</summary>
    public RulesStore? Rules { get; private set; }

    /// <summary>Managed windows for the rules page. UI thread only; empty when the shell is not running.</summary>
    public IReadOnlyList<ManagedWindowDto> GetManagedWindows()
    {
        if (_tracker == null || _workspaces == null) return [];
        var monitors = WindowGeometry.GetMonitors();
        var bounds = monitors.Select(m => m.Bounds).ToList();
        return _tracker.ManagedWindows.Select(w =>
        {
            var here = WindowGeometry.MonitorOf(w);
            var monitor = here == null ? null : MonitorOrder.PositionOf(monitors.FindIndex(m => m.Handle == here.Handle), bounds);
            return new ManagedWindowDto($"0x{w.ToInt64():X}", _tracker.GetProcessName(w), Native.GetWindowClass(w), _tracker.GetTitle(w),
                _workspaces.WorkspaceOf(w) + 1, monitor, _workspaces.IsSticky(w));
        }).ToList();
    }

    public BarDataService? BarData => _barData;
    public LauncherService? Launcher => _launcher;
    /// <summary>The apps view's programs. Set by <see cref="Start"/> even when the shell is disabled.</summary>
    public AppsService? Apps { get; private set; }
    public ITrayHost? Tray => _tray;

    /// <summary>The "quit" command ran. The host app should close its main window (which calls <see cref="Shutdown"/>).</summary>
    public event Action? QuitRequested;

    /// <summary>Config was reloaded (raised on the UI thread after the shell applied it).</summary>
    public event Action<ShellConfig>? ConfigChanged;

    // ---------------------------------------------------------------- client modes

    /// <summary>
    /// Handles the no-UI command lines (--cmd, --restore) before anything else starts. Returns the exit code, or null
    /// when the app should start normally. Call after <see cref="Log.Init"/>.
    /// </summary>
    public static int? RunClientMode(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--cmd")
        {
            Native.AttachConsole(-1);
            var cmd = string.Join(' ', args.Skip(1));
            var resp = IpcServer.Send(cmd);
            Console.WriteLine(resp ?? "MinShell is not running");
            Log.Info("App", $"--cmd '{cmd}' -> {resp ?? "<no instance>"}");
            return resp == null ? 1 : 0;
        }
        if (args.Contains("--restore"))
        {
            Log.Info("App", "--restore: recovering orphaned hidden windows and taskbar");
            WorkspaceManager.RecoverOrphanedWindows();
            TaskbarHider.ForceShow();
            BarManager.RecoverWorkAreas();
            return 0;
        }
        return null;
    }

    /// <summary>False when another instance already runs for this user.</summary>
    public bool AcquireSingleInstance()
    {
        _instanceMutex = new Mutex(true, $"MinShell.Instance.{Environment.UserName}", out var isNew);
        if (!isNew) Log.Warn("App", "Another instance is already running; exiting");
        return isNew;
    }

    // ---------------------------------------------------------------- startup

    /// <summary>Starts everything except the bars. Never throws: on failure it tears down and leaves the desktop usable.</summary>
    /// <param name="enableShell">False: run commands and IPC only (no hotkeys, workspaces, taskbar hiding or bars).</param>
    /// <param name="launcherWindow">Creates the launcher window on first use (may return null until the web runtime is ready).</param>
    public void Start(bool enableShell, Func<LauncherService, ILauncherWindow?> launcherWindow)
    {
        if (_started) return;
        _started = true;
        ShellEnabled = enableShell;
        try
        {
            using var _ = new LogTimer("App", "Shell startup");
            var cfg = Config.Load();
            RegisterBuiltinCommands();
            Apps = new AppsService(Config);

            if (!enableShell)
            {
                Log.Info("App", "Shell disabled (Shell:Enabled=false): no hotkeys, workspaces, bars or taskbar changes");
                StartIpc();
                return;
            }

            Log.Info("App", $"Environment: explorer shell running = {ShellEnvironment.IsExplorerShellRunning()}, " +
                            $"registered shell = '{ShellEnvironment.GetRegisteredShell()}'");

            // Windows hidden by a previous (crashed) run come back first.
            WorkspaceManager.RecoverOrphanedWindows();
            BarManager.RecoverWorkAreas();

            ShellEnvironment.AttachCommands(Commands);
            // Running as THE shell (explorer.exe not running): we own desktop, startup apps, shell hooks.
            if (!ShellEnvironment.IsExplorerShellRunning())
                ShellEnvironment.InitializeAsShell(Config);

            // Before the tracker: it consults the rules (ignore) while scanning the initial windows.
            Rules = new RulesStore(Config.RulesPath);
            Rules.Load();
            Rules.Watch();

            _tracker = new WindowTracker(Config, Rules);
            _tracker.Start();

            _workspaces = new WorkspaceManager(_tracker, Config, Rules);
            _workspaces.Start();
            WindowCommands.Register(Commands, _tracker, _workspaces, Config);
            RuleCommands.Register(Commands, _tracker, _workspaces, Rules);

            _tray = new TrayHost();
            if (!ShellEnvironment.IsExplorerShellRunning())
                _tray.Start();
            else
                Log.Info("App", "Explorer owns the notification area; tray host not started (bar will show no tray icons)");

            if (ShellEnvironment.IsExplorerShellRunning() && cfg.General.HideWindowsTaskbar)
            {
                _taskbarHider = new TaskbarHider();
                _taskbarHider.Hide();
            }

            _launcher = new LauncherService(Commands, Config, launcherWindow);

            _barData = new BarDataService(Config, _tracker, _workspaces, _tray, Commands);
            _barData.Start();

            _hotkeys = new HotkeyService(Commands);
            _hotkeys.Apply(cfg.Keybinds);
            _hotkeys.Start();

            StartIpc();

            foreach (var c in cfg.General.StartupCommands)
                Commands.Execute(c, "startup");

            Log.Info("App", "Shell core is up");
        }
        catch (Exception ex)
        {
            Log.Error("App", "Fatal error during shell startup; tearing the shell down", ex);
            Shutdown();
        }
    }

    /// <summary>Creates the bars (needs the web runtime). Safe to call when the shell is disabled.</summary>
    public void StartBars(Func<BarMonitor, BarConfig, BarWindow> createWindow)
    {
        if (!ShellEnabled || _shutdownDone || _tracker == null || _bars != null) return;
        Log.Guard("App", "start bars", () =>
        {
            _bars = new BarManager(Config, _tracker, createWindow);
            _bars.Start();
            _launcher?.Prewarm();
            Log.Info("App", "MinShell is up");
        });
    }

    private void StartIpc()
    {
        Config.Changed += newCfg => UiThread.Post(() => Log.Guard("App", "apply reloaded config", () =>
        {
            _hotkeys?.Apply(newCfg.Keybinds);
            _bars?.ApplyConfig(newCfg);
            ConfigChanged?.Invoke(newCfg);
        }));
        Config.Watch();

        _ipc = new IpcServer(Commands);
        _ipc.Start();
    }

    private void RegisterBuiltinCommands()
    {
        var c = Commands;
        c.Register("exec", "exec <program> [args...] — start a process", args =>
        {
            if (args.Length == 0) return;
            var psi = new ProcessStartInfo(args[0], string.Join(' ', args.Skip(1))) { UseShellExecute = true };
            Process.Start(psi);
        });
        c.Register("terminal", "open the configured terminal", _ =>
            Process.Start(new ProcessStartInfo(Config.Current.General.Terminal) { UseShellExecute = true }));
        c.Register("explorer", "explorer [path] — open the file manager", args =>
            Process.Start(new ProcessStartInfo(Config.Current.General.FileManager,
                args.Length > 0 ? $"\"{string.Join(' ', args)}\"" : "") { UseShellExecute = true }));
        c.Register("reload-config", "reload config.json", _ => Config.Reload());
        c.Register("open-config", "open config.json in the default editor", _ =>
            Process.Start(new ProcessStartInfo(Config.ConfigPath) { UseShellExecute = true }));
        c.Register("open-config-folder", "open the config folder (config.json and the www override folder)", _ =>
            Process.Start(new ProcessStartInfo(Config.ConfigDirectory) { UseShellExecute = true }));
        c.Register("open-log", "open today's log file", _ =>
            Process.Start(new ProcessStartInfo(Log.LogFilePath) { UseShellExecute = true }));
        c.Register("emergency-restore", "show every hidden window and the Windows taskbar", _ =>
        {
            _workspaces?.RestoreAllWindows();
            TaskbarHider.ForceShow();
        });
        // Deferred: the command may come in over IPC while the caller waits for "ok".
        c.Register("quit", "exit (restores all windows)", _ => UiThread.Post(() => QuitRequested?.Invoke()));
    }

    // ---------------------------------------------------------------- crash handling

    /// <summary>Call once, before <see cref="Application.Run(Form)"/>.</summary>
    public void HookCrashHandlers()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            // UI-thread exceptions are logged and swallowed: a shell must not die from one bad page or handler.
            Log.Error("Crash", "UI thread exception (swallowed)", e.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error("Crash", $"Unhandled exception (terminating={e.IsTerminating})", e.ExceptionObject as Exception);
            if (e.IsTerminating)
            {
                // Most important first, and without touching UI objects (we may be on a non-UI thread): windows, taskbar, work area.
                EmergencyRestore("fatal unhandled exception");
                Shutdown();
                if (ShellEnabled) ShellEnvironment.HandleFatalCrash();
            }
        };
        // Last resort for exits that bypass Shutdown (Environment.Exit, runtime failure fast-fail paths that still run this).
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (!_shutdownDone) EmergencyRestore("process exit without orderly shutdown");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Crash", "Unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    /// <summary>UI-independent minimum that leaves the desktop usable. Each step is guarded so one failure cannot skip the next.</summary>
    private void EmergencyRestore(string why)
    {
        Log.Warn("App", $"Emergency restore ({why})");
        Log.Guard("App", "emergency: show hidden windows", () => _workspaces?.RestoreAllWindows());
        Log.Guard("App", "emergency: show taskbar", () => _taskbarHider?.Show());
        Log.Guard("App", "emergency: restore work areas", () => _bars?.EmergencyRestoreWorkAreas());
        Log.Flush();
    }

    // ---------------------------------------------------------------- shutdown

    /// <summary>Idempotent teardown that leaves the desktop usable no matter what state we're in.</summary>
    public void Shutdown()
    {
        if (_shutdownDone) return;
        _shutdownDone = true;
        if (!_started) return;
        Log.Info("App", "Shutting down");
        Log.Guard("App", "stop ipc", () => _ipc?.Dispose());
        Log.Guard("App", "stop hotkeys", () => _hotkeys?.Stop());
        Log.Guard("App", "stop bars", () => _bars?.Stop());
        Log.Guard("App", "stop bar data", () => _barData?.Dispose());
        Log.Guard("App", "stop launcher", () => _launcher?.Dispose());
        Log.Guard("App", "restore windows", () => _workspaces?.RestoreAllWindows());
        Log.Guard("App", "stop workspaces", () => _workspaces?.Stop());
        Log.Guard("App", "stop tracker", () => _tracker?.Stop());
        Log.Guard("App", "stop tray", () => _tray?.Stop());
        Log.Guard("App", "show taskbar", () => _taskbarHider?.Show());
        Log.Guard("App", "dispose rules", () => Rules?.Dispose());
        Log.Guard("App", "dispose config", () => Config.Dispose());
        Log.Info("App", "Shutdown complete");
        Log.Flush();
    }

    /// <summary>Windows is ending the session.</summary>
    public void OnSessionEnding(string reason)
    {
        Log.Info("App", $"Session ending ({reason})");
        Shutdown();
    }
}
