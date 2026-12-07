using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MinShell.Rules;

public sealed record RulesParseResult(RulesDocument? Document, IReadOnlyList<string> Errors);

public static class RulesSerializer
{
    public const int MaxWorkspace = 20;

    private static readonly string[] SnapValues =
        { "left", "right", "top", "bottom", "top-left", "top-right", "bottom-left", "bottom-right" };

    private static readonly JsonSerializerOptions Options = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static RulesParseResult Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(new RulesDocument(), Array.Empty<string>());
        RulesDocument? doc;
        try { doc = JsonSerializer.Deserialize<RulesDocument>(json, Options); }
        catch (JsonException ex) { return new(null, new[] { $"rules.json is not valid: {ex.Message}" }); }
        doc ??= new RulesDocument();
        doc.Rules ??= new();
        var errors = Validate(doc);
        return errors.Count == 0 ? new(doc, errors) : new(null, errors);
    }

    public static IReadOnlyList<string> Validate(RulesDocument doc)
    {
        var errors = new List<string>();
        for (var i = 0; i < doc.Rules.Count; i++)
        {
            var r = doc.Rules[i];
            var label = $"rule {i + 1}" + (r?.Name is { Length: > 0 } n ? $" ({n})" : "");
            if (r == null) { errors.Add($"{label} is empty"); continue; }
            var m = r.Match;
            if (m == null || (string.IsNullOrWhiteSpace(m.Process) && string.IsNullOrWhiteSpace(m.Class) && string.IsNullOrWhiteSpace(m.Title)))
                errors.Add($"{label}: match needs at least one of process, class, title");
            else if (!string.IsNullOrWhiteSpace(m.Title))
            {
                try { _ = new Regex(m.Title, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); }
                catch (ArgumentException ex) { errors.Add($"{label}: title is not a valid regex: {ex.Message}"); }
            }
            if (r.Workspace is { } ws && (ws < 1 || ws > MaxWorkspace))
                errors.Add($"{label}: workspace {ws} is out of range 1..{MaxWorkspace}");
            if (r.Monitor is { IsPrimary: false } mon && (mon.Index ?? 0) < 1)
                errors.Add($"{label}: monitor must be 1 or higher, or \"primary\"");
            if (r.Snap != null && !SnapValues.Contains(r.Snap, StringComparer.OrdinalIgnoreCase))
                errors.Add($"{label}: snap '{r.Snap}' is not one of {string.Join(", ", SnapValues)}");
        }
        return errors;
    }

    public static string Serialize(RulesDocument doc) => JsonSerializer.Serialize(doc, Options);
}
