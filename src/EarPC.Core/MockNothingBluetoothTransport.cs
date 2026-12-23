using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;

namespace EarPC.Bluetooth;

/// <summary>
/// In-memory simulated Nothing Ear (FEB1C7) RFCOMM transport for unit and WebView2 integration testing.
/// </summary>
public sealed class MockNothingBluetoothTransport : IBluetoothSerialTransport
{
    private readonly string _deviceName;
    private readonly string _bluetoothAddress;
    private readonly byte[] _fastPairIdBytes;
    private readonly string _firmwareVersion;
    private MockNothingSppPort? _activeSppPort;

    public ConcurrentQueue<(ushort Command, byte[] Payload, byte OpId)> ReceivedSppCommands { get; } = new();

    public MockNothingBluetoothTransport(
        string deviceName = "Nothing Ear (Mock)",
        string bluetoothAddress = "AA:BB:CC:11:22:33",
        string fastPairHexId = "FEB1C7",
        string firmwareVersion = "1.0.1.54")
    {
        _deviceName = deviceName;
        _bluetoothAddress = bluetoothAddress;
        _fastPairIdBytes = Convert.FromHexString(fastPairHexId);
        _firmwareVersion = firmwareVersion;
    }

    public Task<IReadOnlyList<BluetoothPortDescriptor>> DiscoverPairedPortsAsync(
        IReadOnlyCollection<Guid> serviceClassIds,
        CancellationToken cancellationToken = default)
    {
        var list = new List<BluetoothPortDescriptor>();
        foreach (Guid uuid in serviceClassIds.Distinct())
        {
            if (uuid == BluetoothProtocolConstants.FastPairServiceUuid ||
                uuid == BluetoothProtocolConstants.NothingSppServiceUuid)
            {
                list.Add(new BluetoothPortDescriptor(
                    PortId: $"MOCK_{_bluetoothAddress}_{uuid:N}",
                    DeviceId: $"MOCK_DEV_{uuid:N}",
                    DeviceName: _deviceName,
                    BluetoothAddress: _bluetoothAddress,
                    ServiceClassId: uuid,
                    IsConnected: true));
            }
        }
        return Task.FromResult<IReadOnlyList<BluetoothPortDescriptor>>(list);
    }

    public Task<IBluetoothSerialPort> CreatePortAsync(
        BluetoothPortDescriptor descriptor,
        CancellationToken cancellationToken = default)
    {
        if (descriptor.ServiceClassId == BluetoothProtocolConstants.FastPairServiceUuid)
        {
            return Task.FromResult<IBluetoothSerialPort>(new MockFastPairPort(descriptor, _fastPairIdBytes));
        }

        _activeSppPort = new MockNothingSppPort(descriptor, _firmwareVersion, ReceivedSppCommands);
        return Task.FromResult<IBluetoothSerialPort>(_activeSppPort);
    }

    public void SimulateRemoteDisconnect()
    {
        _activeSppPort?.SimulateDisconnect();
    }

    public static ushort ComputeCrc16(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
        }
        return crc;
    }

    public static byte[] BuildNothingFrame(ushort command, ReadOnlySpan<byte> payload, byte opId = 1)
    {
        byte[] frame = new byte[8 + payload.Length + 2];
        frame[0] = 0x55;
        frame[1] = 0x60;
        frame[2] = 0x01;
        frame[3] = (byte)(command & 0xFF);
        frame[4] = (byte)((command >> 8) & 0xFF);
        frame[5] = (byte)(payload.Length & 0xFF);
        frame[6] = (byte)((payload.Length >> 8) & 0xFF);
        frame[7] = opId;
        payload.CopyTo(frame.AsSpan(8));

        ushort crc = ComputeCrc16(frame.AsSpan(0, 8 + payload.Length));
        frame[8 + payload.Length] = (byte)(crc & 0xFF);
        frame[9 + payload.Length] = (byte)((crc >> 8) & 0xFF);
        return frame;
    }

    // [profile][band count][total gain] then per band [type][gain][frequency][quality], floats little-endian.
    private static byte[] BuildFlatAdvancedEq()
    {
        var bands = EqProfileFormat.FlatBands();
        var payload = new List<byte> { 0, (byte)bands.Count };
        payload.AddRange(BitConverter.GetBytes(0f));
        foreach (EqBand b in bands)
        {
            payload.Add(1);
            payload.AddRange(BitConverter.GetBytes((float)b.Gain));
            payload.AddRange(BitConverter.GetBytes((float)b.Frequency));
            payload.AddRange(BitConverter.GetBytes((float)b.Quality));
        }
        return payload.ToArray();
    }

    private sealed class MockFastPairPort : IBluetoothSerialPort
    {
        private readonly byte[] _idBytes;
        private bool _sent;

        public MockFastPairPort(BluetoothPortDescriptor descriptor, byte[] idBytes)
        {
            Descriptor = descriptor;
            _idBytes = idBytes;
        }

        public BluetoothPortDescriptor Descriptor { get; }
        public bool IsOpen { get; private set; }

        public Task OpenAsync(CancellationToken cancellationToken = default)
        {
            IsOpen = true;
            _sent = false;
            return Task.CompletedTask;
        }

        public Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken = default)
        {
            if (!IsOpen || _sent)
            {
                return Task.FromResult(0);
            }

            _sent = true;
            // 7-byte Fast Pair packet: [4 prefix bytes][3-byte Model ID]
            byte[] packet = [0x00, 0x01, 0x02, 0x03, _idBytes[0], _idBytes[1], _idBytes[2]];
            Array.Copy(packet, buffer, packet.Length);
            return Task.FromResult(packet.Length);
        }

        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task CloseAsync(CancellationToken cancellationToken = default)
        {
            IsOpen = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MockNothingSppPort : IBluetoothSerialPort
    {
        private readonly string _firmwareVersion;
        private readonly ConcurrentQueue<(ushort Command, byte[] Payload, byte OpId)> _recorded;
        private readonly Channel<byte[]> _rxChannel = Channel.CreateUnbounded<byte[]>();

        public MockNothingSppPort(
            BluetoothPortDescriptor descriptor,
            string firmwareVersion,
            ConcurrentQueue<(ushort Command, byte[] Payload, byte OpId)> recorded)
        {
            Descriptor = descriptor;
            _firmwareVersion = firmwareVersion;
            _recorded = recorded;
        }

        public BluetoothPortDescriptor Descriptor { get; }
        public bool IsOpen { get; private set; }

        public Task OpenAsync(CancellationToken cancellationToken = default)
        {
            IsOpen = true;
            return Task.CompletedTask;
        }

        public async Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken = default)
        {
            if (!IsOpen)
            {
                return 0;
            }

            try
            {
                byte[] chunk = await _rxChannel.Reader.ReadAsync(cancellationToken);
                int count = Math.Min(buffer.Length, chunk.Length);
                Array.Copy(chunk, buffer, count);
                return count;
            }
            catch (ChannelClosedException)
            {
                return 0;
            }
        }

        private byte _personalSound = 1;

        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            ReadOnlySpan<byte> span = data.Span;
            if (span.Length < 10 || span[0] != 0x55)
            {
                return Task.CompletedTask;
            }

            ushort cmd = (ushort)(span[3] | (span[4] << 8));
            int len = span[5] | (span[6] << 8);
            byte opId = span[7];
            byte[] payload = span.Length >= 8 + len ? span.Slice(8, len).ToArray() : [];
            _recorded.Enqueue((cmd, payload, opId));

            // Emit corresponding Nothing protocol reply or Set ACK
            if ((cmd & 0xFF00) == 0xF000)
            {
                if (cmd == 0xF015 && payload.Length > 0)
                {
                    _personalSound = payload[0];
                }
                ushort ackCmd = (ushort)(cmd & 0x7FFF);
                _rxChannel.Writer.TryWrite(BuildNothingFrame(ackCmd, [], opId));
            }
            else
            {
                byte[]? reply = cmd switch
                {
                    0xC007 when Environment.GetEnvironmentVariable("EARPC_MOCK_WITHOUT_CASE") == "1" => BuildNothingFrame(0x4007, [0x02, 0x02, 85, 0x03, 90], opId),
                    0xC007 => BuildNothingFrame(0x4007, [0x03, 0x02, 85, 0x03, 90, 0x04, 75], opId), // Battery L:85 R:90 C:75
                    0xC042 => BuildNothingFrame(0x4042, Encoding.ASCII.GetBytes(_firmwareVersion), opId),
                    0xC01E => BuildNothingFrame(0x401E, [0x01, 0x01, 0x00], opId), // ANC On High
                    0xC01F => BuildNothingFrame(0x401F, [0x00], opId), // Balanced EQ
                    0xC00E => BuildNothingFrame(0x400E, [0x01], opId), // In-ear enabled
                    0xC041 => BuildNothingFrame(0x4041, [0x02], opId), // Low latency off
                    0xC04C => BuildNothingFrame(0x404C, [0x00], opId), // Advanced EQ off
                    0xC04D => BuildNothingFrame(0x404D, BuildFlatAdvancedEq(), opId),
                    0xC022 => BuildNothingFrame(0x4022, [_personalSound], opId),
                    0xC04E => BuildNothingFrame(0x404E, [0x01, 0x04], opId), // Enhanced bass level 2
                    _ => null
                };

                if (reply is not null)
                {
                    _rxChannel.Writer.TryWrite(reply);
                }
            }

            return Task.CompletedTask;
        }

        public Task CloseAsync(CancellationToken cancellationToken = default)
        {
            IsOpen = false;
            _rxChannel.Writer.TryComplete();
            return Task.CompletedTask;
        }

        public void SimulateDisconnect()
        {
            _rxChannel.Writer.TryComplete();
        }

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            _rxChannel.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
