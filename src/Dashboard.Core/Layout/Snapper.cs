using System.Drawing;

namespace Dashboard.Core.Layout;

/// <summary>
/// Pure snapping math for view windows. All values are in the same pixel space (physical px).
/// A window snaps to a neighbor's edge plus <c>gap</c>, aligns with a neighbor's parallel edge,
/// or snaps to the work area inset by <c>gap</c> — whichever is nearest within <c>threshold</c>.
/// </summary>
public static class Snapper
{
    /// <summary>Snap after a move: the size is kept, only the position changes.</summary>
    public static Rectangle SnapMove(Rectangle r, IEnumerable<Rectangle> others, Rectangle workArea, int gap, int threshold)
    {
        var c = Candidates(r, others, workArea, gap, threshold);

        var dx = Best(
            Nearest(r.Left, c.Left, threshold),
            Nearest(r.Right, c.Right, threshold));
        var dy = Best(
            Nearest(r.Top, c.Top, threshold),
            Nearest(r.Bottom, c.Bottom, threshold));

        r.Offset(dx ?? 0, dy ?? 0);
        return r;
    }

    /// <summary>Snap after a resize: only the edges that moved relative to <paramref name="before"/> snap.</summary>
    public static Rectangle SnapResize(Rectangle r, Rectangle before, IEnumerable<Rectangle> others, Rectangle workArea, int gap, int threshold)
    {
        var c = Candidates(r, others, workArea, gap, threshold);
        int left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;

        if (r.Left != before.Left) left += Nearest(r.Left, c.Left, threshold) ?? 0;
        if (r.Right != before.Right) right += Nearest(r.Right, c.Right, threshold) ?? 0;
        if (r.Top != before.Top) top += Nearest(r.Top, c.Top, threshold) ?? 0;
        if (r.Bottom != before.Bottom) bottom += Nearest(r.Bottom, c.Bottom, threshold) ?? 0;

        return right > left && bottom > top ? Rectangle.FromLTRB(left, top, right, bottom) : r;
    }

    private static EdgeCandidates Candidates(Rectangle r, IEnumerable<Rectangle> others, Rectangle wa, int gap, int threshold)
    {
        var c = new EdgeCandidates();
        c.Left.Add(wa.Left + gap);
        c.Right.Add(wa.Right - gap);
        c.Top.Add(wa.Top + gap);
        c.Bottom.Add(wa.Bottom - gap);

        foreach (var o in others)
        {
            // Only consider a neighbor on an axis if the windows are (nearly) side by side on the other axis.
            var verticalOverlap = r.Top < o.Bottom + gap + threshold && r.Bottom > o.Top - gap - threshold;
            var horizontalOverlap = r.Left < o.Right + gap + threshold && r.Right > o.Left - gap - threshold;

            if (verticalOverlap)
            {
                c.Left.Add(o.Right + gap);   // sit to the right of o
                c.Right.Add(o.Left - gap);   // sit to the left of o
                c.Top.Add(o.Top);            // align tops
                c.Bottom.Add(o.Bottom);      // align bottoms
            }

            if (horizontalOverlap)
            {
                c.Top.Add(o.Bottom + gap);   // sit below o
                c.Bottom.Add(o.Top - gap);   // sit above o
                c.Left.Add(o.Left);          // align lefts
                c.Right.Add(o.Right);        // align rights
            }
        }

        return c;
    }

    /// <summary>Delta to the nearest candidate within threshold, or null.</summary>
    private static int? Nearest(int value, List<int> candidates, int threshold)
    {
        int? best = null;
        foreach (var candidate in candidates)
        {
            var delta = candidate - value;
            if (Math.Abs(delta) <= threshold && (best is null || Math.Abs(delta) < Math.Abs(best.Value)))
                best = delta;
        }
        return best;
    }

    private static int? Best(int? a, int? b)
        => a is null ? b : b is null ? a : Math.Abs(a.Value) <= Math.Abs(b.Value) ? a : b;

    private sealed class EdgeCandidates
    {
        public List<int> Left { get; } = [];
        public List<int> Right { get; } = [];
        public List<int> Top { get; } = [];
        public List<int> Bottom { get; } = [];
    }
}
