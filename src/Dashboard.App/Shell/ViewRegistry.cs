using System.Text.Json;
using System.Text.RegularExpressions;
using Dashboard.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MinShell.Core;

namespace Dashboard.App.Shell;

public sealed class ViewDefinition
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public bool Visible { get; set; } = true;
    /// <summary>Always on top of every other window (Windows' topmost band), not only of the other views.</summary>
    public bool TopMost { get; set; }
    public ViewBounds? Bounds { get; set; }
}

public sealed record ViewBounds(int X, int Y, int Width, int Height)
{
    public Rectangle ToRectangle() => new(X, Y, Width, Height);
    public static ViewBounds From(Rectangle r) => new(r.X, r.Y, r.Width, r.Height);
}

/// <summary>
/// The shipped views.json (next to the exe) defines which views exist. The user's visibility, pin (always on top) and bounds
/// are saved to %LOCALAPPDATA%\Dashboard\views.json (or <Shell:ConfigDir>\views.json) and merged over it on start.
/// </summary>
public sealed partial class ViewRegistry(ILogger<ViewRegistry> logger, IConfiguration configuration)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _statePath = AppPaths.ViewStatePath(
        ConfigPaths.ResolveOverride(configuration["Shell:ConfigDir"]),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    private static string DefaultsPath => Path.Combine(AppContext.BaseDirectory, "views.json");

    public List<ViewDefinition> Load()
    {
        var defaults = Read(DefaultsPath) ?? [];
        var saved = (Read(_statePath) ?? []).ToDictionary(v => v.Id, StringComparer.OrdinalIgnoreCase);

        var views = new List<ViewDefinition>();
        foreach (var view in defaults)
        {
            if (!ValidId().IsMatch(view.Id))
            {
                logger.LogWarning("Skipping view with invalid id {Id}", view.Id);
                continue;
            }
            if (saved.TryGetValue(view.Id, out var state))
            {
                view.Visible = state.Visible;
                view.TopMost = state.TopMost;
                view.Bounds = state.Bounds ?? view.Bounds;
            }
            views.Add(view);
        }
        return views;
    }

    public void Save(IEnumerable<ViewDefinition> views)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            var temp = _statePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new ViewsFile([.. views]), JsonOptions));
            File.Move(temp, _statePath, overwrite: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not save layout to {Path}", _statePath);
        }
    }

    private List<ViewDefinition>? Read(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<ViewsFile>(File.ReadAllText(path), JsonOptions)?.Views;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read {Path}", path);
            return null;
        }
    }

    private sealed record ViewsFile(List<ViewDefinition> Views);

    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex ValidId();
}
