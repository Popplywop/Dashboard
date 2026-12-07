using MinShell.WindowManagement;

namespace MinShell.Rules;

/// <summary>What the rules (or, failing that, the legacy assignRules) say about one window. Workspace is 0-based.</summary>
public sealed record RuleOutcome(WindowRule? Rule, string Source, int? Workspace, bool Sticky, bool Ignore,
    MonitorSelector? Monitor, string? Snap, bool Maximize)
{
    public static RuleOutcome None { get; } = new(null, "none", null, false, false, null, null, false);
}

public static class RuleResolver
{
    public static RuleOutcome Resolve(RuleSet rules, WindowFacts w, IReadOnlyDictionary<string, int> legacyAssign, int workspaceCount)
    {
        var rule = rules.FirstMatch(w);
        if (rule != null)
        {
            var n = IndexOf(rules, rule) + 1;
            var source = string.IsNullOrWhiteSpace(rule.Name) ? $"rule {n}" : $"rule {n} '{rule.Name}'";
            // An out-of-range workspace is dropped (the rule count is only known here, not at validation time),
            // but the rule's other fields still apply.
            int? ws = rule.Workspace is { } v && v >= 1 && v <= workspaceCount ? v - 1 : null;
            return new RuleOutcome(rule, source, ws, rule.Sticky, rule.Ignore, rule.Monitor, rule.Snap, rule.Maximize);
        }

        var proc = WindowTracker.StripExe(w.Process ?? "");
        foreach (var (key, value) in legacyAssign)
        {
            if (!string.Equals(WindowTracker.StripExe(key), proc, StringComparison.OrdinalIgnoreCase)) continue;
            if (value >= 1 && value <= workspaceCount)
                return RuleOutcome.None with { Source = $"assignRules '{key}'", Workspace = value - 1 };
            break;
        }
        return RuleOutcome.None;
    }

    private static int IndexOf(RuleSet rules, WindowRule rule)
    {
        for (var i = 0; i < rules.Rules.Count; i++)
            if (ReferenceEquals(rules.Rules[i], rule)) return i;
        return -1;
    }
}

/// <summary>Browsers and similar apps set their title a moment after creating the window.</summary>
public static class TitleGrace
{
    public const int Milliseconds = 5000;

    public static bool ShouldReevaluate(long addedTick, long nowTick)
    {
        var age = nowTick - addedTick;
        return age >= 0 && age <= Milliseconds;
    }
}
