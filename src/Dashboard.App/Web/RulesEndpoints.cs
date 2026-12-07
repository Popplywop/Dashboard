using System.Text;
using Dashboard.Core.Web;
using MinShell;
using MinShell.Rules;

namespace Dashboard.App.Web;

/// <summary>/api/rules and /api/windows for the rules view. Handlers run on the UI thread (PageHost awaits the router there).</summary>
public static class RulesEndpoints
{
    public static ApiRouter MapRules(this ApiRouter router, ShellHost shell)
    {
        return router
            .Map("GET", "rules", _ => Result(Respond(RulesApi.Get(Store(shell)))))
            .Map("PUT", "rules", req =>
            {
                var store = Store(shell);
                // Raw text rather than ReadJsonAsync: parse errors then come back as our own readable messages,
                // and the document keeps the rules file's JSON shape (monitor is a number or "primary").
                string text = "";
                if (req.Body is { } body)
                {
                    using var reader = new StreamReader(body, Encoding.UTF8);
                    text = reader.ReadToEnd();
                }
                return Result(Respond(RulesApi.Put(store, text)));
            })
            .Map("GET", "windows", _ =>
            {
                if (!shell.ShellEnabled) throw new ApiException(503, "the shell is disabled (Shell:Enabled=false)");
                return Result(shell.GetManagedWindows());
            });
    }

    private static RulesStore Store(ShellHost shell)
        => shell.Rules ?? throw new ApiException(503, "the shell is disabled (Shell:Enabled=false)");

    private static object Respond(RulesApiResult r) => r.Status == 200
        ? ApiResponse.Bytes(Encoding.UTF8.GetBytes(RulesSerializer.Serialize((RulesDocument)r.Body)), "application/json; charset=utf-8")
        : ApiResponse.Json(r.Status, r.Body);

    private static Task<object?> Result(object? value) => Task.FromResult(value);
}
