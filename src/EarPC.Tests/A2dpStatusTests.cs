using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class A2dpStatusTests
{
    private static A2dpStatus? Decode(params (string Name, int Value)[] values) =>
        A2dpStatus.Decode(n => values.Where(v => v.Name == n).Select(v => (int?)v.Value).FirstOrDefault());

    [Fact]
    public void Ldac_MatchesValuesShownByTheDriver()
    {
        // Captured from a B171 while the driver's window showed LDAC, Stereo, 96 kHz, 24 bit, 330 kbps with HQ selected.
        var s = Decode(("Opened", 1), ("Codec", 4), ("Bitrate", 330000), ("LdacSamplingFrequency", 4),
            ("LdacSampleFormat", 2), ("LdacChannelMode", 1), ("LdacEqmid", 0));
        Assert.Equal(new A2dpStatus("LDAC", 330, 96, 24, "Stereo", true), s);
        Assert.Equal("LDAC · 330 kbps", s!.Summary);
    }

    [Theory]
    [InlineData(990000, 0, false)]
    [InlineData(909000, 0, false)]
    [InlineData(660000, 0, true)]
    [InlineData(660000, 1, false)]
    [InlineData(330000, 1, true)]
    [InlineData(330000, 2, false)]
    public void Ldac_ReportsReducedQuality(int bitrate, int quality, bool reduced) =>
        Assert.Equal(reduced, Decode(("Opened", 1), ("Codec", 4), ("Bitrate", bitrate), ("LdacEqmid", quality))!.IsReduced);

    [Fact]
    public void ClosedOrUnknown_ShowsNothing()
    {
        Assert.Null(Decode());
        Assert.Null(Decode(("Opened", 0), ("Codec", 4), ("Bitrate", 330000)));
        Assert.Null(Decode(("Opened", 1), ("Codec", 0)));
        Assert.Null(Decode(("Opened", 1), ("Codec", 99)));
    }

    [Theory]
    [InlineData("3C:B0:ED:12:34:56", "00003cb0ed123456")]
    [InlineData("3CB0ED123456", "00003cb0ed123456")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData(@"..\..\x", null)]
    public void KeyName_AcceptsOnlyAddresses(string? address, string? expected) =>
        Assert.Equal(expected, A2dpStatus.KeyName(address));
}
