using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dashboard.Core.Services;

/// <summary>
/// Canned data in the exact shape <c>gh api graphql</c> prints for <see cref="GhCliPullRequestSource.Query"/>, so the
/// real parser is exercised. Each call bumps one PR's updatedAt to "now" so the periodic push visibly changes the list.
/// </summary>
public sealed class FakePullRequestSource(TimeProvider time) : IPullRequestSource
{
    private sealed record Seed(
        int Number, string Repo, string Title, string Login, int AgeMinutes, bool Draft, string? Review, string? Checks,
        bool ReviewRequested, bool Mine);

    private static readonly Seed[] Seeds =
    [
        new(482, "example-org/dashboard", "Add retry policy to build log poller", "mkowalski", 12, false, "REVIEW_REQUIRED", "SUCCESS", true, false),
        new(1031, "example-org/api", "Rate-limit the export endpoint per token", "a-chen", 47, false, "REVIEW_REQUIRED", "PENDING", true, false),
        new(77, "example-org/infra", "Move staging to the new cluster", "rpatel", 320, false, "CHANGES_REQUESTED", "FAILURE", true, false),
        new(474, "example-org/dashboard", "Snap views to screen work area, not full bounds", "me", 180, false, "APPROVED", "SUCCESS", false, true),
        new(1040, "example-org/api", "Escape <script> in PR titles (regression test)", "me", 610, false, "REVIEW_REQUIRED", "FAILURE", false, true),
        new(465, "example-org/dashboard", "Draft: theming tokens for light mode", "me", 1440, true, null, null, false, true),
    ];

    private readonly object _gate = new();
    private readonly Dictionary<int, DateTimeOffset> _updated = Seeds.ToDictionary(
        s => s.Number, s => time.GetUtcNow().AddMinutes(-s.AgeMinutes));
    private int _tick;

    public Task<string> GetPullRequestJsonAsync(GitHubOptions options, CancellationToken cancellationToken)
    {
        var review = new JsonArray();
        var mine = new JsonArray();
        lock (_gate)
        {
            if (_tick++ > 0)
            {
                var bumped = Seeds[Random.Shared.Next(Seeds.Length)].Number;
                _updated[bumped] = time.GetUtcNow();
            }

            foreach (var s in Seeds.OrderByDescending(s => _updated[s.Number]))
            {
                if (s.ReviewRequested) review.Add(Node(s));
                if (s.Mine) mine.Add(Node(s));
            }
        }

        var response = new JsonObject
        {
            ["data"] = new JsonObject
            {
                ["review"] = new JsonObject { ["nodes"] = review },
                ["mine"] = new JsonObject { ["nodes"] = mine },
            },
        };
        return Task.FromResult(response.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private JsonObject Node(Seed s) => new()
    {
        ["number"] = s.Number,
        ["title"] = s.Title,
        ["url"] = $"https://github.com/{s.Repo}/pull/{s.Number}",
        ["updatedAt"] = _updated[s.Number].ToString("yyyy-MM-ddTHH:mm:ssZ"),
        ["isDraft"] = s.Draft,
        ["reviewDecision"] = s.Review,
        ["author"] = new JsonObject { ["login"] = s.Login },
        ["repository"] = new JsonObject { ["nameWithOwner"] = s.Repo },
        ["commits"] = new JsonObject
        {
            ["nodes"] = new JsonArray(new JsonObject
            {
                ["commit"] = new JsonObject
                {
                    ["statusCheckRollup"] = s.Checks is null ? null : new JsonObject { ["state"] = s.Checks },
                },
            }),
        },
    };
}
