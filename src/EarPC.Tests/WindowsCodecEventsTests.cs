using System.Buffers.Binary;
using System.Text;
using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class WindowsCodecEventsTests
{
    private const string Address = "3C:B0:ED:12:34:56";
    private const ulong Number = 0x3CB0ED123456;

    // The field types are those of BthA2dp.sys in Windows 11.
    private const byte U8 = 4, U16 = 6, I32 = 7, U32 = 8, I64 = 9, U64 = 10, Bool = 13, Hex64 = 21;

    private readonly WindowsCodecEvents _events = new();

    private static (byte[] Schema, byte[] Data) Event(string name, params (string Name, byte Type, ulong Value)[] fields)
    {
        var schema = new List<byte> { 0, 0, 0 };
        var data = new List<byte>();
        schema.AddRange([.. Encoding.UTF8.GetBytes(name), 0]);
        foreach (var (field, type, value) in fields.Prepend(("PartA_PrivTags", U64, 16779264UL)))
        {
            schema.AddRange([.. Encoding.UTF8.GetBytes(field), 0, type]);
            byte[] bytes = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
            data.AddRange(bytes.Take(type switch { U8 => 1, U16 => 2, I32 or U32 or Bool => 4, _ => 8 }));
        }
        byte[] result = [.. schema];
        BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)result.Length);
        return (result, [.. data]);
    }

    private void Send(string name, params (string Name, byte Type, ulong Value)[] fields)
    {
        var (schema, data) = Event(name, fields);
        _events.Handle(schema, data);
    }

    private void Configure(ulong codec, ulong vendor = 0, ulong vendorCodec = 0, ulong result = 0, ulong address = Number) =>
        Send("AvdtpSetConfigInfo", ("AvdtpActivity", U32, 20), ("AcceptorStreamEndPointID", U8, 52), ("ResultCode", U8, result),
            ("A2dpStandardCodecId", U8, codec), ("A2dpVendorId", U32, vendor), ("A2dpVendorCodecId", U16, vendorCodec),
            ("SampleRate", I32, 44100), ("ChannelCount", I32, 2), ("BTDeviceAddressRemote", U64, address));

    private void Status(ulong connected, ulong open) =>
        Send("A2dpUpdateConnectionStatus", ("A2dpIsConnected", Bool, connected), ("A2dpIsSepOpen", Bool, open), ("BTDeviceAddress", U64, Number));

    private void StreamEnded(ulong codec, ulong sink = 0) =>
        Send("A2dpStreaming", ("L2capChannelHandleSessionId", Hex64, 7), ("DurationInMilliseconds", I64, 5000), ("A2dpStandardCodecId", U8, codec),
            ("A2dpVendorId", U32, 0), ("A2dpVendorCodecId", U16, 0), ("A2dpIsSink", Bool, sink), ("BTDeviceAddress", U64, Number));

    [Fact]
    public void Sbc_MatchesARecordedConnection()
    {
        // Values recorded from real headphones on Windows 11, with another address.
        Configure(codec: 0);
        Send("A2dpSetSbcBitrate", ("A2dpSbcBitRate", I64, 260000), ("A2dpSbcBitPool", I64, 39), ("A2dpSbcChannelMode", I64, 3), ("BTDeviceAddress", U64, Number));
        Status(connected: 0, open: 1);
        Status(connected: 1, open: 1);

        Assert.Equal(new A2dpStatus("SBC", 260, 44.1, null, "Joint Stereo", false), _events.Read(Address));
        Assert.Null(_events.Read("3C:B0:ED:12:34:57"));
        Assert.Null(_events.Read(null));

        Status(connected: 0, open: 0);
        Assert.Null(_events.Read(Address));
    }

    [Fact]
    public void Aac_TakesTheBitrateOfTheHeadphonesJustConfigured()
    {
        Configure(codec: 2);
        Send("A2dpSetAacBitrate", ("AacBitrate", I32, 256000), ("AacMtu", I32, 895), ("AacL2capSize", I32, 895), ("AacSamplingFrequency", I32, 44100), ("AacNumChannels", I32, 2));
        Assert.Equal(new A2dpStatus("AAC", 256, 44.1, null, "Stereo", false), _events.Read(Address));

        // Other headphones on SBC: a stray AAC value belongs to nobody.
        Configure(codec: 0, address: 1);
        Send("A2dpSetAacBitrate", ("AacBitrate", I32, 128000));
        Assert.Equal(256, _events.Read(Address)!.BitrateKbps);
    }

    [Theory]
    [InlineData(0x4F, 0x01, "aptX")]
    [InlineData(0xD7, 0xAD, "aptX Adaptive")]
    [InlineData(0x12D, 0xAA, "LDAC")]
    [InlineData(0x1234, 0x01, null)]
    public void VendorCodecs(ulong vendor, ulong codec, string? expected)
    {
        Configure(0xFF, vendor, codec);
        Assert.Equal(expected, _events.Read(Address)?.Codec);
    }

    [Fact]
    public void EndOfAStream_TellsTheCodecOfHeadphonesConnectedEarlier()
    {
        StreamEnded(codec: 2, sink: 1);
        Assert.Null(_events.Read(Address));
        StreamEnded(codec: 2);
        Assert.Equal("AAC", _events.Read(Address)!.Summary);
    }

    [Fact]
    public void EndOfAStream_KeepsWhatIsAlreadyKnown()
    {
        Configure(codec: 0);
        StreamEnded(codec: 0);
        Assert.Equal(44.1, _events.Read(Address)!.SamplingKhz);
    }

    [Fact]
    public void RefusedOrBrokenEvents_AreIgnored()
    {
        Configure(codec: 0, result: 1);
        Assert.Null(_events.Read(Address));

        var (schema, data) = Event("AvdtpSetConfigInfo", ("A2dpStandardCodecId", U8, 0), ("BTDeviceAddressRemote", U64, Number));
        for (int i = 0; i < schema.Length; i++)
        {
            _events.Handle(schema.AsSpan(0, i), data);
        }
        for (int i = 0; i < data.Length; i++)
        {
            _events.Handle(schema, data.AsSpan(0, i));
        }
        Assert.Null(_events.Read(Address));
        _events.Handle(schema, data);
        Assert.Equal("SBC", _events.Read(Address)!.Codec);
    }
}
