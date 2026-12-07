using MinShell.Interop;
using MinShell.Rules;
using MinShell.WindowManagement;

namespace MinShell.Tests;

public class MonitorOrderTests
{
    private static RECT M(int l, int t, int w = 1920, int h = 1080) => new(l, t, l + w, t + h);

    [Fact]
    public void Order_SortsByLeftThenTop()
    {
        var bounds = new[] { M(1920, 0), M(0, 0), M(0, -1080) };

        Assert.Equal([2, 1, 0], MonitorOrder.Order(bounds));
    }

    [Fact]
    public void Order_SingleAndEmpty()
    {
        Assert.Equal([0], MonitorOrder.Order([M(0, 0)]));
        Assert.Empty(MonitorOrder.Order([]));
    }

    [Fact]
    public void Order_IsStableForEqualBounds()
        => Assert.Equal([0, 1], MonitorOrder.Order([M(0, 0), M(0, 0)]));

    [Fact]
    public void Order_UsesNegativeLeft()
        => Assert.Equal([1, 0], MonitorOrder.Order([M(0, 0), M(-1920, 0)]));

    [Fact]
    public void Resolve_NthMonitor_ReturnsIndexIntoOriginalList()
    {
        var bounds = new[] { M(1920, 0), M(0, 0), M(3840, 0) };

        Assert.Equal(1, MonitorOrder.Resolve(MonitorSelector.At(1), bounds, 0));
        Assert.Equal(0, MonitorOrder.Resolve(MonitorSelector.At(2), bounds, 0));
        Assert.Equal(2, MonitorOrder.Resolve(MonitorSelector.At(3), bounds, 0));
    }

    [Fact]
    public void Resolve_Primary_ReturnsPrimaryIndex()
        => Assert.Equal(2, MonitorOrder.Resolve(MonitorSelector.Primary, [M(0, 0), M(1920, 0), M(3840, 0)], 2));

    [Fact]
    public void Resolve_MissingMonitor_IsNull()
    {
        var bounds = new[] { M(0, 0), M(1920, 0) };

        Assert.Null(MonitorOrder.Resolve(MonitorSelector.At(3), bounds, 0));
        Assert.Null(MonitorOrder.Resolve(MonitorSelector.At(1), [], 0));
    }
}

public class WindowGeometryMapTests
{
    private static void AssertNear(RECT expected, RECT actual)
    {
        Assert.InRange(actual.Left, expected.Left - 1, expected.Left + 1);
        Assert.InRange(actual.Top, expected.Top - 1, expected.Top + 1);
        Assert.InRange(actual.Right, expected.Right - 1, expected.Right + 1);
        Assert.InRange(actual.Bottom, expected.Bottom - 1, expected.Bottom + 1);
    }

    [Fact]
    public void MapRelative_ScalesPositionAndSizeIntoTargetWorkArea()
    {
        var result = WindowGeometry.MapRelative(
            new RECT(100, 100, 1060, 640), new RECT(0, 0, 1920, 1040), new RECT(1920, 0, 4480, 1400));

        // x scale 2560/1920, y scale 1400/1040
        AssertNear(new RECT(2053, 135, 3333, 862), result);
    }

    [Fact]
    public void MapRelative_SameWorkArea_IsIdentity()
    {
        var work = new RECT(0, 0, 1920, 1040);
        var frame = new RECT(100, 200, 900, 700);

        AssertNear(frame, WindowGeometry.MapRelative(frame, work, work));
    }

    [Fact]
    public void MapRelative_KeepsResultInsideTargetWorkArea()
    {
        var to = new RECT(1920, 0, 2720, 600);

        var result = WindowGeometry.MapRelative(new RECT(-50, -20, 2000, 1100), new RECT(0, 0, 1920, 1040), to);

        Assert.True(result.Left >= to.Left && result.Top >= to.Top && result.Right <= to.Right && result.Bottom <= to.Bottom, result.ToString());
    }

    [Fact]
    public void MapRelative_FrameBiggerThanTarget_IsClampedToFit()
    {
        var from = new RECT(0, 0, 3840, 2160);
        var to = new RECT(0, 0, 800, 600);

        var result = WindowGeometry.MapRelative(new RECT(0, 0, 5000, 3000), from, to);

        Assert.True(result.Width <= 800 && result.Height <= 600, result.ToString());
        Assert.True(result.Left >= 0 && result.Top >= 0 && result.Right <= 800 && result.Bottom <= 600, result.ToString());
    }
}
