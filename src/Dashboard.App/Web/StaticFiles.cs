using System.Reflection;
using Microsoft.Extensions.Logging;

namespace Dashboard.App.Web;

public sealed record StaticFile(byte[] Content, string ContentType);

/// <summary>
/// Serves files for https://app.local/*. Looks in the user folder (%USERPROFILE%\.minshell\www) first, then the app's
/// wwwroot, so any shipped page, script or stylesheet can be overridden by dropping a file with the same path into the
/// user folder. Rejects anything that resolves outside a root. /user/user.css is always served (empty when absent).
/// </summary>
public sealed class StaticFiles
{
    public const string ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'";
    public const string UserStylesheet = "user/user.css";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".mjs"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".ico"] = "image/x-icon",
        [".woff2"] = "font/woff2",
    };

    private readonly string[] _roots;

    public StaticFiles(ILogger<StaticFiles> logger)
    {
        Root = ResolveRoot();
        UserRoot = Path.GetFullPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".minshell", "www"));
        _roots = [UserRoot, Root];
        logger.LogInformation("Serving static files from {UserRoot} (overrides), then {Root}", UserRoot, Root);
    }

    public string Root { get; }

    /// <summary>The user's override folder. It does not have to exist.</summary>
    public string UserRoot { get; }

    /// <param name="urlPath">The URL's AbsolutePath, e.g. /views/prs/index.html.</param>
    /// <returns>The file, or null if missing or outside the roots.</returns>
    public StaticFile? Get(string urlPath)
    {
        var relative = Uri.UnescapeDataString(urlPath).TrimStart('/', '\\');
        if (relative.Length == 0 || relative.EndsWith('/'))
            relative += "index.html";
        if (relative.Contains('\0'))
            return null;

        foreach (var root in _roots)
        {
            var fullPath = Resolve(root, relative);
            if (fullPath is null || !File.Exists(fullPath))
                continue;
            var contentType = ContentTypes.GetValueOrDefault(Path.GetExtension(fullPath), "application/octet-stream");
            return new StaticFile(File.ReadAllBytes(fullPath), contentType);
        }

        // Every page links the user stylesheet; without one, serve an empty sheet instead of a 404 in the console.
        if (relative.Replace('\\', '/').Equals(UserStylesheet, StringComparison.OrdinalIgnoreCase))
            return new StaticFile([], ContentTypes[".css"]);
        return null;
    }

    private static string? Resolve(string root, string relative)
    {
        var rootWithSeparator = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(root, relative));
        return fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase) ? fullPath : null;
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
