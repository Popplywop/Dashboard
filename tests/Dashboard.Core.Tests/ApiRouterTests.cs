using System.Text;
using System.Text.Json;
using Dashboard.Core.Web;

namespace Dashboard.Core.Tests;

public class ApiRouterTests
{
    private static Uri Url(string path) => new("https://app.local" + path);

    private static JsonElement BodyJson(ApiResponse response)
        => JsonDocument.Parse(response.Body!).RootElement;

    [Fact]
    public async Task Get_MatchingRoute_Returns200CamelCaseJson()
    {
        var router = new ApiRouter().Map("GET", "prs", _ => Task.FromResult<object?>(new[] { new { PrNumber = 7 } }));

        var response = await router.HandleAsync("GET", Url("/api/prs"), null);

        Assert.Equal(200, response.StatusCode);
        Assert.StartsWith("application/json", response.ContentType);
        Assert.Equal(7, BodyJson(response)[0].GetProperty("prNumber").GetInt32());
    }

    [Fact]
    public async Task NullResult_Returns204WithoutBody()
    {
        var router = new ApiRouter().Map("POST", "noop", _ => Task.FromResult<object?>(null));

        var response = await router.HandleAsync("POST", Url("/api/noop"), null);

        Assert.Equal(204, response.StatusCode);
        Assert.Null(response.Body);
    }

    [Fact]
    public async Task RawResponse_IsPassedThrough()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var router = new ApiRouter().Map("GET", "icon", _ => Task.FromResult<object?>(ApiResponse.Bytes(png, "image/png")));

        var response = await router.HandleAsync("GET", Url("/api/icon"), null);

        Assert.Equal(200, response.StatusCode);
        Assert.Equal("image/png", response.ContentType);
        Assert.Equal(png, response.Body);
    }

    [Fact]
    public async Task Query_DecodesValues_AndIsCaseInsensitive()
    {
        string? q = null, path = null, missing = "unset";
        var router = new ApiRouter().Map("GET", "search", req =>
        {
            q = req.Query("Q");
            path = req.Query("path");
            missing = req.Query("nope");
            return Task.FromResult<object?>(null);
        });

        await router.HandleAsync("GET", Url("/api/search?q=hello+world&path=C%3A%5Ca%20b.txt"), null);

        Assert.Equal("hello world", q);
        Assert.Equal(@"C:\a b.txt", path);
        Assert.Null(missing);
    }

    [Theory]
    [InlineData("/api/nope")]
    [InlineData("/api/prs/extra")]
    [InlineData("/api/")]
    [InlineData("/views/prs/index.html")]
    public async Task UnknownRoute_Returns404(string path)
    {
        var router = new ApiRouter().Map("GET", "prs", _ => Task.FromResult<object?>("x"));

        var response = await router.HandleAsync("GET", Url(path), null);

        Assert.Equal(404, response.StatusCode);
    }

    [Fact]
    public async Task KnownPath_WrongMethod_Returns405()
    {
        var router = new ApiRouter().Map("GET", "prs", _ => Task.FromResult<object?>("x"));

        var response = await router.HandleAsync("DELETE", Url("/api/prs"), null);

        Assert.Equal(405, response.StatusCode);
    }

    [Fact]
    public async Task SamePath_DispatchesByMethod()
    {
        var router = new ApiRouter()
            .Map("GET", "items", _ => Task.FromResult<object?>("get"))
            .Map("POST", "items", _ => Task.FromResult<object?>("post"));

        var get = await router.HandleAsync("get", Url("/api/items"), null);
        var post = await router.HandleAsync("POST", Url("/api/items"), null);

        Assert.Equal("get", BodyJson(get).GetString());
        Assert.Equal("post", BodyJson(post).GetString());
    }

    [Fact]
    public async Task RouteParameters_AreCapturedAndUnescaped()
    {
        string? captured = null;
        var router = new ApiRouter().Map("GET", "logs/{name}/tail", req =>
        {
            captured = req.RouteValues["name"];
            return Task.FromResult<object?>("ok");
        });

        var response = await router.HandleAsync("GET", Url("/api/logs/app%20server/tail"), null);

        Assert.Equal(200, response.StatusCode);
        Assert.Equal("app server", captured);
    }

    [Fact]
    public async Task Matching_IgnoresCaseTrailingSlashAndQuery()
    {
        var router = new ApiRouter().Map("GET", "prs/refresh", _ => Task.FromResult<object?>("ok"));

        var response = await router.HandleAsync("GET", Url("/API/Prs/Refresh/?limit=5"), null);

        Assert.Equal(200, response.StatusCode);
    }

    [Fact]
    public async Task ApiException_MapsToStatusAndErrorBody()
    {
        var router = new ApiRouter().Map("GET", "boom", _ => throw new ApiException(409, "busy"));

        var response = await router.HandleAsync("GET", Url("/api/boom"), null);

        Assert.Equal(409, response.StatusCode);
        Assert.Equal("busy", BodyJson(response).GetProperty("error").GetString());
    }

    [Fact]
    public async Task OtherExceptions_Propagate_SoTheHostCanReturn500()
    {
        var router = new ApiRouter().Map("GET", "boom", _ => throw new InvalidOperationException("bad"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => router.HandleAsync("GET", Url("/api/boom"), null));
    }

    [Fact]
    public async Task ReadJsonAsync_DeserializesBody_And400sOnBadJson()
    {
        var router = new ApiRouter().Map("POST", "echo", async req =>
        {
            var input = await req.ReadJsonAsync<EchoInput>();
            return new { input.Message };
        });

        var ok = await router.HandleAsync("POST", Url("/api/echo"),
            new MemoryStream(Encoding.UTF8.GetBytes("""{ "message": "hi" }""")));
        var bad = await router.HandleAsync("POST", Url("/api/echo"),
            new MemoryStream(Encoding.UTF8.GetBytes("{ nope")));
        var missing = await router.HandleAsync("POST", Url("/api/echo"), null);

        Assert.Equal("hi", BodyJson(ok).GetProperty("message").GetString());
        Assert.Equal(400, bad.StatusCode);
        Assert.Equal(400, missing.StatusCode);
    }

    private sealed record EchoInput(string Message);
}
