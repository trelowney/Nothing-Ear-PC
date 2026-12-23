using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using EarPC.Bluetooth;

namespace EarPC.Mac.App;

/// <summary>
/// Checks what can be checked without headphones: that this macOS has every Bluetooth method the app calls with the
/// expected parameters, and that a channel works from opening to closing against an imitation with the same interface.
/// </summary>
internal static class MacSelfTest
{
    private static int _failures;
    private static nint _portDelegate;
    private static nint _fakeRecord, _fakeChannel;
    private static readonly List<byte> Written = [];

    public static int Run()
    {
        // Return value, then the parameters after self and selector. ^{...} is any pointer to a structure.
        Method("IOBluetoothDevice", "isConnected", "[Bc]");
        Method("IOBluetoothDevice", "name", "@");
        Method("IOBluetoothDevice", "addressString", "@");
        Method("IOBluetoothDevice", "getServiceRecordForUUID:", "@", "@");
        Method("IOBluetoothDevice", "performSDPQuery:", "i", "@");
        Method("IOBluetoothDevice", "openRFCOMMChannelAsync:withChannelID:delegate:", "i", @"\^@", "C", "@");
        Method("IOBluetoothSDPServiceRecord", "getRFCOMMChannelID:", "i", @"\^C|\*");
        Method("IOBluetoothRFCOMMChannel", "getMTU", "S");
        Method("IOBluetoothRFCOMMChannel", "writeAsync:length:refcon:", "i", @"\^v", "S", @"\^v");
        Method("IOBluetoothRFCOMMChannel", "setDelegate:", "i", "@");
        Method("IOBluetoothRFCOMMChannel", "closeChannel", "i");
        ClassMethod("IOBluetoothDevice", "pairedDevices");
        ClassMethod("IOBluetoothSDPUUID", "uuidWithBytes:length:");

        var bytes = BluetoothProtocolConstants.NothingSppServiceUuid.ToByteArray(bigEndian: true);
        Check("service id has the right byte order", Convert.ToHexString(bytes) == "AEAC4A03DFF5498F843A34487CF133EB");
        Check("letters have key codes", MacHotkeys.ToKeyCode('A') is not null && MacHotkeys.ToKeyCode(0x70) == 122);
        Check("shortcut can be registered", MacHotkeys.Set(true, new Dictionary<string, string>()).Count == 0);
        MacHotkeys.Set(false, new Dictionary<string, string>());
        Check("running programs are listed", MacDesktop.RunningPrograms().Count > 3);

        Volume();

        nint application = ObjC.Send(ObjC.Class("NSApplication"), "sharedApplication");
        _ = ChannelAsync();
        ObjC.Send(application, "run");
        return 1;
    }

    /// <summary>Changes the volume of the first output that has one and puts it back.</summary>
    private static void Volume()
    {
        var outputs = MacVolumeControl.Outputs();
        Check($"sound outputs are listed: {string.Join(", ", outputs.Select(o => o.Uid))}", outputs.Count > 0);
        if (outputs.FirstOrDefault(o => MacVolumeControl.GetVolume(o.Id) is not null) is not { Id: > 0 } output)
        {
            Console.WriteLine("skipped: no output has a volume");
            return;
        }
        var control = new MacVolumeControl();
        VolumeState before = control.Read(output.Uid)!;
        control.Write(output.Uid, 35, null);
        Check("volume changes", control.Read(output.Uid) is { Percent: >= 32 and <= 38 });
        control.Write(output.Uid, null, true);
        Check("mute turns on", control.Read(output.Uid)!.Muted);
        control.Write(output.Uid, null, false);
        Check("mute turns off and the volume stays", control.Read(output.Uid) is { Muted: false, Percent: >= 32 and <= 38 });
        control.Write(output.Uid, before.Percent, before.Muted);
    }

    private static async Task ChannelAsync()
    {
        try
        {
            var port = new RfcommPort(
                new BluetoothPortDescriptor("id", "id", "Imitation", "AA:BB:CC:11:22:33", BluetoothProtocolConstants.NothingSppServiceUuid, true),
                CreateFakeDevice);
            await port.OpenAsync();
            Check("channel opens", port.IsOpen);

            byte[] sent = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();
            await port.WriteAsync(sent);
            Check("long data is split and complete", Written.SequenceEqual(sent));

            var received = new List<byte>();
            byte[] buffer = new byte[64];
            while (received.Count < sent.Length)
            {
                int count = await port.ReadAsync(buffer).WaitAsync(TimeSpan.FromSeconds(5));
                received.AddRange(buffer.AsSpan(0, count).ToArray());
            }
            Check("received data is complete", received.SequenceEqual(sent));

            ObjC.Send(_portDelegate, "rfcommChannelClosed:", _fakeChannel);
            Check("lost connection ends reading", await port.ReadAsync(buffer).WaitAsync(TimeSpan.FromSeconds(5)) == 0 && !port.IsOpen);
            await port.DisposeAsync();
        }
        catch (Exception ex)
        {
            Check(ex.ToString(), false);
        }
        Console.WriteLine(_failures == 0 ? "[EarPC macOS] Self-test passed." : $"[EarPC macOS] Self-test failed: {_failures}");
        Environment.Exit(_failures == 0 ? 0 : 1);
    }

    private static void Check(string what, bool ok)
    {
        Console.WriteLine($"{(ok ? "ok" : "FAILED")}: {what}");
        _failures += ok ? 0 : 1;
    }

    private static void Method(string cls, string selector, string result, params string[] parameters)
    {
        string? encoding = ObjC.Encoding(cls, selector);
        // "i32@0:8^@16C24@28" without the offsets is "i@:^@C@".
        string plain = Regex.Replace(encoding ?? "missing", @"\d+", "");
        Check($"-[{cls} {selector}] {plain}", Regex.IsMatch(plain, $"^[rnNoORV]*(?:{result})@:{string.Concat(parameters.Select(p => $"(?:{p})"))}$"));
    }

    private static void ClassMethod(string cls, string selector) =>
        Check($"+[{cls} {selector}]", ObjC.RespondsTo(ObjC.Class(cls), selector));

    private static unsafe nint CreateFakeDevice()
    {
        nint Create(string name, params (string, nint, string)[] methods) =>
            ObjC.Send(ObjC.Send(ObjC.DefineClass(name, [], methods), "alloc"), "init");
        _fakeRecord = Create("EarPCFakeRecord",
            ("getRFCOMMChannelID:", (nint)(delegate* unmanaged<nint, nint, byte*, int>)&GetChannelId, "i@:^C"));
        _fakeChannel = Create("EarPCFakeChannel",
            ("getMTU", (nint)(delegate* unmanaged<nint, nint, ushort>)&GetMtu, "S@:"),
            ("writeAsync:length:refcon:", (nint)(delegate* unmanaged<nint, nint, nint, ushort, nint, int>)&Write, "i@:^vS^v"),
            ("setDelegate:", (nint)(delegate* unmanaged<nint, nint, nint, int>)&SetDelegate, "i@:@"),
            ("closeChannel", (nint)(delegate* unmanaged<nint, nint, int>)&CloseChannel, "i@:"));
        return Create("EarPCFakeDevice",
            ("getServiceRecordForUUID:", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&GetRecord, "@@:@"),
            ("openRFCOMMChannelAsync:withChannelID:delegate:", (nint)(delegate* unmanaged<nint, nint, nint*, byte, nint, int>)&OpenChannel, "i@:^@C@"));
    }

    [UnmanagedCallersOnly] private static nint GetRecord(nint self, nint selector, nint uuid) => _fakeRecord;
    [UnmanagedCallersOnly] private static ushort GetMtu(nint self, nint selector) => 127;
    [UnmanagedCallersOnly] private static int SetDelegate(nint self, nint selector, nint value) => 0;
    [UnmanagedCallersOnly] private static int CloseChannel(nint self, nint selector) => 0;

    [UnmanagedCallersOnly]
    private static unsafe int GetChannelId(nint self, nint selector, byte* id)
    {
        *id = 7;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static unsafe int OpenChannel(nint self, nint selector, nint* channel, byte id, nint portDelegate)
    {
        *channel = _fakeChannel;
        _portDelegate = portDelegate;
        MainThread.Post(() => ObjC.Send(portDelegate, "rfcommChannelOpenComplete:status:", _fakeChannel, id == 7 ? 0 : 1));
        return 0;
    }

    /// <summary>Sends everything back and reports the write as finished, as the real channel does.</summary>
    [UnmanagedCallersOnly]
    private static unsafe int Write(nint self, nint selector, nint data, ushort length, nint refcon)
    {
        Written.AddRange(new ReadOnlySpan<byte>((void*)data, length));
        ObjC.Send(_portDelegate, "rfcommChannelData:data:length:", _fakeChannel, data, length);
        MainThread.Post(() => ObjC.Send(_portDelegate, "rfcommChannelWriteComplete:refcon:status:", _fakeChannel, refcon, 0));
        return 0;
    }
}
