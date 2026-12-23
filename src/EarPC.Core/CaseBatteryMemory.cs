using System.Text.Json;

namespace EarPC.Bluetooth;

/// <summary>
/// The earbuds report the battery of their case only while one of them is inside it. This keeps the last report
/// of each pair, so that the app can show it with its age.
/// </summary>
public sealed class CaseBatteryMemory(AppSettings settings, Action save)
{
    /// <summary>The pair whose case is being reported right now.</summary>
    private RememberedBluetoothDevice? _reported;

    /// <summary>Stores a reported level, or adds the last known one to a state without it.</summary>
    public FlyoutState Update(FlyoutState state, string? address, DateTimeOffset now)
    {
        RememberedBluetoothDevice? device = !state.IsConnected || state.Battery.IsStereo || string.IsNullOrEmpty(address) ? null
            : settings.RememberedDevices.FirstOrDefault(d => string.Equals(d.BluetoothAddress, address, StringComparison.OrdinalIgnoreCase));
        bool changed = false;
        if (_reported is not null && (_reported != device || state.Battery.CaseLevel is null))
        {
            // States come only when something changes, so the last report lasted until now.
            _reported.CaseSeenUtc = now.UtcDateTime;
            _reported = null;
            changed = true;
        }
        if (device is not null && state.Battery.CaseLevel is { } level)
        {
            changed |= device.CaseLevel != level || _reported is null;
            (device.CaseLevel, device.CaseSeenUtc, _reported) = (level, now.UtcDateTime, device);
        }
        if (changed)
        {
            save();
        }
        return device is { CaseLevel: { } last, CaseSeenUtc: { } seen } && state.Battery.CaseLevel is null
            ? state with { Battery = state.Battery with { LastCaseLevel = last, LastCaseSeen = new DateTimeOffset(DateTime.SpecifyKind(seen, DateTimeKind.Utc)).ToUnixTimeMilliseconds() } }
            : state;
    }

    /// <summary>"5 min ago". The pages have the same function in JavaScript.</summary>
    public static string Age(long seen, DateTimeOffset now)
    {
        long minutes = Math.Max(0, (now.ToUnixTimeMilliseconds() - seen) / 60000);
        return minutes < 1 ? UiText.T("just now")
            : minutes < 60 ? UiText.T("{0} min ago", minutes)
            : minutes < 1440 ? UiText.T("{0} h ago", minutes / 60)
            : minutes < 2880 ? UiText.T("1 day ago")
            : UiText.T("{0} days ago", minutes / 1440);
    }

    /// <summary>Title of the case column in the tray panels.</summary>
    public static string Title(FlyoutBatteryState battery, DateTimeOffset now) =>
        battery.LastCaseSeen is { } seen ? $"{UiText.T("Case")} · {Age(seen, now)}" : UiText.T("Case");

    /// <summary>Hands the last known level to the main page, which shows it while the earbuds report none.</summary>
    public static string PageScript(FlyoutState state) =>
        $"window.earDesktop?.setLastCase({JsonSerializer.Serialize(state.Battery.LastCaseLevel)}, {JsonSerializer.Serialize(state.Battery.LastCaseSeen)});";
}
