using MinShell.Interop;

namespace MinShell.Rules;

public static class MonitorOrder
{
    /// <summary>Indices into <paramref name="bounds"/> ordered left to right, then top to bottom.</summary>
    public static int[] Order(IReadOnlyList<RECT> bounds) =>
        Enumerable.Range(0, bounds.Count)
            .OrderBy(i => bounds[i].Left).ThenBy(i => bounds[i].Top).ThenBy(i => i)
            .ToArray();

    /// <summary>Index into <paramref name="bounds"/>, or null when the monitor does not exist.</summary>
    public static int? Resolve(MonitorSelector sel, IReadOnlyList<RECT> bounds, int primaryIndex)
    {
        if (sel.IsPrimary) return primaryIndex >= 0 && primaryIndex < bounds.Count ? primaryIndex : null;
        var n = sel.Index ?? 0;
        var order = Order(bounds);
        return n >= 1 && n <= order.Length ? order[n - 1] : null;
    }
}
