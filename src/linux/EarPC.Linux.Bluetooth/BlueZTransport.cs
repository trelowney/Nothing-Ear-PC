using System.Collections.Concurrent;
using EarPC.Bluetooth;
using EarPC.Linux.Bluetooth.DBus;
using Tmds.DBus;

namespace EarPC.Linux.Bluetooth;

/// <summary>
/// Native Linux Bluetooth Classic RFCOMM transport backed by BlueZ 5 over D-Bus
/// (<c>org.freedesktop.DBus.ObjectManager</c>, <c>org.bluez.ProfileManager1</c>, and <c>org.bluez.Device1</c>).
/// </summary>
public sealed class BlueZTransport : IBluetoothSerialTransport, IAsyncDisposable
{
    private const string BlueZService = "org.bluez";
    private const int ConnectTimeoutMs = 10_000;

    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly ConcurrentDictionary<Guid, BlueZProfileHandler> _profiles = new();
    private readonly string _profilePrefix = $"/io/earpc/bluez/p{Environment.ProcessId}";
    private readonly string _serviceName;
    private readonly string? _systemBusAddressOverride;

    private Connection? _systemConnection;
    private IDisposable? _nameOwnerWatch;
    private string? _localBusName;
    private bool _ownsConnection;
    private int _disposed;

    internal string? LocalBusName => _localBusName;

    public BlueZTransport(
        Connection? connection = null,
        string serviceName = BlueZService,
        string? systemBusAddressOverride = null)
    {
        _systemConnection = connection;
        _serviceName = string.IsNullOrWhiteSpace(serviceName) ? BlueZService : serviceName;
        _systemBusAddressOverride = string.IsNullOrWhiteSpace(systemBusAddressOverride) ? null : systemBusAddressOverride;
    }

    public async Task<IReadOnlyList<BluetoothPortDescriptor>> DiscoverPairedPortsAsync(
        IReadOnlyCollection<Guid> serviceClassIds,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var conn = await EnsureSystemConnectionAsync().ConfigureAwait(false);
            var objectManager = conn.CreateProxy<IObjectManager>(_serviceName, ObjectPath.Root);
            var objects = await objectManager.GetManagedObjectsAsync().ConfigureAwait(false);
            var snapshot = BlueZDeviceParser.ParseManagedObjects(objects, serviceClassIds);
            return snapshot.Ports;
        }
        catch (DBusException ex)
        {
            throw new IOException(BlueZDeviceParser.MapDBusException("BlueZ", ex), ex);
        }
    }

    public async Task<bool> IsDeviceConnectedAsync(string bluetoothAddress, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(bluetoothAddress))
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var conn = await EnsureSystemConnectionAsync().ConfigureAwait(false);
            var objectManager = conn.CreateProxy<IObjectManager>(_serviceName, ObjectPath.Root);
            var objects = await objectManager.GetManagedObjectsAsync().ConfigureAwait(false);
            var snapshot = BlueZDeviceParser.ParseManagedObjects(
                objects,
                [BluetoothProtocolConstants.NothingSppServiceUuid, BluetoothProtocolConstants.FastPairServiceUuid]);

            return snapshot.DeviceConnectionByAddress.TryGetValue(bluetoothAddress.Trim(), out var connected) && connected;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Whether sound goes to these headphones as LDAC right now.</summary>
    public async Task<bool> UsesLdacAsync(string? bluetoothAddress)
    {
        if (string.IsNullOrWhiteSpace(bluetoothAddress))
        {
            return false;
        }
        try
        {
            var conn = await EnsureSystemConnectionAsync().ConfigureAwait(false);
            var objects = await conn.CreateProxy<IObjectManager>(_serviceName, ObjectPath.Root).GetManagedObjectsAsync().ConfigureAwait(false);
            string device = "/dev_" + bluetoothAddress.Trim().Replace(':', '_');
            return objects.Any(o =>
                o.Key.ToString().Contains(device, StringComparison.OrdinalIgnoreCase) &&
                o.Value.TryGetValue("org.bluez.MediaTransport1", out var transport) &&
                transport.TryGetValue("Codec", out var codec) && transport.TryGetValue("Configuration", out var configuration) &&
                IsLdac(codec, configuration));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>LDAC is a vendor codec (0xFF) with the id of Sony, 0x012D, and codec id 0x00AA.</summary>
    internal static bool IsLdac(object codec, object configuration) =>
        codec is byte and 0xFF && configuration is byte[] bytes && bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x2D, 0x01, 0, 0, 0xAA, 0]);

    public async Task<IReadOnlyList<BlueZAdapterInfo>> GetAdaptersAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var conn = await EnsureSystemConnectionAsync().ConfigureAwait(false);
            var objectManager = conn.CreateProxy<IObjectManager>(_serviceName, ObjectPath.Root);
            var objects = await objectManager.GetManagedObjectsAsync().ConfigureAwait(false);
            var snapshot = BlueZDeviceParser.ParseManagedObjects(objects, []);
            return snapshot.Adapters;
        }
        catch
        {
            return Array.Empty<BlueZAdapterInfo>();
        }
    }

    public Task<IBluetoothSerialPort> CreatePortAsync(
        BluetoothPortDescriptor descriptor,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IBluetoothSerialPort port = new BlueZRfcommPort(this, descriptor);
        return Task.FromResult(port);
    }

    internal async Task<(LinuxRfcommFdStream Stream, BlueZProfileHandler Profile)> OpenProfileStreamAsync(
        BluetoothPortDescriptor descriptor,
        Action onRemoteDisconnect,
        CancellationToken cancellationToken)
    {
        await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var conn = await EnsureSystemConnectionAsync().ConfigureAwait(false);
            var profile = await EnsureProfileRegisteredAsync(conn, descriptor.ServiceClassId).ConfigureAwait(false);

            var devicePath = new ObjectPath(descriptor.DeviceId);
            var deviceProxy = conn.CreateProxy<IDevice1>(_serviceName, devicePath);
            var uuidString = descriptor.ServiceClassId.ToString("D");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ConnectTimeoutMs);

            var fdTask = profile.ExpectConnectionAsync(devicePath, timeoutCts.Token);

            try
            {
                try
                {
                    await deviceProxy.ConnectProfileAsync(uuidString).WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (DBusException ex) when (ex.ErrorName == "org.bluez.Error.InProgress")
                {
                    await Task.Delay(550, timeoutCts.Token).ConfigureAwait(false);
                    await deviceProxy.ConnectProfileAsync(uuidString).WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (DBusException ex) when (ex.ErrorName == "org.bluez.Error.AlreadyConnected")
                {
                    await BestEffortDisconnectProfileAsync(descriptor).ConfigureAwait(false);
                    await Task.Delay(250, timeoutCts.Token).ConfigureAwait(false);
                    await deviceProxy.ConnectProfileAsync(uuidString).WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                }

                var fd = await fdTask.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                profile.SetDisconnectionCallback(devicePath, onRemoteDisconnect);
                try
                {
                    return (new LinuxRfcommFdStream(fd), profile);
                }
                catch
                {
                    profile.ClearDisconnectionCallback(devicePath);
                    fd.Dispose();
                    throw;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                profile.CancelPendingWaiter(devicePath);
                throw new IOException(
                    $"Timed out connecting to {descriptor.DeviceName} over BlueZ RFCOMM. " +
                    "Make sure the earbuds are out of the case, connected to this PC, and not held by another app.");
            }
            catch (DBusException ex)
            {
                var mapped = new IOException(BlueZDeviceParser.MapDBusException(descriptor.DeviceName, ex), ex);
                profile.CancelPendingWaiter(devicePath, mapped);
                throw mapped;
            }
            catch
            {
                profile.CancelPendingWaiter(devicePath);
                throw;
            }
        }
        finally
        {
            _connectLock.Release();
        }
    }

    internal async Task BestEffortDisconnectProfileAsync(BluetoothPortDescriptor descriptor)
    {
        try
        {
            var conn = await EnsureSystemConnectionAsync().ConfigureAwait(false);
            var deviceProxy = conn.CreateProxy<IDevice1>(_serviceName, new ObjectPath(descriptor.DeviceId));
            await deviceProxy.DisconnectProfileAsync(descriptor.ServiceClassId.ToString("D"))
                .WaitAsync(TimeSpan.FromMilliseconds(1500))
                .ConfigureAwait(false);
        }
        catch
        {
            // Device may already be disconnected or sleeping in the charging case.
        }
    }

    internal static Connection CreateExplicitSystemConnection(string? addressOverride = null)
    {
        var address = string.IsNullOrWhiteSpace(addressOverride) ? Address.System : addressOverride;
        if (string.IsNullOrWhiteSpace(address))
        {
            throw new IOException(
                "System D-Bus socket address is unavailable (DBUS_SYSTEM_BUS_ADDRESS / /run/dbus/system_bus_socket).");
        }

        // Explicitly disable AutoConnect: Tmds.DBus forbids RegisterObjectAsync (required by BlueZ Profile1)
        // on AutoConnect connections such as Connection.System.
        return new Connection(new ClientConnectionOptions(address) { AutoConnect = false });
    }

    private async Task<Connection> EnsureSystemConnectionAsync()
    {
        var existing = Volatile.Read(ref _systemConnection);
        if (existing is not null)
        {
            return existing;
        }

        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_systemConnection is null)
            {
                var connection = CreateExplicitSystemConnection(_systemBusAddressOverride);
                connection.StateChanged += HandleOwnedConnectionStateChanged;
                var info = await connection.ConnectAsync().ConfigureAwait(false);
                Volatile.Write(ref _systemConnection, connection);
                _localBusName = info.LocalName;
                _ownsConnection = true;

                try
                {
                    var daemon = connection.CreateProxy<IDBusDaemon>("org.freedesktop.DBus", new ObjectPath("/org/freedesktop/DBus"));
                    _nameOwnerWatch = await daemon.WatchNameOwnerChangedAsync(change =>
                    {
                        if (string.Equals(change.name, _serviceName, StringComparison.Ordinal))
                        {
                            // bluetoothd restarted or exited: drop cached Profile1 registrations so they re-register cleanly.
                            _profiles.Clear();
                        }
                    }).ConfigureAwait(false);
                }
                catch
                {
                    // NameOwnerChanged watcher is best-effort (older/minimal bus environments).
                }
            }

            return _systemConnection;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private void HandleOwnedConnectionStateChanged(object? sender, ConnectionStateChangedEventArgs e)
    {
        if (e.State == ConnectionState.Disconnected && sender is Connection dropped)
        {
            dropped.StateChanged -= HandleOwnedConnectionStateChanged;
            if (ReferenceEquals(Volatile.Read(ref _systemConnection), dropped))
            {
                Volatile.Write(ref _systemConnection, null);
                _localBusName = null;
                _profiles.Clear();
                var watch = Interlocked.Exchange(ref _nameOwnerWatch, null);
                try { watch?.Dispose(); } catch { }
            }

            _ = Task.Run(() =>
            {
                try
                {
                    dropped.Dispose();
                }
                catch
                {
                    // Ignore cleanup failure on dropped D-Bus connection.
                }
            });
        }
    }

    private async Task<BlueZProfileHandler> EnsureProfileRegisteredAsync(Connection conn, Guid serviceUuid)
    {
        if (_profiles.TryGetValue(serviceUuid, out var existing) && !existing.IsReleased)
        {
            return existing;
        }

        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_profiles.TryGetValue(serviceUuid, out existing) && !existing.IsReleased)
            {
                return existing;
            }

            var path = new ObjectPath($"{_profilePrefix}/{serviceUuid:N}");
            var handler = new BlueZProfileHandler(path, serviceUuid);
            await conn.RegisterObjectAsync(handler).ConfigureAwait(false);

            var profileManager = conn.CreateProxy<IProfileManager1>(_serviceName, new ObjectPath("/org/bluez"));
            var options = new Dictionary<string, object>
            {
                ["Name"] = "NothingEarPC RFCOMM Client",
                ["Role"] = "client",
                ["AutoConnect"] = false,
                ["RequireAuthentication"] = false,
                ["RequireAuthorization"] = false
            };

            try
            {
                await profileManager.RegisterProfileAsync(path, serviceUuid.ToString("D"), options).ConfigureAwait(false);
            }
            catch (DBusException ex) when (ex.ErrorName == "org.bluez.Error.AlreadyExists")
            {
                var unregistered = false;
                try
                {
                    await profileManager.UnregisterProfileAsync(path).ConfigureAwait(false);
                    unregistered = true;
                    await profileManager.RegisterProfileAsync(path, serviceUuid.ToString("D"), options).ConfigureAwait(false);
                }
                catch (Exception retryEx)
                {
                    if (unregistered)
                    {
                        try { conn.UnregisterObject(handler); } catch { }
                        throw new IOException($"Failed to re-register BlueZ Profile1 for {serviceUuid:D}: {retryEx.Message}", retryEx);
                    }
                    // Reuse existing client profile registration if BlueZ still holds it.
                }
            }
            catch (DBusException ex)
            {
                try { conn.UnregisterObject(handler); } catch { }
                throw new IOException(BlueZDeviceParser.MapDBusException("BlueZ ProfileManager", ex), ex);
            }
            catch
            {
                try { conn.UnregisterObject(handler); } catch { }
                throw;
            }

            _profiles[serviceUuid] = handler;
            return handler;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var watch = Interlocked.Exchange(ref _nameOwnerWatch, null);
        try { watch?.Dispose(); } catch { }

        var conn = Interlocked.Exchange(ref _systemConnection, null);
        if (conn is not null)
        {
            conn.StateChanged -= HandleOwnedConnectionStateChanged;
            var profileManager = conn.CreateProxy<IProfileManager1>(_serviceName, new ObjectPath("/org/bluez"));
            foreach (var (uuid, profile) in _profiles)
            {
                try
                {
                    await profileManager.UnregisterProfileAsync(profile.ObjectPath).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore teardown errors when system bus or bluetoothd is shutting down.
                }

                try
                {
                    conn.UnregisterObject(profile);
                }
                catch
                {
                    // Ignore.
                }

                _profiles.TryRemove(uuid, out _);
            }

            if (_ownsConnection)
            {
                try { conn.Dispose(); } catch { }
            }
        }
    }
}

internal sealed class BlueZRfcommPort : IBluetoothSerialPort
{
    private readonly BlueZTransport _transport;
    private LinuxRfcommFdStream? _stream;
    private BlueZProfileHandler? _profile;

    public BlueZRfcommPort(BlueZTransport transport, BluetoothPortDescriptor descriptor)
    {
        _transport = transport;
        Descriptor = descriptor;
    }

    public BluetoothPortDescriptor Descriptor { get; }
    public bool IsOpen
    {
        get => Volatile.Read(ref _isOpen);
        private set => Volatile.Write(ref _isOpen, value);
    }
    private bool _isOpen;
    private int _closing;

    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (IsOpen)
        {
            return;
        }

        Interlocked.Exchange(ref _closing, 0);
        var (stream, profile) = await _transport.OpenProfileStreamAsync(
            Descriptor,
            HandleRemoteDisconnect,
            cancellationToken).ConfigureAwait(false);

        Volatile.Write(ref _stream, stream);
        Volatile.Write(ref _profile, profile);
        IsOpen = true;
    }

    public Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken = default)
    {
        var stream = Volatile.Read(ref _stream);
        if (!IsOpen || stream is null)
        {
            return Task.FromResult(0);
        }

        return stream.ReadAsync(buffer, cancellationToken);
    }

    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        var stream = Volatile.Read(ref _stream);
        if (!IsOpen || stream is null)
        {
            throw new IOException($"BlueZ RFCOMM port for {Descriptor.DeviceName} is not open.");
        }

        return stream.WriteAsync(data, cancellationToken);
    }

    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        var wasOpen = IsOpen;
        IsOpen = false;
        if (Interlocked.Exchange(ref _closing, 1) != 0)
        {
            return;
        }

        var profile = Interlocked.Exchange(ref _profile, null);
        if (profile is not null)
        {
            profile.ClearDisconnectionCallback(new ObjectPath(Descriptor.DeviceId));
        }

        var stream = Interlocked.Exchange(ref _stream, null);
        if (stream is not null)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }

        if (wasOpen)
        {
            await _transport.BestEffortDisconnectProfileAsync(Descriptor).ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync()
    {
        return new ValueTask(CloseAsync());
    }

    private void HandleRemoteDisconnect()
    {
        IsOpen = false;
        var stream = Interlocked.Exchange(ref _stream, null);
        stream?.Dispose();
    }
}
