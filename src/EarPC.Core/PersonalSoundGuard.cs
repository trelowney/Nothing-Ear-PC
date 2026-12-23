namespace EarPC.Bluetooth;

public enum PersonalSoundAction { None, Restore, Restored, GaveUp }

/// <summary>
/// Notices when the personal sound profile turns off without the user asking for it in this app.
/// The expected value is kept per headphones by the caller, so a change made while the app was closed is noticed too.
/// </summary>
public sealed class PersonalSoundGuard(IDictionary<string, bool> expected)
{
    public const int MaxAttempts = 3;
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);

    private int _attempts;
    private bool _restoring;
    private bool _gaveUp;
    private DateTime _ignoreReportsUntil;

    /// <summary>A new connection gets a fresh set of attempts.</summary>
    public void Reset()
    {
        _attempts = 0;
        _restoring = false;
        _gaveUp = false;
        _ignoreReportsUntil = default;
    }

    public void UserChanged(string device, bool enabled, DateTime now)
    {
        Reset();
        expected[device] = enabled;
        // A reading requested before the change may still arrive with the old value.
        _ignoreReportsUntil = now + SettleTime;
    }

    public PersonalSoundAction DeviceReported(string device, bool enabled, bool guardEnabled, DateTime now, bool ldac = false)
    {
        if (now < _ignoreReportsUntil)
        {
            return PersonalSoundAction.None;
        }

        if (enabled)
        {
            expected[device] = true;
            bool restored = _restoring;
            _restoring = false;
            return restored ? PersonalSoundAction.Restored : PersonalSoundAction.None;
        }

        if (!guardEnabled)
        {
            expected[device] = false;
            _restoring = false;
            return PersonalSoundAction.None;
        }

        if (!expected.TryGetValue(device, out bool wanted) || !wanted || _gaveUp)
        {
            return PersonalSoundAction.None;
        }

        if (ldac && _attempts >= 1)
        {
            // The headphones may refuse the profile during LDAC. Wait until it ends instead of fighting them.
            _restoring = false;
            return PersonalSoundAction.None;
        }

        if (_attempts >= MaxAttempts)
        {
            _gaveUp = true;
            _restoring = false;
            return PersonalSoundAction.GaveUp;
        }

        _attempts++;
        _restoring = true;
        _ignoreReportsUntil = now + SettleTime;
        return PersonalSoundAction.Restore;
    }
}
