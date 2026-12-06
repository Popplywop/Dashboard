using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dashboard.Core.Services;

/// <summary>
/// Canned data in the exact shape gh prints (author is an object), so the real parser is exercised.
/// Each call bumps one PR's updatedAt to "now" so the 60-second push visibly changes the list.
/// </summary>
public sealed class FakePullRequestSource(TimeProvider time) : IPullRequestSource
{
    private static readonly (int Number, string Title, string Login, int AgeMinutes)[] Seed =
    [
        (482, "Add retry policy to build log poller", "mkowalski", 12),
        (479, "Fix null author when PR opened by a deleted account", "a-chen", 47),
        (477, "Bump Microsoft.Web.WebView2 to 1.0.4370", "dependabot[bot]", 95),
        (474, "Snap views to screen work area, not full bounds", "jlindqvist", 180),
        (471, "DB log view: paginate by id instead of offset", "rpatel", 320),
        (468, "Tray menu: toggle view visibility", "a-chen", 610),
        (465, "Draft: theming tokens for light mode", "sofia-r", 1440),
        (459, "Escape <script> in PR titles (regression test)", "mkowalski", 2900),
    ];

    private readonly object _gate = new();
    private readonly Dictionary<int, DateTimeOffset> _updated = Seed.ToDictionary(
        s => s.Number, s => time.GetUtcNow().AddMinutes(-s.AgeMinutes));
    private int _tick;

    public Task<string> GetPullRequestJsonAsync(CancellationToken cancellationToken)
    {
        var array = new JsonArray();
        lock (_gate)
        {
            if (_tick++ > 0)
            {
                var bumped = Seed[Random.Shared.Next(Seed.Length)].Number;
                _updated[bumped] = time.GetUtcNow();
            }

            foreach (var s in Seed)
            {
                array.Add(new JsonObject
                {
                    ["author"] = new JsonObject
                    {
                        ["id"] = $"MDQ6VXNlcj{s.Number}",
                        ["is_bot"] = s.Login.EndsWith("[bot]", StringComparison.Ordinal),
                        ["login"] = s.Login,
                        ["name"] = "",
                    },
                    ["number"] = s.Number,
                    ["title"] = s.Title,
                    ["updatedAt"] = _updated[s.Number].ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    ["url"] = $"https://github.com/example-org/dashboard/pull/{s.Number}",
                });
            }
        }

        return Task.FromResult(array.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
