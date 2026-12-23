using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EarPC.Bluetooth;

/// <summary>
/// Bridges WebView2 navigator.serial polyfill messages to IBluetoothSerialTransport.
/// </summary>
public sealed class SerialBridgeHost : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly IBluetoothSerialTransport _transport;
    private readonly IDevicePicker _devicePicker;
    private readonly IWebBridgeMessenger _messenger;
    private readonly ProtocolDiagnosticsLog _diagnostics;

    private readonly ConcurrentDictionary<string, BluetoothPortDescriptor> _authorizedPorts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, OpenPortSession> _openPorts = new(StringComparer.OrdinalIgnoreCase);

    public event Action<BluetoothDeviceChoice>? DeviceAuthorized;
    public event Action<string>? ErrorOccurred;

    public SerialBridgeHost(
        IBluetoothSerialTransport transport,
        IDevicePicker devicePicker,
        IWebBridgeMessenger messenger,
        ProtocolDiagnosticsLog? diagnostics = null)
    {
        _transport = transport;
        _devicePicker = devicePicker;
        _messenger = messenger;
        _diagnostics = diagnostics ?? new ProtocolDiagnosticsLog();
    }

    public ProtocolDiagnosticsLog Diagnostics => _diagnostics;
    public IReadOnlyCollection<BluetoothPortDescriptor> AuthorizedPorts => _authorizedPorts.Values.ToArray();
    public bool HasOpenPorts => !_openPorts.IsEmpty;

    public void AuthorizeDeviceChoice(BluetoothDeviceChoice choice)
    {
        foreach (BluetoothPortDescriptor port in choice.Ports)
        {
            _authorizedPorts[port.PortId] = port;
        }

        _diagnostics.Record("AUTH", choice.BluetoothAddress, $"Authorized {choice.DeviceName} ({choice.Ports.Count} endpoints)");
        DeviceAuthorized?.Invoke(choice);
    }

    public Task<bool> IsDeviceConnectedAsync(string bluetoothAddress, CancellationToken cancellationToken = default) =>
        _transport.IsDeviceConnectedAsync(bluetoothAddress, cancellationToken);

    public async Task<BluetoothDeviceChoice?> FindConnectedDeviceChoiceAsync(
        string bluetoothAddress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(bluetoothAddress))
        {
            return null;
        }

        bool isConnected = await _transport.IsDeviceConnectedAsync(bluetoothAddress, cancellationToken);
        if (!isConnected)
        {
            return null;
        }

        IReadOnlyList<BluetoothPortDescriptor> ports = await _transport.DiscoverPairedPortsAsync(
            [BluetoothProtocolConstants.NothingSppServiceUuid, BluetoothProtocolConstants.FastPairServiceUuid],
            cancellationToken);

        IReadOnlyList<BluetoothDeviceChoice> choices = BuildDeviceChoices(ports, []);
        return choices.FirstOrDefault(c =>
            c.IsConnected &&
            string.Equals(c.BluetoothAddress, bluetoothAddress, StringComparison.OrdinalIgnoreCase) &&
            c.Ports.Any(p => p.ServiceClassId == BluetoothProtocolConstants.NothingSppServiceUuid));
    }

    private const int MaxWritePayloadBytes = 64 * 1024;
    private static readonly HashSet<Guid> AllowedServiceUuids =
    [
        BluetoothProtocolConstants.NothingSppServiceUuid,
        BluetoothProtocolConstants.FastPairServiceUuid
    ];
    private readonly SemaphoreSlim _openCloseLock = new(1, 1);

    public async Task<bool> HandleWebMessageAsync(string rawJson, CancellationToken cancellationToken = default)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            _diagnostics.Record("ERR", "serial:parse", ex.Message);
            return false;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("type", out JsonElement typeEl) ||
                typeEl.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            string? type = typeEl.GetString();
            if (string.IsNullOrEmpty(type) || !type.StartsWith("serial:", StringComparison.Ordinal))
            {
                return false;
            }

            string reqId = doc.RootElement.TryGetProperty("reqId", out JsonElement reqEl) && reqEl.ValueKind == JsonValueKind.String
                ? reqEl.GetString() ?? ""
                : "";

            try
            {
                switch (type)
                {
                    case "serial:getPorts":
                        HandleGetPorts(reqId);
                        return true;

                    case "serial:requestPort":
                        await HandleRequestPortAsync(reqId, doc.RootElement, cancellationToken);
                        return true;

                    case "serial:open":
                        await HandleOpenAsync(reqId, doc.RootElement, cancellationToken);
                        return true;

                    case "serial:write":
                        await HandleWriteAsync(reqId, doc.RootElement, cancellationToken);
                        return true;

                    case "serial:close":
                        await HandleCloseAsync(reqId, doc.RootElement);
                        return true;

                    case "serial:forget":
                        await HandleForgetAsync(reqId, doc.RootElement);
                        return true;

                    default:
                        SendError(reqId, "NotSupportedError", $"Unknown serial command: {type}");
                        return true;
                }
            }
            catch (OperationCanceledException)
            {
                SendError(reqId, "AbortError", "Serial operation was cancelled.");
                return true;
            }
            catch (Exception ex)
            {
                _diagnostics.Record("ERR", type, ex.Message);
                ErrorOccurred?.Invoke(ex.Message);
                SendError(reqId, "NetworkError", ex.Message);
                return true;
            }
        }
    }

    public async Task CloseAllOpenPortsAsync()
    {
        foreach (string portId in _openPorts.Keys.ToArray())
        {
            await ClosePortInternalAsync(portId, notifyJs: false, errorMessage: null);
        }
    }

    private void HandleGetPorts(string reqId)
    {
        var list = _authorizedPorts.Values
            .Select(ToPortDto)
            .ToArray();
        SendSuccess(reqId, list);
    }

    private async Task HandleRequestPortAsync(string reqId, JsonElement root, CancellationToken cancellationToken)
    {
        List<Guid> filterUuids = ParseGuidArray(root, "filterServiceClassIds");
        List<Guid> allowedUuids = ParseGuidArray(root, "allowedBluetoothServiceClassIds");

        var allTargetUuids = new List<Guid>();
        foreach (var uuid in filterUuids.Concat(allowedUuids))
        {
            if (AllowedServiceUuids.Contains(uuid) && !allTargetUuids.Contains(uuid))
            {
                allTargetUuids.Add(uuid);
            }
        }
        if (allTargetUuids.Count == 0)
        {
            allTargetUuids.Add(BluetoothProtocolConstants.FastPairServiceUuid);
            allTargetUuids.Add(BluetoothProtocolConstants.NothingSppServiceUuid);
        }

        async Task<IReadOnlyList<BluetoothDeviceChoice>> DiscoverChoicesAsync()
        {
            IReadOnlyList<BluetoothPortDescriptor> ports = await _transport.DiscoverPairedPortsAsync(allTargetUuids, cancellationToken);
            return BuildDeviceChoices(ports, filterUuids);
        }

        IReadOnlyList<BluetoothDeviceChoice> choices = await DiscoverChoicesAsync();
        BluetoothDeviceChoice? selected = await _devicePicker.PickDeviceAsync(choices, DiscoverChoicesAsync, cancellationToken);
        if (selected is null)
        {
            SendError(reqId, "NotFoundError", "No port selected by the user.");
            return;
        }

        // Authorize every requested service UUID discovered on the selected physical device
        AuthorizeDeviceChoice(selected);

        BluetoothPortDescriptor primaryPort =
            selected.Ports.FirstOrDefault(p => p.ServiceClassId == BluetoothProtocolConstants.FastPairServiceUuid)
            ?? selected.Ports.FirstOrDefault(p => filterUuids.Contains(p.ServiceClassId))
            ?? selected.Ports[0];

        SendSuccess(reqId, ToPortDto(primaryPort));
    }

    private async Task HandleOpenAsync(string reqId, JsonElement root, CancellationToken cancellationToken)
    {
        string portId = GetRequiredString(root, "portId");
        if (!_authorizedPorts.TryGetValue(portId, out BluetoothPortDescriptor? descriptor))
        {
            SendError(reqId, "InvalidStateError", $"Port {portId} is not authorized.");
            return;
        }

        await _openCloseLock.WaitAsync(cancellationToken);
        try
        {
            if (_openPorts.ContainsKey(portId))
            {
                SendError(reqId, "InvalidStateError", $"Port {portId} is already open.");
                return;
            }

            IBluetoothSerialPort port = await _transport.CreatePortAsync(descriptor, cancellationToken);
            try
            {
                await port.OpenAsync(cancellationToken);
            }
            catch
            {
                await port.DisposeAsync();
                throw;
            }

            var session = new OpenPortSession(port);
            if (!_openPorts.TryAdd(portId, session))
            {
                await port.CloseAsync(CancellationToken.None);
                await port.DisposeAsync();
                session.Cts.Dispose();
                SendError(reqId, "InvalidStateError", $"Port {portId} is already open.");
                return;
            }

            _diagnostics.Record("OPEN", portId, $"{descriptor.DeviceName} ({descriptor.ServiceClassId:D})");
            session.ReadTask = Task.Run(() => ReadLoopAsync(portId, session), CancellationToken.None);
        }
        finally
        {
            _openCloseLock.Release();
        }

        SendSuccess(reqId, null);
    }

    private async Task HandleWriteAsync(string reqId, JsonElement root, CancellationToken cancellationToken)
    {
        string portId = GetRequiredString(root, "portId");
        string dataBase64 = GetRequiredString(root, "dataBase64");

        if (!_openPorts.TryGetValue(portId, out OpenPortSession? session) || !session.Port.IsOpen)
        {
            SendError(reqId, "InvalidStateError", $"Port {portId} is not open.");
            return;
        }

        if (dataBase64.Length > (MaxWritePayloadBytes * 2))
        {
            SendError(reqId, "QuotaExceededError", $"Write payload exceeds maximum allowed size ({MaxWritePayloadBytes} bytes).");
            return;
        }

        byte[] payload = Convert.FromBase64String(dataBase64);
        if (payload.Length > MaxWritePayloadBytes)
        {
            SendError(reqId, "QuotaExceededError", $"Write payload exceeds maximum allowed size ({MaxWritePayloadBytes} bytes).");
            return;
        }

        _diagnostics.RecordBytes("TX", portId, payload);
        await session.Port.WriteAsync(payload, cancellationToken);
        SendSuccess(reqId, null);
    }

    private async Task HandleCloseAsync(string reqId, JsonElement root)
    {
        string portId = GetRequiredString(root, "portId");
        await ClosePortInternalAsync(portId, notifyJs: false, errorMessage: null);
        SendSuccess(reqId, null);
    }

    private async Task HandleForgetAsync(string reqId, JsonElement root)
    {
        string portId = GetRequiredString(root, "portId");
        await ClosePortInternalAsync(portId, notifyJs: false, errorMessage: null);
        _authorizedPorts.TryRemove(portId, out _);
        SendSuccess(reqId, null);
    }

    private async Task ReadLoopAsync(string portId, OpenPortSession session)
    {
        byte[] buffer = new byte[2048];
        string? closeError = null;

        try
        {
            while (!session.Cts.IsCancellationRequested)
            {
                int read = await session.Port.ReadAsync(buffer, session.Cts.Token);
                if (read <= 0)
                {
                    break;
                }

                string b64 = Convert.ToBase64String(buffer, 0, read);
                _diagnostics.RecordBytes("RX", portId, buffer.AsSpan(0, read));
                PostEvent(new
                {
                    type = "serial:rx",
                    portId,
                    dataBase64 = b64
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Local close requested
        }
        catch (Exception ex)
        {
            closeError = ex.Message;
        }

        if (!session.Cts.IsCancellationRequested)
        {
            await ClosePortInternalAsync(portId, notifyJs: true, errorMessage: closeError);
        }
    }

    private async Task ClosePortInternalAsync(string portId, bool notifyJs, string? errorMessage)
    {
        if (_openPorts.TryRemove(portId, out OpenPortSession? session))
        {
            _diagnostics.Record("CLOSE", portId, errorMessage ?? (notifyJs ? "Remote closed" : "Closed"));
            try { await session.Cts.CancelAsync(); } catch { }
            try { await session.Port.CloseAsync(); } catch { }
            if (session.ReadTask is not null && !session.ReadTask.IsCompleted && Task.CurrentId != session.ReadTask.Id)
            {
                try { await session.ReadTask.WaitAsync(TimeSpan.FromMilliseconds(500)); } catch { }
            }
            try { await session.Port.DisposeAsync(); } catch { }
            if (session.ReadTask is null || session.ReadTask.IsCompleted)
            {
                session.Cts.Dispose();
            }
        }

        if (notifyJs)
        {
            PostEvent(new
            {
                type = "serial:closed",
                portId,
                error = errorMessage
            });
        }
    }

    public static IReadOnlyList<BluetoothDeviceChoice> BuildDeviceChoices(
        IReadOnlyList<BluetoothPortDescriptor> ports,
        IReadOnlyCollection<Guid> filterUuids)
    {
        return ports
            .GroupBy(p => p.BluetoothAddress, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var groupPorts = g.ToList();
                return new BluetoothDeviceChoice(
                    DeviceName: groupPorts[0].DeviceName,
                    BluetoothAddress: g.Key,
                    IsConnected: groupPorts.Any(p => p.IsConnected),
                    Ports: groupPorts);
            })
            .Where(c => filterUuids.Count == 0 || c.Ports.Any(p => filterUuids.Contains(p.ServiceClassId)))
            .OrderByDescending(c => c.IsConnected)
            .ThenBy(c => c.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private object ToPortDto(BluetoothPortDescriptor descriptor) => new
    {
        portId = descriptor.PortId,
        bluetoothServiceClassId = descriptor.ServiceClassId.ToString("D").ToLowerInvariant(),
        deviceName = descriptor.DeviceName,
        bluetoothAddress = descriptor.BluetoothAddress,
        opened = _openPorts.ContainsKey(descriptor.PortId)
    };

    private static List<Guid> ParseGuidArray(JsonElement root, string propertyName)
    {
        var result = new List<Guid>();
        if (root.TryGetProperty(propertyName, out JsonElement arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && Guid.TryParse(item.GetString(), out Guid parsed))
                {
                    result.Add(parsed);
                }
            }
        }
        return result;
    }

    private static string GetRequiredString(JsonElement root, string propertyName)
    {
        if (root.TryGetProperty(propertyName, out JsonElement el) &&
            el.ValueKind == JsonValueKind.String &&
            el.GetString() is { Length: > 0 } value)
        {
            return value;
        }
        throw new ArgumentException($"Missing required string property '{propertyName}'.");
    }

    private void SendSuccess(string reqId, object? data)
    {
        PostEvent(new
        {
            type = "serial:response",
            reqId,
            ok = true,
            data
        });
    }

    private void SendError(string reqId, string errorName, string error)
    {
        PostEvent(new
        {
            type = "serial:response",
            reqId,
            ok = false,
            errorName,
            error
        });
    }

    private void PostEvent(object payload)
    {
        _messenger.PostJson(JsonSerializer.Serialize(payload, JsonOptions));
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAllOpenPortsAsync();
    }

    private sealed class OpenPortSession
    {
        public OpenPortSession(IBluetoothSerialPort port)
        {
            Port = port;
            Cts = new CancellationTokenSource();
        }

        public IBluetoothSerialPort Port { get; }
        public CancellationTokenSource Cts { get; }
        public Task? ReadTask { get; set; }
    }
}
