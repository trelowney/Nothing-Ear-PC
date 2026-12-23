using System.Text.Json;
using System.Text.Json.Serialization;

namespace EarPC.Bluetooth;

public sealed record EqBand(
    [property: JsonPropertyName("frequency")] double Frequency,
    [property: JsonPropertyName("gain")] double Gain,
    [property: JsonPropertyName("quality")] double Quality);

public sealed class EqProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<EqBand> Bands { get; set; } = EqProfileFormat.FlatBands();

    public override string ToString() => Name;
}

/// <summary>
/// Validation plus JSON import/export for saved 8-band equalizer profiles.
/// </summary>
public static class EqProfileFormat
{
    public const double MinGain = -6;
    public const double MaxGain = 6;
    public const double MinQuality = 0.1;
    public const double MaxQuality = 10;
    private const string FormatId = "nothing-ear-pc-eq";
    private const int MaxImportChars = 1_000_000;

    /// <summary>Default centre and allowed range of each band, matching the device's fixed 8-band layout.</summary>
    public static readonly IReadOnlyList<(double Center, double Min, double Max)> BandRanges =
    [
        (55, 20, 99), (110, 100, 199), (220, 200, 399), (440, 400, 999),
        (1320, 1000, 2999), (3300, 3000, 5999), (6600, 6000, 11999), (13200, 12000, 20000)
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static List<EqBand> FlatBands() => BandRanges.Select(r => new EqBand(r.Center, 0, 1)).ToList();

    /// <summary>Returns bands safe to send to the earbuds, or null when the layout does not match.</summary>
    public static List<EqBand>? Normalize(IReadOnlyList<EqBand>? bands)
    {
        if (bands is null || bands.Count != BandRanges.Count)
        {
            return null;
        }

        var result = new List<EqBand>(bands.Count);
        for (int i = 0; i < bands.Count; i++)
        {
            EqBand? b = bands[i];
            if (b is null || !double.IsFinite(b.Frequency) || !double.IsFinite(b.Gain) || !double.IsFinite(b.Quality))
            {
                return null;
            }
            result.Add(new EqBand(
                Math.Clamp(b.Frequency, BandRanges[i].Min, BandRanges[i].Max),
                Math.Clamp(b.Gain, MinGain, MaxGain),
                Math.Clamp(b.Quality, MinQuality, MaxQuality)));
        }
        return result;
    }

    public static bool BandsEqual(IReadOnlyList<EqBand>? a, IReadOnlyList<EqBand>? b)
    {
        if (a is null || b is null || a.Count != b.Count)
        {
            return false;
        }
        for (int i = 0; i < a.Count; i++)
        {
            // The device stores 32-bit floats, so compare with a tolerance.
            if (Math.Abs(a[i].Frequency - b[i].Frequency) > 0.5 ||
                Math.Abs(a[i].Gain - b[i].Gain) > 0.01 ||
                Math.Abs(a[i].Quality - b[i].Quality) > 0.01)
            {
                return false;
            }
        }
        return true;
    }

    public static string Export(IEnumerable<EqProfile> profiles) =>
        JsonSerializer.Serialize(new EqFile
        {
            Format = FormatId,
            Version = 1,
            Profiles = profiles.Select(p => new EqFileEntry { Name = p.Name, Bands = p.Bands }).ToList()
        }, JsonOptions);

    public static bool TryImport(string? json, out List<EqProfile> profiles)
    {
        profiles = [];
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxImportChars)
        {
            return false;
        }

        try
        {
            EqFile? file = JsonSerializer.Deserialize<EqFile>(json, JsonOptions);
            if (file?.Format != FormatId || file.Profiles is null)
            {
                return false;
            }

            foreach (EqFileEntry? entry in file.Profiles)
            {
                if (Normalize(entry?.Bands) is not { } bands)
                {
                    profiles = [];
                    return false;
                }
                string name = string.IsNullOrWhiteSpace(entry!.Name) ? "EQ" : entry.Name.Trim();
                profiles.Add(new EqProfile { Name = name.Length > 60 ? name[..60] : name, Bands = bands });
            }
            return profiles.Count > 0;
        }
        catch (JsonException)
        {
            profiles = [];
            return false;
        }
    }

    public static string UniqueName(string desired, IEnumerable<string> existing)
    {
        var taken = new HashSet<string>(existing, StringComparer.CurrentCultureIgnoreCase);
        if (!taken.Contains(desired))
        {
            return desired;
        }
        for (int n = 2; ; n++)
        {
            string candidate = $"{desired} {n}";
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private sealed class EqFile
    {
        public string? Format { get; set; }
        public int Version { get; set; }
        public List<EqFileEntry>? Profiles { get; set; }
    }

    private sealed class EqFileEntry
    {
        public string? Name { get; set; }
        public List<EqBand>? Bands { get; set; }
    }
}
