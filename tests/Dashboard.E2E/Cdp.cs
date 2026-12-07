using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Dashboard.E2E;

public sealed record CdpTarget(string Id, string Type, string Title, string Url, string WebSocketDebuggerUrl);

public static class Cdp
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static async Task<List<CdpTarget>> ListTargetsAsync(int port)
    {
        var json = await Http.GetStringAsync($"http://127.0.0.1:{port}/json/list");
        using var doc = JsonDocument.Parse(json);
        var list = new List<CdpTarget>();
        foreach (var t in doc.RootElement.EnumerateArray())
        {
            string S(string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            list.Add(new CdpTarget(S("id"), S("type"), S("title"), S("url"), S("webSocketDebuggerUrl")));
        }
        return list;
    }

    /// <summary>Page targets whose URL contains the text, e.g. "/views/bar/".</summary>
    public static async Task<CdpTarget?> FindPageAsync(int port, string urlContains)
    {
        try
        {
            return (await ListTargetsAsync(port)).FirstOrDefault(t =>
                t.Type == "page" && t.Url.Contains(urlContains, StringComparison.OrdinalIgnoreCase) && t.WebSocketDebuggerUrl.Length > 0);
        }
        catch (HttpRequestException) { return null; } // port not open yet
        catch (TaskCanceledException) { return null; }
    }
}

/// <summary>One page over the DevTools protocol. Only Runtime.evaluate is needed.</summary>
public sealed class CdpPage : IAsyncDisposable
{
    private readonly ClientWebSocket _ws;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly Task _receiver;
    private int _nextId;

    private CdpPage(ClientWebSocket ws, CdpTarget target)
    {
        _ws = ws;
        Target = target;
        _receiver = Task.Run(ReceiveLoop);
    }

    public CdpTarget Target { get; }

    public static async Task<CdpPage> ConnectAsync(int port, string urlContains, TimeSpan timeout)
    {
        CdpTarget? target = null;
        await Wait.UntilAsync(async () => (target = await Cdp.FindPageAsync(port, urlContains)) is not null, timeout,
            $"DevTools page with url containing '{urlContains}' on port {port}");
        var ws = new ClientWebSocket();
        using var cts = new CancellationTokenSource(timeout);
        await ws.ConnectAsync(new Uri(target!.WebSocketDebuggerUrl), cts.Token);
        return new CdpPage(ws, target);
    }

    /// <summary>Runs the expression (promises are awaited) and returns its value, or JSON null when it has none.</summary>
    public async Task<JsonElement> EvaluateAsync(string expression)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        var request = JsonSerializer.Serialize(new
        {
            id,
            method = "Runtime.evaluate",
            @params = new { expression, returnByValue = true, awaitPromise = true },
        });
        await _ws.SendAsync(Encoding.UTF8.GetBytes(request), WebSocketMessageType.Text, true, _cts.Token);

        var response = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(30));
        if (response.TryGetProperty("error", out var error))
            throw new InvalidOperationException($"CDP error: {error}");
        var result = response.GetProperty("result");
        if (result.TryGetProperty("exceptionDetails", out var details))
            throw new InvalidOperationException($"script error in '{expression}': {details}");
        return result.GetProperty("result").TryGetProperty("value", out var value)
            ? value.Clone()
            : JsonDocument.Parse("null").RootElement;
    }

    private static string Js(string s) => JsonSerializer.Serialize(s);

    /// <summary>Polls a JavaScript condition. Errors while the page navigates (context destroyed) count as "not yet".</summary>
    public Task WaitForAsync(string jsCondition, TimeSpan timeout, string what)
        => Wait.UntilAsync(async () =>
        {
            try { return (await EvaluateAsync($"Boolean({jsCondition})")).ValueKind == JsonValueKind.True; }
            catch (InvalidOperationException) { return false; }
        }, timeout, what);

    public async Task<JsonElement> QueryAsync(string jsExpression) => await EvaluateAsync(jsExpression);

    public async Task ClickAsync(string selector)
    {
        var found = await EvaluateAsync($"(() => {{ const e = document.querySelector({Js(selector)}); if (!e) return false; e.click(); return true; }})()");
        if (found.ValueKind != JsonValueKind.True) throw new InvalidOperationException($"nothing matches '{selector}' to click");
    }

    /// <summary>Sets an input the way a user edit would be seen by the page: value, then bubbling input and change events.</summary>
    public async Task SetValueAsync(string selector, string value)
        => await SetValueByExpressionAsync($"document.querySelector({Js(selector)})", value);

    public async Task SetValueByExpressionAsync(string elementExpression, string value)
    {
        var found = await EvaluateAsync(
            $"(() => {{ const e = {elementExpression}; if (!e) return false; e.value = {Js(value)}; " +
            "e.dispatchEvent(new Event('input', { bubbles: true })); e.dispatchEvent(new Event('change', { bubbles: true })); return true; })()");
        if (found.ValueKind != JsonValueKind.True) throw new InvalidOperationException($"no element for {elementExpression}");
    }

    /// <summary>Reloads the page and waits until the new document has loaded (old document gone, marker cleared).</summary>
    public async Task ReloadAsync(string readyCondition)
    {
        await EvaluateAsync("window.__e2eBeforeReload = true");
        _ = EvaluateAsync("location.reload()").ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        await WaitForAsync($"window.__e2eBeforeReload === undefined && document.readyState === 'complete' && ({readyCondition})",
            TimeSpan.FromSeconds(15), "page reloaded");
    }

    private async Task ReceiveLoop()
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (!_cts.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await _ws.ReceiveAsync(buffer, _cts.Token);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buffer, 0, r.Count);
                } while (!r.EndOfMessage);

                using var doc = JsonDocument.Parse(ms.ToArray());
                // Events carry no id and are ignored; responses are matched to their request by id.
                if (doc.RootElement.TryGetProperty("id", out var idProp) && _pending.TryRemove(idProp.GetInt32(), out var tcs))
                    tcs.TrySetResult(doc.RootElement.Clone());
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { }
        finally
        {
            foreach (var p in _pending.Values) p.TrySetException(new IOException("DevTools connection closed"));
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { await _receiver; } catch { /* closing */ }
        _ws.Dispose();
        _cts.Dispose();
    }
}
