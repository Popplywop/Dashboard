using System.Text;
using Dashboard.Core.Web;
using MinShell;
using MinShell.Core;
using MinShell.Launcher;

namespace Dashboard.App.Web;

/// <summary>/api/* routes for the shell pages (bar, launcher) and for any page that wants to run shell commands.</summary>
public static class ShellEndpoints
{
    public sealed record CommandRequest(string Command);
    public sealed record LaunchRequest(int Index, string? Text, bool OpenFolder);

    public sealed record BarPageConfig(
        IReadOnlyList<string> Left,
        IReadOnlyList<string> Center,
        IReadOnlyList<string> Right,
        string Position,
        bool HideEmptyWorkspaces,
        bool ShellRunning);

    public sealed record LauncherItem(int Index, string Name, string Subtitle, string Kind, string? Icon);

    public static ApiRouter MapShell(this ApiRouter router, ShellHost shell)
    {
        return router
            // Theme variables generated from config.json; pages link it next to /shared/theme.css.
            .Map("GET", "theme.css", _ => Result(ApiResponse.Bytes(
                Encoding.UTF8.GetBytes(ThemeCss.Build(shell.Config.Current)), "text/css; charset=utf-8")))

            // Any page can run shell commands ("workspace 2", "launcher", "view prs", ...).
            .Map("GET", "commands", _ => Result(shell.Commands.List().Select(c => new { c.Name, c.Help }).ToList()))
            .Map("POST", "commands", async req =>
            {
                var body = await req.ReadJsonAsync<CommandRequest>();
                if (string.IsNullOrWhiteSpace(body.Command))
                    throw new ApiException(400, "command required");
                var result = shell.Commands.Execute(body.Command, "page");
                return new { result };
            })

            // Bar: initial state; updates arrive as pushes (bar.stats, bar.workspaces, bar.title, bar.tray).
            .Map("GET", "bar/state", _ =>
            {
                var bar = shell.Config.Current.Bar;
                var data = shell.BarData;
                return Result(new
                {
                    config = new BarPageConfig(bar.Left, bar.Center, bar.Right, bar.Position, bar.HideEmptyWorkspaces, data is not null),
                    stats = data?.Stats,
                    workspaces = data?.Workspaces ?? [],
                    title = data?.Title,
                    tray = data?.Tray ?? [],
                });
            })
            .Map("GET", "tray/icon", req =>
            {
                var key = req.Query("key") ?? throw new ApiException(400, "key required");
                var png = shell.BarData?.GetTrayIcon(key) ?? throw new ApiException(404, "no such tray icon");
                return Result(ApiResponse.Bytes(png, "image/png"));
            })

            // Launcher
            .Map("GET", "launcher/query", req =>
            {
                var launcher = Launcher(shell);
                var items = launcher.Query(req.Query("q") ?? "");
                return Result(items.Select((item, i) => new LauncherItem(
                    i, item.Name, item.Subtitle, item.Kind.ToString().ToLowerInvariant(),
                    item.HasIcon ? "/api/launcher/icon?path=" + Uri.EscapeDataString(item.Path!) : null)).ToList());
            })
            .Map("POST", "launcher/launch", async req =>
            {
                var body = await req.ReadJsonAsync<LaunchRequest>();
                if (!Launcher(shell).LaunchResult(body.Index, body.Text ?? "", body.OpenFolder))
                    throw new ApiException(409, "result list changed; query again");
                return null;
            })
            .Map("GET", "launcher/icon", req =>
            {
                var path = req.Query("path") ?? throw new ApiException(400, "path required");
                var png = Launcher(shell).GetIcon(path) ?? throw new ApiException(404, "no icon");
                return Result(ApiResponse.Bytes(png, "image/png"));
            });
    }

    private static LauncherService Launcher(ShellHost shell)
        => shell.Launcher ?? throw new ApiException(404, "the shell is disabled (Shell:Enabled=false)");

    private static Task<object?> Result(object? value) => Task.FromResult(value);
}
