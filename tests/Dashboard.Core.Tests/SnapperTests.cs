using System.Drawing;
using Dashboard.Core.Layout;

namespace Dashboard.Core.Tests;

public class SnapperTests
{
    private static readonly Rectangle WorkArea = new(0, 0, 1920, 1040);
    private const int Gap = 10;
    private const int Threshold = 16;

    [Fact]
    public void Move_NearRightEdgeOfNeighbor_SnapsWithGap_AndAlignsTop()
    {
        var neighbor = new Rectangle(100, 100, 400, 500);
        var moved = new Rectangle(neighbor.Right + 4, 108, 300, 300); // 4px away, 8px lower

        var snapped = Snapper.SnapMove(moved, [neighbor], WorkArea, Gap, Threshold);

        Assert.Equal(neighbor.Right + Gap, snapped.Left);
        Assert.Equal(neighbor.Top, snapped.Top);
        Assert.Equal(moved.Size, snapped.Size);
    }

    [Fact]
    public void Move_BelowNeighbor_SnapsWithGap()
    {
        var neighbor = new Rectangle(100, 100, 400, 300);
        var moved = new Rectangle(100, neighbor.Bottom + 20, 400, 200);

        var snapped = Snapper.SnapMove(moved, [neighbor], WorkArea, Gap, Threshold);

        Assert.Equal(neighbor.Bottom + Gap, snapped.Top);
        Assert.Equal(neighbor.Left, snapped.Left);
    }

    [Fact]
    public void Move_FarFromEverything_DoesNotSnap()
    {
        var moved = new Rectangle(700, 400, 300, 300);

        var snapped = Snapper.SnapMove(moved, [new Rectangle(100, 100, 200, 200)], WorkArea, Gap, Threshold);

        Assert.Equal(moved, snapped);
    }

    [Fact]
    public void Move_NeighborOnOtherRow_IsIgnoredForHorizontalSnap()
    {
        var neighbor = new Rectangle(100, 100, 400, 200);
        var moved = new Rectangle(neighbor.Right + 5, 700, 300, 200); // far below, no vertical overlap

        var snapped = Snapper.SnapMove(moved, [neighbor], WorkArea, Gap, Threshold);

        Assert.Equal(moved.Left, snapped.Left);
    }

    [Fact]
    public void Move_NearScreenCorner_SnapsToWorkAreaInsetByGap()
    {
        var moved = new Rectangle(3, 5, 300, 300);

        var snapped = Snapper.SnapMove(moved, [], WorkArea, Gap, Threshold);

        Assert.Equal(new Point(Gap, Gap), snapped.Location);
    }

    [Fact]
    public void Resize_OnlyMovedEdgeSnaps()
    {
        var neighbor = new Rectangle(600, 100, 300, 300);
        var before = new Rectangle(100, 100, 400, 300);
        var resized = new Rectangle(100, 100, 485, 300); // right edge dragged to 585; neighbor.Left - gap = 590

        var snapped = Snapper.SnapResize(resized, before, [neighbor], WorkArea, Gap, Threshold);

        Assert.Equal(neighbor.Left - Gap, snapped.Right);
        Assert.Equal(before.Left, snapped.Left);
        Assert.Equal(before.Top, snapped.Top);
    }
}
