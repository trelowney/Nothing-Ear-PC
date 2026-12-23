using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class WindowBoundsTests
{
    private static readonly WindowBounds Primary = new(0, 0, 2560, 1392);
    private static readonly WindowBounds Left = new(-1920, 156, 1920, 1080);

    [Fact]
    public void StaysOnConnectedMonitor()
    {
        var window = new WindowBounds(-1500, 300, 1060, 780, Maximized: true);
        Assert.Equal(window, window.FitTo([Left, Primary], Primary));
    }

    [Fact]
    public void MovesToPrimaryWhenMonitorIsGone()
    {
        var window = new WindowBounds(-1500, 300, 1060, 780, Maximized: true);
        Assert.Equal(new WindowBounds(750, 306, 1060, 780, true), window.FitTo([Primary], Primary));
    }

    [Theory]
    [InlineData(-1000, 100)] // only 60 px reach the screen
    [InlineData(100, -200)]  // title bar above the screen
    [InlineData(100, 1380)]  // title bar behind the taskbar
    public void RescuesWindowThatCannotBeDragged(int left, int top) =>
        Assert.NotEqual(left, new WindowBounds(left, top, 1060, 780).FitTo([Primary], Primary).Left);

    [Fact]
    public void ShrinksToSmallerPrimary()
    {
        var small = new WindowBounds(0, 0, 1366, 728);
        Assert.Equal(new WindowBounds(0, 0, 1366, 728), new WindowBounds(3000, 0, 2400, 1300).FitTo([small], small));
    }
}
