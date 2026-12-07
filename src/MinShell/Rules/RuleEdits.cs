using MinShell.WindowManagement;

namespace MinShell.Rules;

/// <summary>List edits behind remember-window / forget-window; pure so they can be tested without windows.</summary>
public static class RuleEdits
{
    public static List<WindowRule> Remember(IReadOnlyList<WindowRule> rules, WindowRule rule)
    {
        var result = new List<WindowRule> { rule };
        // Only rules identical in process + class are replaced; a title-specific rule is a different intent.
        result.AddRange(rules.Where(r => !IsProcessClassRule(r, rule.Match.Process, rule.Match.Class)));
        return result;
    }

    public static List<WindowRule> Forget(IReadOnlyList<WindowRule> rules, string process, string? windowClass, out int removed)
    {
        var kept = rules.Where(r => !IsProcessClassRule(r, process, windowClass)).ToList();
        removed = rules.Count - kept.Count;
        return kept;
    }

    public static WindowRule FromWindow(WindowFacts w, int workspace1Based, int monitor1Based, bool sticky) => new()
    {
        Name = $"{w.Process} ({w.Class})",
        Match = new RuleMatch { Process = w.Process, Class = w.Class, Title = null },
        Workspace = workspace1Based,
        Monitor = MonitorSelector.At(monitor1Based),
        Sticky = sticky,
    };

    private static bool IsProcessClassRule(WindowRule r, string? process, string? windowClass) =>
        string.IsNullOrWhiteSpace(r.Match.Title)
        && string.Equals(Proc(r.Match.Process), Proc(process), StringComparison.OrdinalIgnoreCase)
        && string.Equals(r.Match.Class ?? "", windowClass ?? "", StringComparison.OrdinalIgnoreCase);

    private static string Proc(string? p) => WindowTracker.StripExe((p ?? "").Trim());
}
