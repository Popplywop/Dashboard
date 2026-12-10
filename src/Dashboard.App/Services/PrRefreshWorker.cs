using Dashboard.Core.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dashboard.App.Services;

/// <summary>
/// Refreshes PRs every github.refreshSeconds, and at once when config.json changes (new orgs, fake data toggled).
/// GitHubService raises PullRequestsUpdated; MainForm pushes "prs.updated".
/// </summary>
public sealed class PrRefreshWorker(GitHubService gitHub, GitHubSettings settings, ILogger<PrRefreshWorker> logger)
    : BackgroundService
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settings.Changed += Wake;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // Re-read each round: the interval is hot-reloaded too.
                var interval = TimeSpan.FromSeconds(Math.Max(5, settings.Current.RefreshSeconds));
                await _wake.WaitAsync(interval, stoppingToken);
                try
                {
                    await gitHub.RefreshAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "PR refresh failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
        finally
        {
            settings.Changed -= Wake;
        }
    }

    private void Wake()
    {
        // At most one pending wake: a burst of config saves still means one refresh.
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }
}
