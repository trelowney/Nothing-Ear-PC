namespace EarPC.Bluetooth;

/// <summary>
/// Edge-trigger, manual-disconnect suppression, and cooldown state machine for background
/// remembered-device auto-connect. Kept pure C# for deterministic cross-platform unit testing.
/// </summary>
public sealed class AutoConnectStateTracker
{
    public static readonly TimeSpan DefaultCooldownWindow = TimeSpan.FromSeconds(20);

    private readonly object _sync = new();
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _cooldownWindow;
    private readonly Dictionary<string, bool> _wasConnectedByMonitor = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _cooldowns = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _suppressedAddresses = new(StringComparer.OrdinalIgnoreCase);

    public AutoConnectStateTracker(Func<DateTime>? utcNow = null, TimeSpan? cooldownWindow = null)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _cooldownWindow = cooldownWindow ?? DefaultCooldownWindow;
    }

    public bool ShouldAttempt(string bluetoothAddress, bool isCurrentlyConnected, out bool needsSettleDelay)
    {
        needsSettleDelay = false;
        if (string.IsNullOrWhiteSpace(bluetoothAddress))
        {
            return false;
        }

        var addr = bluetoothAddress.Trim();
        lock (_sync)
        {
            if (!isCurrentlyConnected)
            {
                _suppressedAddresses.Remove(addr);
                _wasConnectedByMonitor[addr] = false;
                return false;
            }

            var wasConnected = _wasConnectedByMonitor.TryGetValue(addr, out var prev) && prev;
            _wasConnectedByMonitor[addr] = true;

            if (_suppressedAddresses.Contains(addr))
            {
                return false;
            }

            if (_cooldowns.TryGetValue(addr, out var lastAttempt) &&
                (_utcNow() - lastAttempt) < _cooldownWindow)
            {
                return false;
            }

            needsSettleDelay = !wasConnected;
            return true;
        }
    }

    public void MarkAttempted(string bluetoothAddress)
    {
        if (!string.IsNullOrWhiteSpace(bluetoothAddress))
        {
            lock (_sync)
            {
                _cooldowns[bluetoothAddress.Trim()] = _utcNow();
            }
        }
    }

    /// <summary>Allows the next attempt at once; the waiting time is only for repeated failures.</summary>
    public void ClearCooldowns()
    {
        lock (_sync)
        {
            _cooldowns.Clear();
        }
    }

    public void SuppressUntilDisconnect(string bluetoothAddress)
    {
        if (!string.IsNullOrWhiteSpace(bluetoothAddress))
        {
            lock (_sync)
            {
                _suppressedAddresses.Add(bluetoothAddress.Trim());
            }
        }
    }

    public void ClearSuppression(string bluetoothAddress)
    {
        if (!string.IsNullOrWhiteSpace(bluetoothAddress))
        {
            lock (_sync)
            {
                _suppressedAddresses.Remove(bluetoothAddress.Trim());
            }
        }
    }
}
