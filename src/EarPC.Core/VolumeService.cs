namespace EarPC.Bluetooth;

public sealed record VolumeState(int Percent, bool Muted);

/// <summary>System volume of the headphones' own sound output, found by their Bluetooth address.</summary>
public interface IVolumeControl
{
    /// <summary>Null when the headphones are not a sound output of this computer right now.</summary>
    VolumeState? Read(string address);
    /// <summary>Null leaves the value as it is.</summary>
    void Write(string address, int? percent, bool? muted);
}

/// <summary>
/// Talks to the system in the background, one call at a time. While a slider moves, only its newest value is written.
/// </summary>
public sealed class VolumeService(IVolumeControl control, Func<string?> address, Action<VolumeState?> changed, Action<string> error)
{
    private readonly object _lock = new();
    private int? _percent;
    private bool? _muted;
    private bool _refresh, _running;
    private string? _lastError;

    /// <summary>Reads the volume and reports it, unless the user is changing it at that moment.</summary>
    public void Refresh() => Queue(() => _refresh = true);

    /// <summary>Like in the system, turning the volume up ends mute.</summary>
    public void SetPercent(int percent) => Queue(() =>
    {
        _percent = Math.Clamp(percent, 0, 100);
        if (percent > 0)
        {
            _muted = false;
        }
    });

    public void SetMuted(bool muted) => Queue(() => _muted = muted);

    private void Queue(Action change)
    {
        lock (_lock)
        {
            change();
            if (_running)
            {
                return;
            }
            _running = true;
        }
        _ = Task.Run(Work);
    }

    private void Work()
    {
        while (true)
        {
            int? percent;
            bool? muted;
            lock (_lock)
            {
                (percent, muted) = (_percent, _muted);
                if (percent is null && muted is null && !_refresh)
                {
                    _running = false;
                    return;
                }
                (_percent, _muted, _refresh) = (null, null, false);
            }

            VolumeState? state = null;
            try
            {
                if (address() is { Length: > 0 } target)
                {
                    if (percent is not null || muted is not null)
                    {
                        control.Write(target, percent, muted);
                    }
                    state = control.Read(target);
                }
                _lastError = null;
            }
            catch (Exception ex)
            {
                // The panel asks every second, so the same problem is reported once.
                if (ex.Message != _lastError)
                {
                    error(_lastError = ex.Message);
                }
            }

            lock (_lock)
            {
                if (_percent is not null || _muted is not null)
                {
                    continue;
                }
            }
            changed(state);
        }
    }
}
