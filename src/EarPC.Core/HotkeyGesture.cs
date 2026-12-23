namespace EarPC.Bluetooth;

/// <summary>A global shortcut such as "Ctrl+Alt+A", stored as text and registered as Win32 modifiers + virtual key.</summary>
public sealed record HotkeyGesture(uint Modifiers, uint VirtualKey)
{
    public const uint Alt = 1, Control = 2, Shift = 4, Win = 8;

    private static readonly Dictionary<string, uint> Keys = BuildKeys();
    private static readonly Dictionary<uint, string> Names = Keys.ToDictionary(k => k.Value, k => k.Key);

    public override string ToString()
    {
        var parts = new List<string>();
        if ((Modifiers & Control) != 0) parts.Add("Ctrl");
        if ((Modifiers & Alt) != 0) parts.Add("Alt");
        if ((Modifiers & Shift) != 0) parts.Add("Shift");
        if ((Modifiers & Win) != 0) parts.Add("Win");
        parts.Add(Names.GetValueOrDefault(VirtualKey, "?"));
        return string.Join('+', parts);
    }

    /// <summary>Plain typing keys need Ctrl, Alt or Win; function keys may be used alone.</summary>
    public static HotkeyGesture? Create(uint modifiers, uint virtualKey)
    {
        bool isFunctionKey = virtualKey is >= 0x70 and <= 0x87;
        return Names.ContainsKey(virtualKey) && ((modifiers & (Control | Alt | Win)) != 0 || isFunctionKey)
            ? new HotkeyGesture(modifiers & 0xF, virtualKey)
            : null;
    }

    public static bool TryParse(string? text, out HotkeyGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        uint mods = 0, key = 0;
        foreach (string part in text.Split('+', StringSplitOptions.TrimEntries))
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL": mods |= Control; break;
                case "ALT": mods |= Alt; break;
                case "SHIFT": mods |= Shift; break;
                case "WIN": mods |= Win; break;
                default:
                    if (key != 0 || !Keys.TryGetValue(part, out key))
                    {
                        return false;
                    }
                    break;
            }
        }
        gesture = key == 0 ? null : Create(mods, key);
        return gesture is not null;
    }

    private static Dictionary<string, uint> BuildKeys()
    {
        var map = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        for (char c = 'A'; c <= 'Z'; c++) map[c.ToString()] = c;
        for (char c = '0'; c <= '9'; c++) map[c.ToString()] = c;
        for (uint i = 1; i <= 24; i++) map[$"F{i}"] = 0x6F + i;
        for (uint i = 0; i <= 9; i++) map[$"Num{i}"] = 0x60 + i;
        map["Space"] = 0x20;
        map["PageUp"] = 0x21;
        map["PageDown"] = 0x22;
        map["End"] = 0x23;
        map["Home"] = 0x24;
        map["Left"] = 0x25;
        map["Up"] = 0x26;
        map["Right"] = 0x27;
        map["Down"] = 0x28;
        map["Insert"] = 0x2D;
        return map;
    }
}

public static class HotkeyActions
{
    public const string CycleAnc = "cycleAnc";
    public const string AncOn = "ancOn";
    public const string Transparency = "transparency";
    public const string AncOff = "ancOff";
    public const string ToggleBass = "toggleBass";
    public const string ToggleLowLatency = "toggleLowLatency";
    public const string NextEqProfile = "nextEqProfile";
    public const string ToggleFlyout = "toggleFlyout";

    /// <summary>Every bindable action with its English label (also the translation key) and default shortcut.</summary>
    public static readonly IReadOnlyList<(string Id, string Label, string Default)> All =
    [
        (CycleAnc, "Cycle noise control", "Ctrl+Alt+A"),
        (AncOn, "Noise cancellation on", ""),
        (Transparency, "Transparency on", ""),
        (AncOff, "Noise control off", ""),
        (ToggleBass, "Toggle bass enhancement", "Ctrl+Alt+B"),
        (ToggleLowLatency, "Toggle low latency", ""),
        (NextEqProfile, "Next saved EQ profile", ""),
        (ToggleFlyout, "Open or close the tray panel", "Ctrl+Alt+F")
    ];

    /// <summary>A stored empty string means the user removed the shortcut; a missing key means the default.</summary>
    public static string Resolve(IReadOnlyDictionary<string, string>? stored, string id) =>
        stored is not null && stored.TryGetValue(id, out string? text)
            ? text ?? ""
            : All.First(a => a.Id == id).Default;
}
