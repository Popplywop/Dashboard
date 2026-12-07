using System.Globalization;
using System.Text;

namespace MinShell.Core;

/// <summary>
/// Turns the bar section of config.json into CSS custom properties (served as /api/theme.css), so pages style
/// themselves with var(--shell-accent) etc. and pick up config edits without a restart.
/// </summary>
public static class ThemeCss
{
    public static string Build(ShellConfig config)
    {
        var bar = config.Bar;
        var bg = Color(bar.Background, "rgb(16 18 22 / 0.902)");
        var sb = new StringBuilder();
        sb.AppendLine("/* Generated from config.json (bar section). Override in %USERPROFILE%\\.dashboard\\www\\user\\user.css. */");
        sb.AppendLine(":root {");
        Var(sb, "--shell-bg", bg);
        Var(sb, "--shell-launcher-bg", Color(bar.Background, "rgb(16 18 22 / 0.902)", minAlpha: 0xD8));
        Var(sb, "--shell-fg", Color(bar.Foreground, "#e4e4e7"));
        Var(sb, "--shell-accent", Color(bar.Accent, "#7aa2f7"));
        Var(sb, "--shell-muted", Color(bar.Muted, "#71717a"));
        Var(sb, "--shell-warning", Color(bar.Warning, "#f7768e"));
        Var(sb, "--shell-on-accent", "#111318");
        Var(sb, "--shell-font", FontList(bar.FontFamily));
        Var(sb, "--shell-font-size", Px(bar.FontSize > 0 ? bar.FontSize : 12));
        Var(sb, "--shell-bar-height", Px(bar.Height > 0 ? bar.Height : 30));
        Var(sb, "--shell-bar-padding", Px(Math.Max(0, bar.Padding)));
        Var(sb, "--shell-bar-radius", Px(Math.Max(0, bar.CornerRadius)));
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void Var(StringBuilder sb, string name, string value) => sb.Append("  ").Append(name).Append(": ").Append(value).AppendLine(";");

    private static string Px(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "px";

    /// <summary>
    /// #AARRGGBB (the WPF-style format MinShell always used) becomes rgb(r g b / a); #RRGGBB and other CSS colors pass
    /// through. Characters that could break out of the declaration are dropped.
    /// </summary>
    public static string Color(string? value, string fallback, int minAlpha = 0)
    {
        var s = Sanitize(value);
        if (s.Length == 0) return fallback;
        if (s.Length == 9 && s[0] == '#' && uint.TryParse(s.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb))
        {
            var a = Math.Max((int)(argb >> 24), minAlpha);
            var r = (argb >> 16) & 0xFF;
            var g = (argb >> 8) & 0xFF;
            var b = argb & 0xFF;
            return string.Create(CultureInfo.InvariantCulture, $"rgb({r} {g} {b} / {a / 255.0:0.###})");
        }
        return s;
    }

    /// <summary>"Segoe UI Variable Text, Segoe UI" becomes "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif.</summary>
    public static string FontList(string? value)
    {
        var families = Sanitize(value).Replace("\"", "").Replace("'", "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => $"\"{f}\"");
        return string.Join(", ", families.Append("system-ui").Append("sans-serif"));
    }

    private static string Sanitize(string? value)
        => new string((value ?? "").Where(c => c is not (';' or '{' or '}' or '<' or '>' or '\\') && !char.IsControl(c)).ToArray()).Trim();
}
