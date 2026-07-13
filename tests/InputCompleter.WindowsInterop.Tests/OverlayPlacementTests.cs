using Xunit;

namespace InputCompleter.WindowsInterop.Tests;

public sealed class OverlayPlacementTests
{
    [Fact]
    public void KeepsOverlayBelowCaretWhenSpaceIsAvailable()
    {
        PixelRectangle result = OverlayPlacement.ClampToWorkArea(
            new PixelPoint(100, 200),
            new PixelSize(300, 40),
            new PixelRectangle(0, 0, 1920, 1040));

        Assert.Equal(new PixelRectangle(100, 202, 300, 40), result);
    }

    [Fact]
    public void MovesOverlayAboveCaretAtBottomEdge()
    {
        PixelRectangle result = OverlayPlacement.ClampToWorkArea(
            new PixelPoint(100, 1020),
            new PixelSize(300, 40),
            new PixelRectangle(0, 0, 1920, 1040));

        Assert.Equal(new PixelRectangle(100, 978, 300, 40), result);
    }

    [Fact]
    public void ClampsAgainstNegativeCoordinateMonitorEdges()
    {
        PixelRectangle result = OverlayPlacement.ClampToWorkArea(
            new PixelPoint(-20, -890),
            new PixelSize(400, 60),
            new PixelRectangle(-1920, -1080, 1920, 1040));

        Assert.Equal(new PixelRectangle(-400, -888, 400, 60), result);
    }

    [Fact]
    public void OversizedOverlayPinsToWorkAreaOrigin()
    {
        PixelRectangle result = OverlayPlacement.ClampToWorkArea(
            new PixelPoint(20, 20),
            new PixelSize(1200, 900),
            new PixelRectangle(100, 100, 800, 600));

        Assert.Equal(new PixelRectangle(100, 100, 1200, 900), result);
    }
}
