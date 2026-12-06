using Dashboard.Core.Services;
using Dashboard.Core.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Dashboard.App.Web;

/// <summary>All /api/* routes in one place.</summary>
public static class Endpoints
{
    public static ApiRouter Build(IServiceProvider services)
    {
        var gitHub = services.GetRequiredService<GitHubService>();

        return new ApiRouter()
            .Map("GET", "prs", async req => await gitHub.GetPullRequestsAsync(req.CancellationToken))
            .Map("POST", "prs/refresh", async req => await gitHub.RefreshAsync(req.CancellationToken));
    }
}
