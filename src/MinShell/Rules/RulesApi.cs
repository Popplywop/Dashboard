namespace MinShell.Rules;

public sealed record RulesApiResult(int Status, object Body);

/// <summary>A managed window as the rules page lists it. Hwnd is hex ("0x1A2B"); Workspace and Monitor are 1-based.</summary>
public sealed record ManagedWindowDto(string Hwnd, string Process, string Class, string Title, int? Workspace, int? Monitor, bool Sticky);

/// <summary>The logic behind GET/PUT /api/rules, kept free of HTTP so it can be tested. Thread-safe through RulesStore.</summary>
public static class RulesApi
{
    public static RulesApiResult Get(RulesStore store) => new(200, store.Document);

    public static RulesApiResult Put(RulesStore store, string body)
    {
        // An empty body parses as "no rules", which would silently wipe the file after a stray PUT.
        if (string.IsNullOrWhiteSpace(body))
            return new(400, new List<string> { "request body required: send the full rules document" });

        var parsed = RulesSerializer.Parse(body);
        if (parsed.Document == null) return new(400, parsed.Errors);
        try
        {
            store.Save(parsed.Document);
            return new(200, parsed.Document);
        }
        catch (RulesValidationException ex) { return new(400, ex.Errors); }
    }
}
