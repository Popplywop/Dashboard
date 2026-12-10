using Dashboard.App.Services;
using Dashboard.App.Shell;
using Dashboard.App.Web;
using Dashboard.Core.Services;
using Dashboard.Core.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MinShell;
using MinShell.Core;

namespace Dashboard.App;

static class Program
{
    /// <summary>
    /// Dashboard.App.exe                 start (dashboard views + the MinShell shell: bar, launcher, workspaces, hotkeys)
    /// Dashboard.App.exe --cmd "..."     send a command to the running instance, print the reply
    /// Dashboard.App.exe --restore       recover hidden windows / taskbar / work area after a crash, then exit
    /// Dashboard.App.exe --Shell:Enabled=false   dashboard views only
    /// Dashboard.App.exe --Shell:ConfigDir=PATH  use PATH instead of %USERPROFILE%\.dashboard (config, rules, www, views.json,
    ///                                           WebView2 profile; no legacy migration). Logs, recovery files, pipe and mutex stay global.
    /// Dashboard.App.exe --Shell:DevToolsPort=N  open the WebView2 remote debugging port N on 127.0.0.1 (tests only)
    /// </summary>
    [STAThread]
    static int Main(string[] args)
    {
        Log.Init();
        if (ShellHost.RunClientMode(args) is int exitCode)
        {
            Log.Flush();
            return exitCode;
        }

        // Applies <ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode> from the csproj.
        ApplicationConfiguration.Initialize();

        // Creating the builder starts nothing; it is needed this early only to read Shell:ConfigDir, because the
        // shell's ConfigService is fixed at construction.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        });
        var configDir = ConfigPaths.ResolveOverride(builder.Configuration["Shell:ConfigDir"]);

        var shell = new ShellHost(configDir);
        if (!shell.AcquireSingleInstance())
            return 2;
        shell.HookCrashHandlers();

        // After the single-instance check so two starting instances cannot race on the copy, and before anything
        // reads the config folder (ConfigService.Load, StaticFiles). Never with an override: it must not read the
        // user's real profile.
        if (configDir is null)
            ConfigPaths.MigrateLegacy(ConfigPaths.LegacyDirectory, ConfigPaths.DefaultDirectory);
        else
            Log.Info("App", $"Config directory override: {configDir} (legacy migration skipped)");

        // The shell's UI thread is this one; hooks and windows are created here and events marshal back to it.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        UiThread.Initialize();

        builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);
        builder.Logging.AddProvider(new ShellLogProvider()); // one log file for shell and dashboard

        // The github section of config.json, read on every use so edits apply without a restart.
        var gitHubSettings = new GitHubSettings(() => GitHubOptionsOf(shell.Config.Current.Github));
        shell.ConfigChanged += _ => gitHubSettings.NotifyChanged();
        builder.Services.AddSingleton(gitHubSettings);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<GhCliPullRequestSource>();
        builder.Services.AddSingleton<FakePullRequestSource>();
        builder.Services.AddSingleton<IPullRequestSource, SwitchingPullRequestSource>();
        builder.Services.AddSingleton<GitHubService>();
        builder.Services.AddHostedService<PrRefreshWorker>();

        builder.Services.AddSingleton(shell);
        builder.Services.AddSingleton<StaticFiles>();
        builder.Services.AddSingleton<ApiRouter>(Endpoints.Build);
        builder.Services.AddSingleton<PushHub>();
        builder.Services.AddSingleton<WebContext>();
        builder.Services.AddSingleton<ViewRegistry>();
        builder.Services.AddSingleton<MainForm>();

        using var host = builder.Build();
        host.Start();
        try
        {
            Application.Run(host.Services.GetRequiredService<MainForm>());
        }
        finally
        {
            // Normally already done by MainForm.OnFormClosed; idempotent.
            shell.Shutdown();
            host.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Log.Info("App", "Exit");
            Log.Flush();
        }
        return 0;
    }

    private static GitHubOptions GitHubOptionsOf(GitHubConfig c) => new()
    {
        Orgs = [.. c.Orgs],
        IncludeTeamRequests = c.IncludeTeamRequests,
        UseFakeData = c.UseFakeData,
        Limit = c.Limit,
        RefreshSeconds = c.RefreshSeconds,
    };
}
