using Dashboard.Core.Web;
using MinShell;
using MinShell.Apps;

namespace Dashboard.App.Web;

/// <summary>/api/apps for the apps view. Handlers run on the UI thread (PageHost awaits the router there).</summary>
public static class AppsEndpoints
{
    public sealed record AppItem(string Id, string Name, string Path, string? Args, bool Admin, string Icon);
    public sealed record LaunchRequest(string Id);

    public static ApiRouter MapApps(this ApiRouter router, ShellHost shell)
    {
        return router
            .Map("GET", "apps", _ => Result(List(Apps(shell))))
            .Map("POST", "apps/launch", async req =>
            {
                var body = await req.ReadJsonAsync<LaunchRequest>();
                if (string.IsNullOrWhiteSpace(body.Id))
                    throw new ApiException(400, "id required");
                AppLaunchOutcome outcome;
                try
                {
                    outcome = Apps(shell).Launch(body.Id);
                }
                catch (Exception ex)
                {
                    throw new ApiException(500, $"Could not start the program: {ex.Message}");
                }
                if (outcome == AppLaunchOutcome.NotFound)
                    throw new ApiException(404, "no such app; it may have been removed from config.json");
                return new { outcome = outcome.ToString().ToLowerInvariant() };
            })
            .Map("GET", "apps/icon", req =>
            {
                var id = req.Query("id") ?? throw new ApiException(400, "id required");
                var png = Apps(shell).GetIcon(id) ?? throw new ApiException(404, "no icon");
                return Result(ApiResponse.Bytes(png, "image/png"));
            });
    }

    private static List<AppItem> List(AppsService apps)
        => apps.List().Select(e => new AppItem(
            e.Id, e.Name, e.Path, e.Args, e.Admin, "/api/apps/icon?id=" + Uri.EscapeDataString(e.Id))).ToList();

    private static AppsService Apps(ShellHost shell)
        => shell.Apps ?? throw new ApiException(503, "the shell failed to start");

    private static Task<object?> Result(object? value) => Task.FromResult(value);
}
