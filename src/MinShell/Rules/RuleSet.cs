using System.Text.RegularExpressions;
using MinShell.Core;
using MinShell.WindowManagement;

namespace MinShell.Rules;

/// <summary>
/// An immutable, compiled rule list. Immutable on purpose: the file watcher thread builds a new one and swaps it
/// in while the UI thread is still matching against the old one.
/// </summary>
public sealed class RuleSet
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    public static RuleSet Empty { get; } = new(Array.Empty<WindowRule>());

    private readonly Regex?[] _titles;

    public RuleSet(IReadOnlyList<WindowRule> rules)
    {
        Rules = rules.ToArray();
        _titles = new Regex?[Rules.Count];
        for (var i = 0; i < Rules.Count; i++)
        {
            var title = Rules[i].Match.Title;
            if (string.IsNullOrWhiteSpace(title)) continue;
            try { _titles[i] = new Regex(title, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout); }
            catch (ArgumentException ex)
            {
                // Validation rejects these before they get here; a rule that cannot compile simply never matches.
                Log.Warn("Rules", $"Title regex of rule {i + 1} is invalid ({ex.Message}); the rule never matches");
            }
        }
    }

    public IReadOnlyList<WindowRule> Rules { get; }

    public WindowRule? FirstMatch(WindowFacts w)
    {
        for (var i = 0; i < Rules.Count; i++)
            if (Matches(i, w)) return Rules[i];
        return null;
    }

    private bool Matches(int i, WindowFacts w)
    {
        var m = Rules[i].Match;
        var any = false;
        if (!string.IsNullOrWhiteSpace(m.Process))
        {
            any = true;
            if (!string.Equals(WindowTracker.StripExe(m.Process.Trim()), WindowTracker.StripExe(w.Process ?? ""), StringComparison.OrdinalIgnoreCase))
                return false;
        }
        if (!string.IsNullOrWhiteSpace(m.Class))
        {
            any = true;
            if (!string.Equals(m.Class.Trim(), w.Class, StringComparison.OrdinalIgnoreCase)) return false;
        }
        if (!string.IsNullOrWhiteSpace(m.Title))
        {
            any = true;
            var re = _titles[i];
            if (re == null) return false;
            try { if (!re.IsMatch(w.Title ?? "")) return false; }
            catch (RegexMatchTimeoutException)
            {
                Log.Warn("Rules", $"Title regex of rule {i + 1} timed out; treated as no match");
                return false;
            }
        }
        return any; // a rule without any match field must not swallow every window
    }
}
