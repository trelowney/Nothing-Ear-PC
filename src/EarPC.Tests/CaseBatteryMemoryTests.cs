using System.Text.Json;
using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class CaseBatteryMemoryTests
{
    private const string Address = "AA:BB:CC:11:22:33";
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
    private int _saves;

    private (CaseBatteryMemory Memory, AppSettings Settings) Create()
    {
        var settings = new AppSettings();
        settings.UpsertRememberedDevice(Address, "Ear", "FEB1C7", "B171", "{}");
        settings.UpsertRememberedDevice("AA:BB:CC:00:00:00", "Other", "FEB1C7", "B171", "{}");
        return (new CaseBatteryMemory(settings, () => _saves++), settings);
    }

    private static FlyoutState State(int? caseLevel, bool connected = true) => FlyoutState.Disconnected with
    {
        IsConnected = connected, Battery = new FlyoutBatteryState(false, 70, 75, caseLevel, null)
    };

    [Fact]
    public void KeepsTheLevelAndTheTimeWhenTheCaseWasReportedLast()
    {
        var (memory, settings) = Create();
        Assert.Null(memory.Update(State(null), Address, Start).Battery.LastCaseLevel);
        Assert.Equal(0, _saves);

        var live = memory.Update(State(80), Address, Start);
        Assert.Equal((80, null, null), (live.Battery.CaseLevel, live.Battery.LastCaseLevel, live.Battery.LastCaseSeen));
        memory.Update(State(80), Address, Start.AddMinutes(1));
        Assert.Equal(1, _saves);

        // The earbuds stayed in the case for half an hour, so the age counts from its end.
        DateTimeOffset taken = Start.AddMinutes(30);
        var last = memory.Update(State(null), Address, taken);
        Assert.Equal((null, 80, taken.ToUnixTimeMilliseconds()), (last.Battery.CaseLevel, last.Battery.LastCaseLevel, last.Battery.LastCaseSeen));

        // Another pair does not get it, and a restart keeps it.
        Assert.Null(memory.Update(State(null), "AA:BB:CC:00:00:00", taken).Battery.LastCaseLevel);
        var loaded = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        last = new CaseBatteryMemory(loaded, () => { }).Update(State(null), Address.ToLowerInvariant(), taken.AddDays(1));
        Assert.Equal((80, taken.ToUnixTimeMilliseconds()), (last.Battery.LastCaseLevel, last.Battery.LastCaseSeen));
    }

    [Fact]
    public void DisconnectingEndsTheReport()
    {
        var (memory, _) = Create();
        memory.Update(State(55), Address, Start);
        memory.Update(State(null, connected: false), Address, Start.AddHours(1));
        Assert.Equal(Start.AddHours(1).ToUnixTimeMilliseconds(), memory.Update(State(null), Address, Start.AddHours(5)).Battery.LastCaseSeen);
    }

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(-5, "just now")]
    [InlineData(1, "1 min ago")]
    [InlineData(59, "59 min ago")]
    [InlineData(125, "2 h ago")]
    [InlineData(1440, "1 day ago")]
    [InlineData(4320, "3 days ago")]
    public void TellsHowLongAgo(int minutes, string expected) =>
        Assert.Equal(expected, CaseBatteryMemory.Age(Start.ToUnixTimeMilliseconds(), Start.AddMinutes(minutes)));
}
