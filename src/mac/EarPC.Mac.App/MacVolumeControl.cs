using System.Runtime.InteropServices;
using EarPC.Bluetooth;

namespace EarPC.Mac.App;

/// <summary>CoreAudio names Bluetooth outputs after their address: "AA-BB-CC-DD-EE-FF:output".</summary>
internal sealed unsafe class MacVolumeControl : IVolumeControl
{
    private const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const uint SystemObject = 1;
    private static readonly uint Global = Code("glob"), Output = Code("outp");
    private static readonly uint DeviceList = Code("dev#"), DeviceUid = Code("uid "), Streams = Code("stm#");
    // The main volume is the one of the system's own slider. It is provided by AudioToolbox and missing for some devices.
    private static readonly uint MainVolume = Code("vmvc"), ChannelVolume = Code("volm"), Mute = Code("mute");
    /// <summary>Volume to return to on devices without mute.</summary>
    private readonly Dictionary<string, float> _beforeMute = [];

    static MacVolumeControl() => NativeLibrary.TryLoad("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox", out _);

    public VolumeState? Read(string address)
    {
        uint device = Find(address);
        if (device == 0 || GetVolume(device) is not { } volume)
        {
            return null;
        }
        bool muted = CanMute(device) ? Get<uint>(device, Mute, Output) == 1 : volume == 0 && _beforeMute.ContainsKey(address);
        return new VolumeState((int)Math.Round(volume * 100), muted);
    }

    public void Write(string address, int? percent, bool? muted)
    {
        uint device = Find(address);
        if (device == 0)
        {
            return;
        }
        if (percent is { } p)
        {
            _beforeMute.Remove(address);
            SetVolume(device, p / 100f);
        }
        if (muted is not { } m)
        {
            return;
        }
        if (CanMute(device))
        {
            Set(device, Mute, 0, m ? 1u : 0u);
        }
        else if (m)
        {
            _beforeMute[address] = GetVolume(device) ?? 0;
            SetVolume(device, 0);
        }
        else if (_beforeMute.Remove(address, out float before))
        {
            SetVolume(device, before);
        }
    }

    private static uint Find(string address)
    {
        string wanted = address.Replace(':', '-');
        return wanted.Length == 0 ? 0 : Outputs().FirstOrDefault(d => d.Uid.Replace(':', '-').Contains(wanted, StringComparison.OrdinalIgnoreCase)).Id;
    }

    /// <summary>Every device that can play sound.</summary>
    public static List<(uint Id, string Uid)> Outputs()
    {
        var found = new List<(uint, string)>();
        var address = new PropertyAddress(DeviceList, Global, 0);
        if (AudioObjectGetPropertyDataSize(SystemObject, &address, 0, 0, out uint size) != 0 || size == 0)
        {
            return found;
        }
        var ids = new uint[size / sizeof(uint)];
        fixed (uint* p = ids)
        {
            if (AudioObjectGetPropertyData(SystemObject, &address, 0, 0, ref size, p) != 0)
            {
                return found;
            }
        }
        foreach (uint id in ids.Take((int)(size / sizeof(uint))))
        {
            var streams = new PropertyAddress(Streams, Output, 0);
            if (AudioObjectGetPropertyDataSize(id, &streams, 0, 0, out uint bytes) == 0 && bytes > 0 && Get<nint>(id, DeviceUid, Global) is { } uid && uid != 0)
            {
                found.Add((id, ObjC.Text(uid) ?? ""));
                ObjC.Release(uid);
            }
        }
        return found;
    }

    public static float? GetVolume(uint device) =>
        Get<float>(device, MainVolume, Output) ?? Get<float>(device, ChannelVolume, Output) ?? Get<float>(device, ChannelVolume, Output, 1);

    public static bool SetVolume(uint device, float volume)
    {
        if (Set(device, MainVolume, 0, volume) || Set(device, ChannelVolume, 0, volume))
        {
            return true;
        }
        bool left = Set(device, ChannelVolume, 1, volume), right = Set(device, ChannelVolume, 2, volume);
        return left || right;
    }

    private static bool CanMute(uint device) => IsSettable(device, new PropertyAddress(Mute, Output, 0));

    private static bool IsSettable(uint device, PropertyAddress address) =>
        AudioObjectHasProperty(device, &address) != 0 && AudioObjectIsPropertySettable(device, &address, out byte settable) == 0 && settable != 0;

    private static T? Get<T>(uint device, uint property, uint scope, uint element = 0) where T : unmanaged
    {
        var address = new PropertyAddress(property, scope, element);
        T value = default;
        uint size = (uint)sizeof(T);
        return AudioObjectHasProperty(device, &address) != 0 && AudioObjectGetPropertyData(device, &address, 0, 0, ref size, &value) == 0 ? value : null;
    }

    private static bool Set<T>(uint device, uint property, uint element, T value) where T : unmanaged
    {
        var address = new PropertyAddress(property, Output, element);
        return IsSettable(device, address) && AudioObjectSetPropertyData(device, &address, 0, 0, (uint)sizeof(T), &value) == 0;
    }

    private static uint Code(string text) => (uint)(text[0] << 24 | text[1] << 16 | text[2] << 8 | text[3]);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PropertyAddress(uint selector, uint scope, uint element)
    {
        public readonly uint Selector = selector, Scope = scope, Element = element;
    }

    [DllImport(CoreAudio)] private static extern byte AudioObjectHasProperty(uint id, PropertyAddress* address);
    [DllImport(CoreAudio)] private static extern int AudioObjectIsPropertySettable(uint id, PropertyAddress* address, out byte settable);
    [DllImport(CoreAudio)] private static extern int AudioObjectGetPropertyDataSize(uint id, PropertyAddress* address, uint qualifierSize, nint qualifier, out uint size);
    [DllImport(CoreAudio)] private static extern int AudioObjectGetPropertyData(uint id, PropertyAddress* address, uint qualifierSize, nint qualifier, ref uint size, void* data);
    [DllImport(CoreAudio)] private static extern int AudioObjectSetPropertyData(uint id, PropertyAddress* address, uint qualifierSize, nint qualifier, uint size, void* data);
}
