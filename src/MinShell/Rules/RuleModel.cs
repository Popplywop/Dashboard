using System.Text.Json;
using System.Text.Json.Serialization;

namespace MinShell.Rules;

public sealed class RulesDocument
{
    public List<WindowRule> Rules { get; set; } = new();
}

public sealed class WindowRule
{
    public string? Name { get; set; }
    public RuleMatch Match { get; set; } = new();
    /// <summary>1-based workspace number.</summary>
    public int? Workspace { get; set; }
    public MonitorSelector? Monitor { get; set; }
    public bool Sticky { get; set; }
    public bool Ignore { get; set; }
    /// <summary>left, right, top, bottom or a corner such as top-left; applied after placement.</summary>
    public string? Snap { get; set; }
    public bool Maximize { get; set; }
}

public sealed class RuleMatch
{
    /// <summary>Process name, with or without .exe, case-insensitive.</summary>
    public string? Process { get; set; }
    /// <summary>Window class, exact, case-insensitive.</summary>
    public string? Class { get; set; }
    /// <summary>.NET regex, case-insensitive, unanchored.</summary>
    public string? Title { get; set; }
}

/// <summary>What a rule is matched against.</summary>
public sealed record WindowFacts(string Process, string Class, string Title);

/// <summary>A 1-based monitor position (left-to-right, then top-to-bottom) or the primary monitor.</summary>
[JsonConverter(typeof(MonitorSelectorConverter))]
public sealed record MonitorSelector(int? Index, bool IsPrimary)
{
    public static MonitorSelector Primary { get; } = new(null, true);
    public static MonitorSelector At(int index1Based) => new(index1Based, false);
}

public sealed class MonitorSelectorConverter : JsonConverter<MonitorSelector>
{
    public override MonitorSelector Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var n)) return MonitorSelector.At(n);
        if (reader.TokenType == JsonTokenType.String
            && string.Equals(reader.GetString(), "primary", StringComparison.OrdinalIgnoreCase))
            return MonitorSelector.Primary;
        throw new JsonException("monitor must be a whole number (1-based) or \"primary\"");
    }

    public override void Write(Utf8JsonWriter writer, MonitorSelector value, JsonSerializerOptions options)
    {
        if (value.IsPrimary || value.Index is null) writer.WriteStringValue("primary");
        else writer.WriteNumberValue(value.Index.Value);
    }
}
