using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace EarPC.Bluetooth;

/// <summary>
/// Learns the codec from the events of the Windows Bluetooth audio driver (BthA2dp). The driver reports it when
/// headphones connect and again when a stream ends, so the values are the agreed ones, not a live measurement.
/// Microsoft does not document these events: anything unexpected is ignored.
/// </summary>
public sealed class WindowsCodecEvents
{
    public static readonly Guid Provider = new("8776ad1e-5022-4451-a566-f47e708b9075");

    private readonly ConcurrentDictionary<ulong, A2dpStatus> _status = new();
    private ulong _lastConfigured;

    public A2dpStatus? Read(string? address) =>
        A2dpStatus.KeyName(address) is { } name
        && _status.TryGetValue(ulong.Parse(name, NumberStyles.HexNumber, CultureInfo.InvariantCulture), out A2dpStatus? status)
            ? status : null;

    /// <summary>Takes one event: its TraceLogging description and its data. Called from one thread.</summary>
    public void Handle(ReadOnlySpan<byte> schema, ReadOnlySpan<byte> data)
    {
        if (Parse(schema, data) is not var (name, fields))
        {
            return;
        }
        ulong address = fields.GetValueOrDefault("BTDeviceAddress", fields.GetValueOrDefault("BTDeviceAddressRemote"));
        switch (name)
        {
            case "AvdtpSetConfigInfo" when address != 0 && fields.GetValueOrDefault("ResultCode") == 0:
                _lastConfigured = address;
                if (Codec(fields) is { } configured)
                {
                    _status[address] = new A2dpStatus(configured, null, Khz(fields.GetValueOrDefault("SampleRate")), null,
                        Channels(fields.GetValueOrDefault("ChannelCount")), false);
                }
                else
                {
                    _status.TryRemove(address, out _);
                }
                break;

            case "A2dpSetSbcBitrate" when address != 0:
                string? mode = fields.GetValueOrDefault("A2dpSbcChannelMode", ulong.MaxValue) switch
                {
                    0 => "Mono", 1 => "Dual Channel", 2 => "Stereo", 3 => "Joint Stereo", _ => null
                };
                A2dpStatus sbc = _status.TryGetValue(address, out A2dpStatus? known) && known.Codec == "SBC"
                    ? known : new A2dpStatus("SBC", null, null, null, null, false);
                _status[address] = sbc with { BitrateKbps = Kbps(fields.GetValueOrDefault("A2dpSbcBitRate")), ChannelMode = mode ?? sbc.ChannelMode };
                break;

            // This one does not say which headphones it is about: they are the ones that were just configured.
            case "A2dpSetAacBitrate" when _status.TryGetValue(_lastConfigured, out A2dpStatus? aac) && aac.Codec == "AAC":
                _status[_lastConfigured] = aac with
                {
                    BitrateKbps = Kbps(fields.GetValueOrDefault("AacBitrate")),
                    SamplingKhz = Khz(fields.GetValueOrDefault("AacSamplingFrequency")) ?? aac.SamplingKhz
                };
                break;

            // The end of a stream: the only news about headphones that were connected before the app started.
            case "A2dpStreaming" when address != 0 && fields.GetValueOrDefault("A2dpIsSink") == 0 && Codec(fields) is { } streamed:
                if (!_status.TryGetValue(address, out A2dpStatus? current) || current.Codec != streamed)
                {
                    _status[address] = new A2dpStatus(streamed, null, null, null, null, false);
                }
                break;

            // While connecting, the stream end point is open before the headphones count as connected.
            case "A2dpUpdateConnectionStatus" when fields.GetValueOrDefault("A2dpIsConnected") == 0 && fields.GetValueOrDefault("A2dpIsSepOpen") == 0:
                _status.TryRemove(address, out _);
                break;
        }
    }

    private static string? Codec(Dictionary<string, ulong> fields) =>
        fields.TryGetValue("A2dpStandardCodecId", out ulong id) ? id switch
        {
            0 => "SBC",
            2 => "AAC",
            0xFF => (fields.GetValueOrDefault("A2dpVendorId"), fields.GetValueOrDefault("A2dpVendorCodecId")) switch
            {
                (0x4F, 0x01) => "aptX",
                (0xD7, 0x24) => "aptX HD",
                (0xD7, 0xAD) => "aptX Adaptive",
                (0x12D, 0xAA) => "LDAC",
                _ => null
            },
            _ => null
        } : null;

    private static int? Kbps(ulong bitsPerSecond) => bitsPerSecond is >= 8_000 and <= 2_000_000 ? (int)Math.Round(bitsPerSecond / 1000.0) : null;

    private static double? Khz(ulong hertz) => hertz is >= 8_000 and <= 192_000 ? hertz / 1000.0 : null;

    private static string? Channels(ulong count) => count switch { 1 => "Mono", 2 => "Stereo", _ => null };

    /// <summary>
    /// Reads the name and the whole numbers of a TraceLogging event. Null for a broken description or a field type
    /// that the events used here do not have.
    /// </summary>
    private static (string Name, Dictionary<string, ulong> Fields)? Parse(ReadOnlySpan<byte> schema, ReadOnlySpan<byte> data)
    {
        if (schema.Length < 4 || BinaryPrimitives.ReadUInt16LittleEndian(schema) is var size && (size < 4 || size > schema.Length))
        {
            return null;
        }
        schema = schema[2..size];
        if (!SkipChain(ref schema) || Text(ref schema) is not { } name)
        {
            return null;
        }
        var fields = new Dictionary<string, ulong>();
        Span<byte> value = stackalloc byte[8];
        while (!schema.IsEmpty)
        {
            if (Text(ref schema) is not { } field || schema.IsEmpty)
            {
                return null;
            }
            byte type = schema[0];
            schema = schema[1..];
            if ((type & 0x80) != 0)
            {
                // An output format, itself followed by tags when its top bit is set.
                if (schema.IsEmpty)
                {
                    return null;
                }
                bool tags = (schema[0] & 0x80) != 0;
                schema = schema[1..];
                if (tags && !SkipChain(ref schema))
                {
                    return null;
                }
            }
            int length = (type & 0x7F) switch
            {
                3 or 4 => 1,
                5 or 6 => 2,
                7 or 8 or 13 or 20 => 4,
                9 or 10 or 17 or 21 => 8,
                15 => 16,
                _ => 0
            };
            if (length == 0 || data.Length < length)
            {
                return null;
            }
            if (length <= 8)
            {
                value.Clear();
                data[..length].CopyTo(value);
                fields[field] = BinaryPrimitives.ReadUInt64LittleEndian(value);
            }
            data = data[length..];
        }
        return (name, fields);
    }

    /// <summary>Skips bytes up to and including the first one without the top bit.</summary>
    private static bool SkipChain(ref ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            if ((bytes[i] & 0x80) == 0)
            {
                bytes = bytes[(i + 1)..];
                return true;
            }
        }
        return false;
    }

    private static string? Text(ref ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        if (end < 0)
        {
            return null;
        }
        string text = Encoding.UTF8.GetString(bytes[..end]);
        bytes = bytes[(end + 1)..];
        return text;
    }
}
