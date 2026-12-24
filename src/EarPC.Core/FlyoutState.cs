using System.Text.Json.Serialization;

namespace EarPC.Bluetooth;

public sealed record FlyoutOption(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("name")] string Name);

public sealed record FlyoutEqMode(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("isActive")] bool IsActive);

public sealed record FlyoutDualDevice(
    [property: JsonPropertyName("mac")] string Mac,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("isConnected")] bool IsConnected,
    [property: JsonPropertyName("isSelf")] bool IsSelf);

public sealed record FlyoutBatteryState(
    [property: JsonPropertyName("isStereo")] bool IsStereo,
    [property: JsonPropertyName("left")] int? Left,
    [property: JsonPropertyName("right")] int? Right,
    [property: JsonPropertyName("caseLevel")] int? CaseLevel,
    [property: JsonPropertyName("stereo")] int? Stereo,
    // Filled in by CaseBatteryMemory while the earbuds do not report the case; the time is in Unix milliseconds.
    [property: JsonPropertyName("lastCaseLevel")] int? LastCaseLevel = null,
    [property: JsonPropertyName("lastCaseSeen")] long? LastCaseSeen = null);

public sealed record FlyoutAncState(
    [property: JsonPropertyName("supported")] bool Supported,
    [property: JsonPropertyName("hasTransparency")] bool HasTransparency,
    [property: JsonPropertyName("hasStrength")] bool HasStrength,
    [property: JsonPropertyName("hasMid")] bool HasMid,
    [property: JsonPropertyName("hasAdaptive")] bool HasAdaptive,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("strength")] string Strength);

public sealed record FlyoutBassState(
    [property: JsonPropertyName("supported")] bool Supported,
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("threeStage")] bool ThreeStage,
    [property: JsonPropertyName("level")] int Level,
    [property: JsonPropertyName("minLevel")] int MinLevel,
    [property: JsonPropertyName("maxLevel")] int MaxLevel);

public sealed record FlyoutQuickSettingsState(
    [property: JsonPropertyName("inEarSupported")] bool InEarSupported,
    [property: JsonPropertyName("inEarEnabled")] bool InEarEnabled,
    [property: JsonPropertyName("lowLatencySupported")] bool LowLatencySupported,
    [property: JsonPropertyName("lowLatencyEnabled")] bool LowLatencyEnabled,
    [property: JsonPropertyName("spatialAudioSupported")] bool SpatialAudioSupported,
    [property: JsonPropertyName("spatialAudioIndex")] int SpatialAudioIndex,
    [property: JsonPropertyName("spatialAudioName")] string SpatialAudioName,
    [property: JsonPropertyName("spatialAudioOptions")] IReadOnlyList<FlyoutOption> SpatialAudioOptions,
    [property: JsonPropertyName("dualConnectSupported")] bool DualConnectSupported,
    [property: JsonPropertyName("dualConnectEnabled")] bool DualConnectEnabled,
    [property: JsonPropertyName("dualConnectDevices")] IReadOnlyList<FlyoutDualDevice> DualConnectDevices,
    [property: JsonPropertyName("findBudsSupported")] bool FindBudsSupported,
    [property: JsonPropertyName("isRinging")] bool IsRinging);

public sealed record FlyoutEqualizerState(
    [property: JsonPropertyName("supported")] bool Supported,
    [property: JsonPropertyName("modes")] IReadOnlyList<FlyoutEqMode> Modes,
    [property: JsonPropertyName("advancedIndex")] int? AdvancedIndex = null,
    [property: JsonPropertyName("advancedBands")] IReadOnlyList<EqBand>? AdvancedBands = null);

public sealed record FlyoutState(
    [property: JsonPropertyName("isConnected")] bool IsConnected,
    [property: JsonPropertyName("deviceName")] string DeviceName,
    [property: JsonPropertyName("modelBase")] string ModelBase,
    [property: JsonPropertyName("firmware")] string Firmware,
    [property: JsonPropertyName("battery")] FlyoutBatteryState Battery,
    [property: JsonPropertyName("anc")] FlyoutAncState Anc,
    [property: JsonPropertyName("bass")] FlyoutBassState Bass,
    [property: JsonPropertyName("quickSettings")] FlyoutQuickSettingsState QuickSettings,
    [property: JsonPropertyName("equalizer")] FlyoutEqualizerState Equalizer,
    // Filled in by ShortDropMemory; the name and battery are then the last known ones.
    [property: JsonPropertyName("isReconnecting")] bool IsReconnecting = false)
{
    public static FlyoutState Disconnected { get; } = new(
        IsConnected: false,
        DeviceName: "Nothing Ear (PC)",
        ModelBase: "",
        Firmware: "",
        Battery: new FlyoutBatteryState(false, null, null, null, null),
        Anc: new FlyoutAncState(false, false, false, false, false, "off", "high"),
        Bass: new FlyoutBassState(false, false, false, 1, 1, 5),
        QuickSettings: new FlyoutQuickSettingsState(
            false, false,
            false, false,
            false, 0, "Off", [],
            false, false, [],
            false, false),
        Equalizer: new FlyoutEqualizerState(false, []));
}

public static class TrayFlyoutPositioner
{
    public static (double Left, double Top) ComputePosition(
        double anchorX,
        double anchorY,
        double flyoutWidth,
        double flyoutHeight,
        double workLeft,
        double workTop,
        double workRight,
        double workBottom,
        double margin = 12)
    {
        double preferredLeft = anchorX - (flyoutWidth / 2.0);
        double left = Math.Clamp(preferredLeft, workLeft + margin, Math.Max(workLeft + margin, workRight - flyoutWidth - margin));

        // Prefer opening just above bottom taskbar; clamp within work area if taskbar is at top/side
        double preferredTop = workBottom - flyoutHeight - margin;
        if (anchorY < workTop + (workBottom - workTop) * 0.25)
        {
            preferredTop = workTop + margin;
        }
        double top = Math.Clamp(preferredTop, workTop + margin, Math.Max(workTop + margin, workBottom - flyoutHeight - margin));

        return (left, top);
    }
}
