namespace EarPC.Bluetooth;

/// <summary>
/// What the Alternative A2DP Driver is sending to the headphones right now, decoded from the values it publishes in
/// HKLM\SYSTEM\CurrentControlSet\Services\AltA2DP\Parameters\Devices\Current\&lt;address&gt;. Unknown values stay null.
/// </summary>
public sealed record A2dpStatus(string Codec, int? BitrateKbps, double? SamplingKhz, int? Bits, string? ChannelMode, bool IsReduced)
{
    public const string DevicesKey = @"SYSTEM\CurrentControlSet\Services\AltA2DP\Parameters\Devices\Current";

    /// <summary>"3C:B0:ED:12:34:56" to the driver's "00003cb0ed123456", or null for anything that is not an address.</summary>
    public static string? KeyName(string? address)
    {
        string hex = new((address ?? "").Where(c => c is not (':' or '-')).ToArray());
        return hex.Length == 12 && hex.All(char.IsAsciiHexDigit) ? "0000" + hex.ToLowerInvariant() : null;
    }

    /// <summary>Returns null when no stream is open or the codec is unknown.</summary>
    public static A2dpStatus? Decode(Func<string, int?> read)
    {
        if (read("Opened") is not > 0)
        {
            return null;
        }

        int? kbps = read("Bitrate") is int bps and > 0 ? (int)Math.Round(bps / 1000.0) : null;
        // Rates and channels use the bit order of the codecs' own capability fields.
        switch (read("Codec"))
        {
            case 1:
                return new A2dpStatus("SBC", kbps, Rate(read("SbcSamplingFrequency"), 2, 1), 16,
                    read("SbcChannelMode") switch { 1 => "Joint Stereo", 2 => "Stereo", 4 => "Dual Channel", 8 => "Mono", _ => null }, false);
            case 2:
                return new A2dpStatus("AAC", kbps, Rate(read("AacSamplingFrequency"), 16, 8), 16,
                    read("AacChannelMode") switch { 4 => "Stereo", 8 => "Mono", _ => null }, false);
            case 4:
                double? khz = read("LdacSamplingFrequency") switch { 32 => 44.1, 16 => 48, 8 => 88.2, 4 => 96, _ => null };
                // Quality 0/1/2 = HQ/SQ/MQ; at 44.1 and 88.2 kHz the real rates are 909/606/303 kbps.
                int? target = read("LdacEqmid") switch { 0 => 909, 1 => 606, 2 => 303, _ => null };
                return new A2dpStatus("LDAC", kbps, khz,
                    read("LdacSampleFormat") switch { 1 => 16, 2 => 24, _ => null },
                    read("LdacChannelMode") switch { 1 => "Stereo", 2 => "Dual Channel", 4 => "Mono", _ => null },
                    kbps < target);
            default:
                return null;
        }
    }

    private static double? Rate(int? value, int bit441, int bit48) =>
        value == bit441 ? 44.1 : value == bit48 ? 48 : null;

    public string Summary => BitrateKbps is int k ? $"{Codec} · {k} kbps" : Codec;

    public string Details => string.Join(" · ", new[]
    {
        Codec,
        BitrateKbps is int k ? $"{k} kbps" : null,
        SamplingKhz is double f ? $"{f:0.#} kHz" : null,
        Bits is int b ? $"{b} bit" : null,
        ChannelMode
    }.Where(p => p is not null));
}
