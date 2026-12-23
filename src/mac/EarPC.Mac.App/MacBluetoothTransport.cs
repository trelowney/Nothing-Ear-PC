using System.Runtime.InteropServices;
using System.Threading.Channels;
using EarPC.Bluetooth;

namespace EarPC.Mac.App;

/// <summary>Finds paired headphones and opens RFCOMM channels through IOBluetooth.</summary>
internal sealed unsafe class MacBluetoothTransport : IBluetoothSerialTransport
{
    private readonly HashSet<string> _queried = [];

    public Task<IReadOnlyList<BluetoothPortDescriptor>> DiscoverPairedPortsAsync(
        IReadOnlyCollection<Guid> serviceClassIds, CancellationToken cancellationToken = default) =>
        MainThread.Invoke<IReadOnlyList<BluetoothPortDescriptor>>(() =>
        {
            var ports = new List<BluetoothPortDescriptor>();
            foreach (nint device in PairedDevices())
            {
                string address = AddressOf(device);
                string name = ObjC.Text(ObjC.Send(device, "name")) ?? address;
                bool connected = ObjC.Is(device, "isConnected");
                int before = ports.Count;
                foreach (Guid service in serviceClassIds.Distinct())
                {
                    if (FindChannel(device, service) is not null)
                    {
                        ports.Add(new BluetoothPortDescriptor($"{address}_{service:N}", address, name, address, service, connected));
                    }
                }
                if (ports.Count == before && connected && _queried.Add(address))
                {
                    // macOS keeps the list of services from pairing. Ask again once if ours is not there;
                    // the answer is ready for the next look.
                    ObjC.Send(device, "performSDPQuery:", 0);
                }
                else if (!connected)
                {
                    _queried.Remove(address);
                }
            }
            return ports.OrderByDescending(p => p.IsConnected).ThenBy(p => p.DeviceName, StringComparer.CurrentCultureIgnoreCase).ToList();
        });

    public Task<bool> IsDeviceConnectedAsync(string bluetoothAddress, CancellationToken cancellationToken = default) =>
        MainThread.Invoke(() => FindDevice(bluetoothAddress) is var device and not 0 && ObjC.Is(device, "isConnected"));

    public Task<IBluetoothSerialPort> CreatePortAsync(BluetoothPortDescriptor descriptor, CancellationToken cancellationToken = default) =>
        Task.FromResult<IBluetoothSerialPort>(new RfcommPort(descriptor, () => FindDevice(descriptor.BluetoothAddress)));

    private static IEnumerable<nint> PairedDevices() => ObjC.Items(ObjC.Send(ObjC.Class("IOBluetoothDevice"), "pairedDevices"));

    private static nint FindDevice(string address) =>
        PairedDevices().FirstOrDefault(d => string.Equals(AddressOf(d), address, StringComparison.OrdinalIgnoreCase));

    private static string AddressOf(nint device) =>
        (ObjC.Text(ObjC.Send(device, "addressString")) ?? "").Replace('-', ':').ToUpperInvariant();

    internal static byte? FindChannel(nint device, Guid service)
    {
        byte[] bytes = service.ToByteArray(bigEndian: true);
        fixed (byte* p = bytes)
        {
            nint uuid = ObjC.Send(ObjC.Class("IOBluetoothSDPUUID"), "uuidWithBytes:length:", (nint)p, bytes.Length);
            nint record = ObjC.Send(device, "getServiceRecordForUUID:", uuid);
            byte channel = 0;
            return record != 0 && (int)ObjC.Send(record, "getRFCOMMChannelID:", (nint)(&channel)) == 0 ? channel : null;
        }
    }
}

/// <summary>One RFCOMM channel. IOBluetooth reports back on the main thread through the delegate class below.</summary>
internal sealed class RfcommPort(BluetoothPortDescriptor descriptor, Func<nint> findDevice) : IBluetoothSerialPort
{
    private static readonly Dictionary<nint, RfcommPort> Ports = [];
    private static nint _delegateClass;

    private readonly Channel<byte[]> _received = Channel.CreateUnbounded<byte[]>();
    private readonly TaskCompletionSource<int> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private byte[] _rest = [];
    private nint _delegate;
    private nint _channel;

    public BluetoothPortDescriptor Descriptor => descriptor;
    public bool IsOpen { get; private set; }

    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        int started = await MainThread.Invoke(Start).ConfigureAwait(false);
        int result = started;
        if (started == 0)
        {
            try
            {
                result = await _opened.Task.WaitAsync(TimeSpan.FromSeconds(12), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                await CloseAsync(CancellationToken.None).ConfigureAwait(false);
                if (ex is OperationCanceledException)
                {
                    throw;
                }
                result = -1;
            }
        }
        if (result != 0)
        {
            await CloseAsync(CancellationToken.None).ConfigureAwait(false);
            throw new IOException(
                $"Could not open the Bluetooth channel to {descriptor.DeviceName} (0x{result:X8}). " +
                "Take the earbuds out of the case, connect them in Bluetooth settings and close other companion apps.");
        }
        IsOpen = true;
    }

    private unsafe int Start()
    {
        nint device = findDevice();
        if (device == 0)
        {
            throw new IOException($"{descriptor.DeviceName} is no longer paired with this Mac.");
        }
        byte id = MacBluetoothTransport.FindChannel(device, descriptor.ServiceClassId)
            ?? throw new IOException($"{descriptor.DeviceName} does not offer the service this app needs.");

        if (_delegateClass == 0)
        {
            _delegateClass = ObjC.DefineClass("EarPCRfcommDelegate", ["IOBluetoothRFCOMMChannelDelegate"],
                ("rfcommChannelOpenComplete:status:", (nint)(delegate* unmanaged<nint, nint, nint, int, void>)&OpenComplete, "v@:@i"),
                ("rfcommChannelData:data:length:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nuint, void>)&DataReceived, "v@:@^vQ"),
                ("rfcommChannelClosed:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&Closed, "v@:@"),
                ("rfcommChannelWriteComplete:refcon:status:", (nint)(delegate* unmanaged<nint, nint, nint, nint, int, void>)&WriteComplete, "v@:@^vi"));
        }
        _delegate = ObjC.Send(ObjC.Send(_delegateClass, "alloc"), "init");
        Ports[_delegate] = this;

        nint channel = 0;
        int status = (int)ObjC.Send(device, "openRFCOMMChannelAsync:withChannelID:delegate:", (nint)(&channel), id, _delegate);
        _channel = channel == 0 ? 0 : ObjC.Retain(channel);
        return status;
    }

    public async Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken = default)
    {
        if (_rest.Length == 0)
        {
            try
            {
                _rest = await _received.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ChannelClosedException)
            {
                return 0;
            }
        }
        int count = Math.Min(buffer.Length, _rest.Length);
        _rest.AsSpan(0, count).CopyTo(buffer);
        _rest = _rest[count..];
        return count;
    }

    public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        byte[] bytes = data.ToArray();
        int status = await MainThread.Invoke(() =>
        {
            if (_channel == 0 || !IsOpen)
            {
                return -1;
            }
            int mtu = (ushort)ObjC.Send(_channel, "getMTU") is var m and > 0 ? m : 127;
            for (int offset = 0; offset < bytes.Length; offset += mtu)
            {
                int length = Math.Min(mtu, bytes.Length - offset);
                // Must stay in memory until the write completes; WriteComplete frees it.
                nint copy = Marshal.AllocHGlobal(length);
                Marshal.Copy(bytes, offset, copy, length);
                int result = (int)ObjC.Send(_channel, "writeAsync:length:refcon:", copy, length, copy);
                if (result != 0)
                {
                    Marshal.FreeHGlobal(copy);
                    return result;
                }
            }
            return 0;
        }).ConfigureAwait(false);
        if (status != 0)
        {
            throw new IOException($"Sending to {descriptor.DeviceName} failed (0x{status:X8}).");
        }
    }

    public Task CloseAsync(CancellationToken cancellationToken = default) => MainThread.Invoke(() =>
    {
        IsOpen = false;
        _received.Writer.TryComplete();
        if (_channel != 0)
        {
            nint channel = _channel;
            _channel = 0;
            ObjC.Send(channel, "setDelegate:", 0);
            ObjC.Send(channel, "closeChannel");
            ObjC.Release(channel);
        }
        if (_delegate != 0)
        {
            Ports.Remove(_delegate);
            ObjC.Release(_delegate);
            _delegate = 0;
        }
        return 0;
    });

    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    [UnmanagedCallersOnly]
    private static void OpenComplete(nint self, nint selector, nint channel, int status)
    {
        if (Ports.TryGetValue(self, out var port))
        {
            port._opened.TrySetResult(status);
        }
    }

    [UnmanagedCallersOnly]
    private static unsafe void DataReceived(nint self, nint selector, nint channel, nint data, nuint length)
    {
        if (length > 0 && Ports.TryGetValue(self, out var port))
        {
            port._received.Writer.TryWrite(new ReadOnlySpan<byte>((void*)data, (int)length).ToArray());
        }
    }

    [UnmanagedCallersOnly]
    private static void Closed(nint self, nint selector, nint channel)
    {
        if (Ports.TryGetValue(self, out var port))
        {
            port.IsOpen = false;
            port._opened.TrySetResult(-1);
            port._received.Writer.TryComplete();
        }
    }

    [UnmanagedCallersOnly]
    private static void WriteComplete(nint self, nint selector, nint channel, nint refcon, int status) => Marshal.FreeHGlobal(refcon);
}
