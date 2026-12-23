namespace EarPC.Bluetooth;

/// <summary>
/// Watches remembered headphones on Linux and macOS via a 3-second polling timer (and optional
/// immediate wakeups) to trigger background RFCOMM connection once a remembered headset connects.
/// </summary>
public sealed class RememberedConnectionMonitor : IAsyncDisposable
{
    private readonly SerialBridgeHost _serialBridge;
    private readonly Func<AppSettings> _getSettings;
    private readonly Func<bool> _canAttemptAutoConnect;
    private readonly Func<BluetoothDeviceChoice, RememberedBluetoothDevice, Task> _onAutoConnectReady;
    private readonly AutoConnectStateTracker _tracker = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 8);
    private readonly CancellationTokenSource _cts = new();

    private readonly Action<IReadOnlyDictionary<string, bool>>? _reportStatus;
    private readonly Func<bool>? _wantsStatus;
    private Task? _loopTask;

    public RememberedConnectionMonitor(
        SerialBridgeHost serialBridge,
        Func<AppSettings> getSettings,
        Func<bool> canAttemptAutoConnect,
        Func<BluetoothDeviceChoice, RememberedBluetoothDevice, Task> onAutoConnectReady,
        Action<IReadOnlyDictionary<string, bool>>? reportStatus = null,
        Func<bool>? wantsStatus = null)
    {
        _reportStatus = reportStatus;
        _wantsStatus = wantsStatus;
        _serialBridge = serialBridge;
        _getSettings = getSettings;
        _canAttemptAutoConnect = canAttemptAutoConnect;
        _onAutoConnectReady = onAutoConnectReady;
    }

    public void Start()
    {
        if (_loopTask is not null)
        {
            return;
        }

        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void NotifyDeviceDisconnectedManually(string? bluetoothAddress)
    {
        if (!string.IsNullOrWhiteSpace(bluetoothAddress))
        {
            _tracker.SuppressUntilDisconnect(bluetoothAddress);
        }
    }

    public void NotifyDeviceAuthorized(string? bluetoothAddress)
    {
        if (!string.IsNullOrWhiteSpace(bluetoothAddress))
        {
            _tracker.ClearSuppression(bluetoothAddress);
        }
    }

    /// <summary>A working connection was lost, so try again without the usual waiting time.</summary>
    public void RetryAtOnce()
    {
        _tracker.ClearCooldowns();
        WakeNow();
    }

    /// <summary>Tells which remembered headphones are connected to this computer.</summary>
    private async Task ReportStatusAsync(AppSettings settings, CancellationToken ct)
    {
        if (_reportStatus is null || _wantsStatus?.Invoke() != true || settings.RememberedDevices.Count == 0)
        {
            return;
        }
        var status = new Dictionary<string, bool>();
        foreach (string address in settings.RememberedDevices.Select(d => d.BluetoothAddress).Where(a => !string.IsNullOrWhiteSpace(a)).ToList())
        {
            try
            {
                status[address] = await _serialBridge.IsDeviceConnectedAsync(address, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                status[address] = false;
            }
        }
        _reportStatus(status);
    }

    public void WakeNow()
    {
        try
        {
            if (_wakeSignal.CurrentCount == 0)
            {
                _wakeSignal.Release();
            }
        }
        catch
        {
            // Ignore semaphore full / disposed races.
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using (var iterCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    var delayTask = Task.Delay(TimeSpan.FromSeconds(3), iterCts.Token);
                    var wakeTask = _wakeSignal.WaitAsync(iterCts.Token);
                    await Task.WhenAny(delayTask, wakeTask).ConfigureAwait(false);
                    await iterCts.CancelAsync().ConfigureAwait(false);
                }
                ct.ThrowIfCancellationRequested();

                var settings = _getSettings();
                await ReportStatusAsync(settings, ct).ConfigureAwait(false);
                if (!settings.AutoConnectRemembered ||
                    settings.RememberedDevices.Count == 0 ||
                    _serialBridge.HasOpenPorts ||
                    !_canAttemptAutoConnect())
                {
                    continue;
                }

                var snapshot = settings.RememberedDevices
                    .Where(d => !string.IsNullOrWhiteSpace(d.BluetoothAddress) && !string.IsNullOrWhiteSpace(d.Sku))
                    .OrderByDescending(d => d.LastConnectedUtc)
                    .ToList();

                foreach (var remembered in snapshot)
                {
                    ct.ThrowIfCancellationRequested();

                    BluetoothDeviceChoice? connectedChoice = null;
                    try
                    {
                        connectedChoice = await _serialBridge
                            .FindConnectedDeviceChoiceAsync(remembered.BluetoothAddress, ct)
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                        continue;
                    }

                    if (!_tracker.ShouldAttempt(
                        remembered.BluetoothAddress,
                        connectedChoice is not null,
                        out var needsSettleDelay) ||
                        connectedChoice is null)
                    {
                        continue;
                    }

                    if (needsSettleDelay)
                    {
                        await Task.Delay(1200, ct).ConfigureAwait(false);
                    }

                    if (_serialBridge.HasOpenPorts || !_canAttemptAutoConnect())
                    {
                        break;
                    }

                    _tracker.MarkAttempted(remembered.BluetoothAddress);
                    await _onAutoConnectReady(connectedChoice, remembered).ConfigureAwait(false);
                    break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Keep monitor loop alive across transient D-Bus/UI exceptions.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loopTask is not null)
        {
            try
            {
                await _loopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Ignore
            }
        }

        _cts.Dispose();
        _wakeSignal.Dispose();
    }
}
