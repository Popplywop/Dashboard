using System.Text.Json;

namespace Dashboard.E2E;

public static class Json
{
    /// <summary>Property lookup that ignores case, so it does not matter how the app's serializer names things.</summary>
    public static JsonElement Prop(JsonElement e, string name)
    {
        foreach (var p in e.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
        throw new KeyNotFoundException($"no property '{name}' in {e}");
    }

    public static JsonDocument ParseLenient(string text)
        => JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
}

/// <summary>Snap geometry checks against a monitor work area. Tolerances absorb invisible window borders and DPI rounding.</summary>
public static class Geometry
{
    public const int Gap = 8;
    public const int Tolerance = 16;

    public static bool IsLeftHalf(Rect r, Rect work)
        => Math.Abs(r.Left - (work.Left + Gap)) <= Tolerance
        && Math.Abs(r.Top - (work.Top + Gap)) <= Tolerance
        && Math.Abs(r.Bottom - (work.Bottom - Gap)) <= Tolerance
        && Math.Abs(r.Right - work.CenterX) <= Gap + Tolerance;

    public static bool IsRightHalf(Rect r, Rect work)
        => Math.Abs(r.Right - (work.Right - Gap)) <= Tolerance
        && Math.Abs(r.Top - (work.Top + Gap)) <= Tolerance
        && Math.Abs(r.Bottom - (work.Bottom - Gap)) <= Tolerance
        && Math.Abs(r.Left - work.CenterX) <= Gap + Tolerance;

    public static bool IsCentered(Rect r, Rect work, double widthFraction, double heightFraction)
        => Math.Abs(r.CenterX - work.CenterX) <= Tolerance
        && Math.Abs(r.CenterY - work.CenterY) <= Tolerance
        && Math.Abs(r.Width - widthFraction * work.Width) <= Tolerance + 2 * Gap
        && Math.Abs(r.Height - heightFraction * work.Height) <= Tolerance + 2 * Gap;
}

public static class StartMenu
{
    private static readonly string[] Processes = ["StartMenuExperienceHost", "SearchHost", "SearchApp"];

    /// <summary>Start or Search is the foreground window (Win11: a CoreWindow titled Start/Search, hosted by StartMenuExperienceHost/SearchHost).</summary>
    public static bool IsOpen()
    {
        var fg = Win32.Foreground();
        var title = Win32.Title(fg);
        return title is "Start" or "Search"
            || Processes.Contains(Win32.ProcessNameOf(fg), StringComparer.OrdinalIgnoreCase);
    }
}
