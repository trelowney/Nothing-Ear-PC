using EarPC.Bluetooth;
using EarPC.Linux.Core;
using Xunit;

namespace EarPC.Linux.Tests;

public sealed class PactlVolumeTests
{
    private const string Sinks = """
        Sink #54
        	State: SUSPENDED
        	Name: alsa_output.pci-0000_00_1f.3.analog-stereo
        	Description: Built-in Audio Analog Stereo
        	Mute: yes
        	Volume: front-left: 16384 /  25% / -36.12 dB,   front-right: 16384 /  25% / -36.12 dB
        	        balance 0.00
        	Base Volume: 65536 / 100% / 0.00 dB

        Sink #91
        	State: RUNNING
        	Name: bluez_output.AA_BB_CC_11_22_33.1
        	Description: Nothing Ear
        	Mute: no
        	Volume: front-left: 40632 /  62% / -12.46 dB,   front-right: 40632 /  62% / -12.46 dB
        	        balance 0.00
        	Base Volume: 65536 / 100% / 0.00 dB
        """;

    [Fact]
    public void FindsOnlyTheHeadphones()
    {
        Assert.Equal(("bluez_output.AA_BB_CC_11_22_33.1", new VolumeState(62, false)), PactlVolumeControl.Parse(Sinks, "aa:bb:cc:11:22:33"));
        Assert.Null(PactlVolumeControl.Parse(Sinks, "AA:BB:CC:00:00:00"));
        Assert.Null(PactlVolumeControl.Parse(Sinks, ""));
        Assert.Null(PactlVolumeControl.Parse("", "AA:BB:CC:11:22:33"));
    }

    [Fact]
    public void ReadsMuteAndLimitsAmplifiedVolume()
    {
        const string pulse = "Sink #2\n\tName: bluez_sink.AA_BB_CC_11_22_33.a2dp_sink\n\tMute: yes\n\tVolume: mono: 98304 / 150% / 10.57 dB\n\tBase Volume: 65536 / 100%\n";
        Assert.Equal(("bluez_sink.AA_BB_CC_11_22_33.a2dp_sink", new VolumeState(100, true)), PactlVolumeControl.Parse(pulse, "AA-BB-CC-11-22-33"));
    }
}
