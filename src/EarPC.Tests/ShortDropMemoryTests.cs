using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class ShortDropMemoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 16, 8, 17, TimeSpan.Zero);
    private static readonly FlyoutState Connected = FlyoutState.Disconnected with
    {
        IsConnected = true, DeviceName = "Nothing Ear", Battery = new FlyoutBatteryState(false, 90, 85, null, null, 70, 1)
    };

    [Fact]
    public void KeepsNameAndBatteryUntilTheHeadphonesAreBack()
    {
        var memory = new ShortDropMemory();
        Assert.Same(FlyoutState.Disconnected, memory.Update(FlyoutState.Disconnected, Start));
        Assert.Same(Connected, memory.Update(Connected, Start));

        // The page reports "disconnected" several times while it connects again.
        foreach (int second in new[] { 0, 9, 29 })
        {
            var state = memory.Update(FlyoutState.Disconnected, Start.AddSeconds(second));
            Assert.Equal((false, true, "Nothing Ear", Connected.Battery), (state.IsConnected, state.IsReconnecting, state.DeviceName, state.Battery));
            Assert.False(memory.HasExpired(Start.AddSeconds(second)));
        }

        Assert.False(memory.Update(Connected, Start.AddSeconds(29)).IsReconnecting);
        Assert.False(memory.HasExpired(Start.AddHours(1)));
        // The next drop gets its full time again.
        Assert.True(memory.Update(FlyoutState.Disconnected, Start.AddHours(1)).IsReconnecting);
    }

    [Fact]
    public void GivesUpOnce()
    {
        var memory = new ShortDropMemory();
        memory.Update(Connected, Start);
        memory.Update(FlyoutState.Disconnected, Start);
        Assert.True(memory.HasExpired(Start + ShortDropMemory.Window));
        Assert.False(memory.HasExpired(Start + ShortDropMemory.Window));
        Assert.Same(FlyoutState.Disconnected, memory.Update(FlyoutState.Disconnected, Start + ShortDropMemory.Window));
    }

    [Fact]
    public void ForgetsWhenTheUserDisconnects()
    {
        var memory = new ShortDropMemory();
        memory.Update(Connected, Start);
        memory.Forget();
        Assert.Same(FlyoutState.Disconnected, memory.Update(FlyoutState.Disconnected, Start));
    }
}
