using System.Reflection;
using Microsoft.Extensions.Logging;

namespace Dashboard.App.Web;

public sealed record StaticFile(byte[] Content, string ContentType);

/// <summary>Serves files from wwwroot for https://app.local/*. Rejects anything that resolves outside the root.</summary>
public sealed class StaticFiles
{
    public const string ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".mjs"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".ico"] = "image/x-icon",
        [".woff2"] = "font/woff2",
    };

    private readonly string _rootWithSeparator;

    public StaticFiles(ILogger<StaticFiles> logger)
    {
        Root = ResolveRoot();
        _rootWithSeparator = Path.EndsInDirectorySeparator(Root) ? Root : Root + Path.DirectorySeparatorChar;
        logger.LogInformation("Serving static files from {Root}", Root);
    }

    public string Root { get; }

    /// <param name="urlPath">The URL's AbsolutePath, e.g. /views/prs/index.html.</param>
    /// <returns>The file, or null if missing or outside wwwroot.</returns>
    public StaticFile? Get(string urlPath)
    {
        var relative = Uri.UnescapeDataString(urlPath).TrimStart('/', '\\');
        if (relative.Length == 0 || relative.EndsWith('/'))
            relative += "index.html";
        if (relative.Contains('\0'))
            return null;

        var fullPath = Path.GetFullPath(Path.Combine(Root, relative));
        if (!fullPath.StartsWith(_rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            return null;
        if (!File.Exists(fullPath))
            return null;

        var contentType = ContentTypes.GetValueOrDefault(Path.GetExtension(fullPath), "application/octet-stream");
        return new StaticFile(File.ReadAllBytes(fullPath), contentType);
    }

    private static string ResolveRoot()
    {
#if DEBUG
        var source = typeof(StaticFiles).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "WwwrootSource")?.Value;
        if (source is not null && Directory.Exists(source))
            return Path.GetFullPath(source);
#endif
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
    }
}
