using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class PersonalSoundGuardTests
{
    private const string Device = "B171|Nothing Ear";
    private readonly Dictionary<string, bool> _expected = [];
    private DateTime _now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);

    private PersonalSoundAction Report(PersonalSoundGuard g, bool on, bool guard = true, string device = Device)
    {
        _now = _now.AddSeconds(10);
        return g.DeviceReported(device, on, guard, _now);
    }

    [Fact]
    public void UnexpectedOff_IsRestoredAndConfirmed()
    {
        var g = new PersonalSoundGuard(_expected);
        Assert.Equal(PersonalSoundAction.None, Report(g, true));
        Assert.Equal(PersonalSoundAction.Restore, Report(g, false));
        Assert.Equal(PersonalSoundAction.Restored, Report(g, true));
        Assert.Equal(PersonalSoundAction.None, Report(g, true));
    }

    [Fact]
    public void OffWhileAppWasClosed_IsRestored()
    {
        _expected[Device] = true;
        Assert.Equal(PersonalSoundAction.Restore, Report(new PersonalSoundGuard(_expected), false));
    }

    [Fact]
    public void UserTurningItOff_IsRespectedEvenWithLateReading()
    {
        var g = new PersonalSoundGuard(_expected);
        Report(g, true);
        g.UserChanged(Device, false, _now);
        Assert.Equal(PersonalSoundAction.None, g.DeviceReported(Device, true, true, _now.AddMilliseconds(200)));
        Assert.Equal(PersonalSoundAction.None, Report(g, false));
        Assert.False(_expected[Device]);
    }

    [Fact]
    public void NeverSeenOnOrGuardDisabled_DoesNothing()
    {
        var g = new PersonalSoundGuard(_expected);
        Assert.Equal(PersonalSoundAction.None, Report(g, false));
        Report(g, true);
        Assert.Equal(PersonalSoundAction.None, Report(g, false, device: "other"));
        Assert.Equal(PersonalSoundAction.None, Report(g, false, guard: false));
        Assert.Equal(PersonalSoundAction.None, Report(g, false)); // enabling the guard later does not undo it
    }

    [Fact]
    public void RepeatedOff_StopsAfterLimitUntilReconnect()
    {
        var g = new PersonalSoundGuard(_expected);
        Report(g, true);
        for (int i = 0; i < PersonalSoundGuard.MaxAttempts; i++)
        {
            Assert.Equal(PersonalSoundAction.Restore, Report(g, false));
        }
        Assert.Equal(PersonalSoundAction.GaveUp, Report(g, false));
        Assert.Equal(PersonalSoundAction.None, Report(g, false));
        g.Reset();
        Assert.Equal(PersonalSoundAction.Restore, Report(g, false));
    }

    [Fact]
    public void DuringLdac_TriesOnceAndResumesAfterwards()
    {
        _expected[Device] = true;
        var g = new PersonalSoundGuard(_expected);
        PersonalSoundAction Ldac(bool on) => g.DeviceReported(Device, on, true, _now = _now.AddSeconds(10), ldac: true);

        Assert.Equal(PersonalSoundAction.Restore, Ldac(false));
        Assert.Equal(PersonalSoundAction.None, Ldac(false));
        Assert.Equal(PersonalSoundAction.None, Ldac(false));
        Assert.True(_expected[Device]);
        Assert.Equal(PersonalSoundAction.Restore, Report(g, false));
        Assert.Equal(PersonalSoundAction.Restored, Report(g, true));
    }
}
