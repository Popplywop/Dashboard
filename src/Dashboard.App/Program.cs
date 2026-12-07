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

        var shell = new ShellHost();
        if (!shell.AcquireSingleInstance())
            return 2;
        shell.HookCrashHandlers();

        // After the single-instance check so two starting instances cannot race on the copy, and before anything
        // reads the config folder (ConfigService.Load, StaticFiles).
        ConfigPaths.MigrateLegacy(ConfigPaths.LegacyDirectory, ConfigPaths.DefaultDirectory);

        // The shell's UI thread is this one; hooks and windows are created here and events marshal back to it.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        UiThread.Initialize();

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);
        builder.Logging.AddProvider(new ShellLogProvider()); // one log file for shell and dashboard

        var gitHubOptions = builder.Configuration.GetSection("GitHub").Get<GitHubOptions>() ?? new GitHubOptions();
        builder.Services.AddSingleton(gitHubOptions);
        builder.Services.AddSingleton(TimeProvider.System);
        if (gitHubOptions.UseFakeData)
            builder.Services.AddSingleton<IPullRequestSource, FakePullRequestSource>();
        else
            builder.Services.AddSingleton<IPullRequestSource, GhCliPullRequestSource>();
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
}
