namespace EarPC.Bluetooth;

/// <summary>
/// Headphones sometimes close the connection of the app and take it back a few seconds later. This keeps their
/// name and battery for that time, so that the panels do not look as if they were gone.
/// </summary>
public sealed class ShortDropMemory
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    private FlyoutState? _last;
    private DateTimeOffset? _droppedAt;

    /// <summary>Adds the last known name and battery to a disconnected state while the drop is still short.</summary>
    public FlyoutState Update(FlyoutState state, DateTimeOffset now)
    {
        if (state.IsConnected)
        {
            (_last, _droppedAt) = (state, null);
            return state;
        }
        if (_last is null)
        {
            return state;
        }
        _droppedAt ??= now;
        if (now - _droppedAt >= Window)
        {
            Forget();
            return state;
        }
        return state with { DeviceName = _last.DeviceName, Battery = _last.Battery, IsReconnecting = true };
    }

    /// <summary>True once, when the headphones did not come back in time and the panels have to be told.</summary>
    public bool HasExpired(DateTimeOffset now)
    {
        if (_droppedAt is not { } at || now - at < Window)
        {
            return false;
        }
        Forget();
        return true;
    }

    /// <summary>The user ended the connection, so nothing is coming back.</summary>
    public void Forget() => (_last, _droppedAt) = (null, null);
}
