using Dashboard.App.Services;
using Dashboard.App.Shell;
using Dashboard.App.Web;
using Dashboard.Core.Services;
using Dashboard.Core.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Dashboard.App;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Applies <ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode> from the csproj.
        ApplicationConfiguration.Initialize();

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);

        var gitHubOptions = builder.Configuration.GetSection("GitHub").Get<GitHubOptions>() ?? new GitHubOptions();
        builder.Services.AddSingleton(gitHubOptions);
        builder.Services.AddSingleton(TimeProvider.System);
        if (gitHubOptions.UseFakeData)
            builder.Services.AddSingleton<IPullRequestSource, FakePullRequestSource>();
        else
            builder.Services.AddSingleton<IPullRequestSource, GhCliPullRequestSource>();
        builder.Services.AddSingleton<GitHubService>();
        builder.Services.AddHostedService<PrRefreshWorker>();

        builder.Services.AddSingleton<StaticFiles>();
        builder.Services.AddSingleton<ApiRouter>(Endpoints.Build);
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
            host.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
    }
}
