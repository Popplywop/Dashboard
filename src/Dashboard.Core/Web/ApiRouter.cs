using System.Text.Json;

namespace Dashboard.Core.Web;

/// <summary>
/// Tiny router for the fake same-origin API (https://app.local/api/*). No UI dependencies so it
/// can live in Core and be unit-tested; ViewForm turns <see cref="ApiResponse"/> into a WebView2 response.
/// </summary>
public sealed class ApiRouter
{
    public const string Prefix = "/api/";
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly List<Route> _routes = [];

    /// <summary>
    /// Registers a handler. <paramref name="pattern"/> is relative to /api/, e.g. "prs" or "logs/{id}".
    /// A handler returning null produces 204 No Content; returning an <see cref="ApiResponse"/> sends it as is
    /// (e.g. <see cref="ApiResponse.Bytes"/> for images or CSS); anything else is serialized as JSON.
    /// </summary>
    public ApiRouter Map(string method, string pattern, Func<ApiRequest, Task<object?>> handler)
    {
        _routes.Add(new Route(method.ToUpperInvariant(), SplitPath(pattern), handler));
        return this;
    }

    public async Task<ApiResponse> HandleAsync(string method, Uri uri, Stream? body, CancellationToken cancellationToken = default)
    {
        var path = uri.AbsolutePath;
        if (!path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            return ApiResponse.Error(404, "Not found");

        var segments = SplitPath(path[Prefix.Length..]).Select(Uri.UnescapeDataString).ToArray();
        method = method.ToUpperInvariant();
        var pathMatched = false;

        foreach (var route in _routes)
        {
            if (!TryMatch(route.Segments, segments, out var values))
                continue;
            pathMatched = true;
            if (route.Method != method)
                continue;

            var request = new ApiRequest(method, uri, values, body, cancellationToken);
            try
            {
                var result = await route.Handler(request);
                return result switch
                {
                    null => ApiResponse.NoContent(),
                    ApiResponse raw => raw,
                    _ => ApiResponse.Json(200, result),
                };
            }
            catch (ApiException ex)
            {
                return ApiResponse.Error(ex.StatusCode, ex.Message);
            }
        }

        return pathMatched ? ApiResponse.Error(405, "Method not allowed") : ApiResponse.Error(404, "Not found");
    }

    private static string[] SplitPath(string path)
        => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    private static bool TryMatch(string[] pattern, string[] segments, out Dictionary<string, string> values)
    {
        values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (pattern.Length != segments.Length)
            return false;

        for (var i = 0; i < pattern.Length; i++)
        {
            var p = pattern[i];
            if (p.Length > 2 && p[0] == '{' && p[^1] == '}')
                values[p[1..^1]] = segments[i];
            else if (!string.Equals(p, segments[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private sealed record Route(string Method, string[] Segments, Func<ApiRequest, Task<object?>> Handler);
}

public sealed record ApiRequest(
    string Method,
    Uri Uri,
    IReadOnlyDictionary<string, string> RouteValues,
    Stream? Body,
    CancellationToken CancellationToken)
{
    /// <summary>A query-string value (decoded), or null when absent.</summary>
    public string? Query(string name)
    {
        var query = Uri.GetComponents(UriComponents.Query, UriFormat.UriEscaped);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            if (!string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                continue;
            return eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
        }
        return null;
    }

    /// <summary>Deserializes the request body, or throws 400 if it is missing or invalid.</summary>
    public async Task<T> ReadJsonAsync<T>()
    {
        if (Body is null)
            throw new ApiException(400, "Request body required");
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(Body, ApiRouter.JsonOptions, CancellationToken)
                ?? throw new ApiException(400, "Request body required");
        }
        catch (JsonException ex)
        {
            throw new ApiException(400, $"Invalid JSON: {ex.Message}");
        }
    }
}

/// <summary>Throw from a handler to return a specific status with a JSON { error } body.</summary>
public sealed class ApiException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record ApiResponse(int StatusCode, string ReasonPhrase, byte[]? Body, string? ContentType)
{
    public static ApiResponse NoContent() => new(204, "No Content", null, null);

    public static ApiResponse Json(int status, object value)
        => new(status, Reason(status), JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), ApiRouter.JsonOptions), "application/json; charset=utf-8");

    public static ApiResponse Error(int status, string message) => Json(status, new { error = message });

    /// <summary>A 200 response with a raw body, e.g. a PNG or generated CSS.</summary>
    public static ApiResponse Bytes(byte[] body, string contentType) => new(200, "OK", body, contentType);

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        500 => "Internal Server Error",
        _ => "Status " + status,
    };
}
