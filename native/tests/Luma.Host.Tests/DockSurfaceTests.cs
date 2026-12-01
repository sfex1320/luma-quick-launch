using Luma.Host.Windows;
using Xunit;

namespace Luma.Host.Tests;

public sealed class DockSurfaceTests
{
    [Theory]
    [InlineData(2060, 1.5, 1.5, 224.0, 336)]
    [InlineData(2060, 1.5, 1.875, 224.0, 420)]
    [InlineData(2060, 1.5, 1.5, null, 960)]
    [InlineData(2060, 1.5, 2.5, 680.0, 960)]
    [InlineData(480, 1.5, 1.5, 520.0, 480)]
    [InlineData(800, 1.25, 1.25, 219.0, 274)]
    public void ConvertsCssHeightAndRespectsWorkAreaAndFullViewport(int available, double monitorScale,
        double cssScale, double? contentHeight, int expected)
    {
        Assert.Equal(expected, DockWindow.SurfaceHeightPixels(available, monitorScale, cssScale, contentHeight));
    }
}
