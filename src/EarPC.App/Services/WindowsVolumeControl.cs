using System.Runtime.InteropServices;
using EarPC.Bluetooth;
using Microsoft.Win32;

namespace EarPC.App.Services;

/// <summary>
/// Windows gives every part of one device the same container id, so the headphones' sound output is the one whose
/// container is that of their Bluetooth address. This also works with the output of the Alternative A2DP Driver.
/// </summary>
internal sealed class WindowsVolumeControl : IVolumeControl
{
    private const int Render = 0, ActiveOnly = 1, AllContexts = 23, ReadOnly = 0, HeadphonesForm = 3;
    private static readonly PropertyKey ContainerKey = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
    private static readonly PropertyKey FormKey = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
    private static Guid _context = new("6e0f1f0a-52d5-4b0f-9b53-0f6a4d1c7a11");

    public VolumeState? Read(string address) => WithVolume(address, volume =>
    {
        volume.GetMasterVolumeLevelScalar(out float level);
        volume.GetMute(out bool muted);
        return new VolumeState((int)Math.Round(level * 100), muted);
    });

    public void Write(string address, int? percent, bool? muted) => WithVolume<object>(address, volume =>
    {
        if (percent is { } p)
        {
            volume.SetMasterVolumeLevelScalar(p / 100f, ref _context);
        }
        if (muted is { } m)
        {
            volume.SetMute(m, ref _context);
        }
        return null;
    });

    private static T? WithVolume<T>(string address, Func<IAudioEndpointVolume, T?> use) where T : class
    {
        HashSet<Guid> containers = Containers(address);
        if (containers.Count == 0)
        {
            return null;
        }
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (Find(enumerator, containers) is not { } device)
            {
                return null;
            }
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, AllContexts, 0, out object volume);
            try
            {
                return use((IAudioEndpointVolume)volume);
            }
            finally
            {
                Marshal.ReleaseComObject(volume);
                Marshal.ReleaseComObject(device);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    /// <summary>Headphones also have a "Hands-Free" output for calls; music plays through the other one.</summary>
    private static IMMDevice? Find(IMMDeviceEnumerator enumerator, HashSet<Guid> containers)
    {
        enumerator.EnumAudioEndpoints(Render, ActiveOnly, out IMMDeviceCollection devices);
        try
        {
            devices.GetCount(out uint count);
            IMMDevice? calls = null;
            for (uint i = 0; i < count; i++)
            {
                devices.Item(i, out IMMDevice device);
                device.OpenPropertyStore(ReadOnly, out IPropertyStore properties);
                bool ours = containers.Contains(ReadGuid(properties, ContainerKey));
                bool music = ours && ReadUInt(properties, FormKey) == HeadphonesForm;
                Marshal.ReleaseComObject(properties);
                if (music)
                {
                    if (calls is not null)
                    {
                        Marshal.ReleaseComObject(calls);
                    }
                    return device;
                }
                if (ours && calls is null)
                {
                    calls = device;
                }
                else
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            return calls;
        }
        finally
        {
            Marshal.ReleaseComObject(devices);
        }
    }

    private static HashSet<Guid> Containers(string address)
    {
        var found = new HashSet<Guid>();
        if (A2dpStatus.KeyName(address) is not { } name)
        {
            return found;
        }
        using RegistryKey? device = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\BTHENUM\Dev_{name[4..]}");
        foreach (string instance in device?.GetSubKeyNames() ?? [])
        {
            using RegistryKey? key = device!.OpenSubKey(instance);
            if (Guid.TryParse(key?.GetValue("ContainerID") as string, out Guid id) && id != Guid.Empty)
            {
                found.Add(id);
            }
        }
        return found;
    }

    private static Guid ReadGuid(IPropertyStore properties, PropertyKey key)
    {
        properties.GetValue(ref key, out PropVariant value);
        try { return value.Type == 72 && value.Value != 0 ? Marshal.PtrToStructure<Guid>(value.Value) : Guid.Empty; }
        finally { PropVariantClear(ref value); }
    }

    private static uint? ReadUInt(IPropertyStore properties, PropertyKey key)
    {
        properties.GetValue(ref key, out PropVariant value);
        try { return value.Type == 19 ? (uint)value.Value : null; }
        finally { PropVariantClear(ref value); }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey(Guid format, uint id)
    {
        public Guid Format = format;
        public uint Id = id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort Type;
        private readonly ushort _reserved1, _reserved2, _reserved3;
        public nint Value;
        private readonly nint _value2;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    // Methods up to the last one used, in the order of the Windows headers.
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        void GetCount(out uint count);
        void Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(ref Guid iid, int context, nint parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void OpenPropertyStore(int access, out IPropertyStore properties);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(nint notify);
        void UnregisterControlChangeNotify(nint notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float decibels, ref Guid context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float decibels);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint channel, float decibels, ref Guid context);
        void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        void GetChannelVolumeLevel(uint channel, out float decibels);
        void GetChannelVolumeLevelScalar(uint channel, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
