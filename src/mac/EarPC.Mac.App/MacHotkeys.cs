using System.Runtime.InteropServices;
using EarPC.Bluetooth;

namespace EarPC.Mac.App;

/// <summary>System-wide shortcuts. RegisterEventHotKey needs no permission, unlike watching the keyboard.</summary>
internal static unsafe class MacHotkeys
{
    private const string Carbon = "/System/Library/Frameworks/Carbon.framework/Carbon";
    private const uint Signature = 0x45617250; // 'EarP'

    [StructLayout(LayoutKind.Sequential)]
    private struct HotKeyId
    {
        public uint Signature;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventType
    {
        public uint Class;
        public uint Kind;
    }

    [DllImport(Carbon)] private static extern nint GetApplicationEventTarget();
    [DllImport(Carbon)] private static extern int InstallEventHandler(nint target, delegate* unmanaged<nint, nint, nint, int> handler, uint count, EventType* types, nint data, nint* reference);
    [DllImport(Carbon)] private static extern int RegisterEventHotKey(uint keyCode, uint modifiers, HotKeyId id, nint target, uint options, out nint reference);
    [DllImport(Carbon)] private static extern int UnregisterEventHotKey(nint reference);
    [DllImport(Carbon)] private static extern int GetEventParameter(nint e, uint name, uint type, nint actualType, nuint size, nint actualSize, HotKeyId* value);
    [DllImport(Carbon)] private static extern nint TISCopyCurrentKeyboardLayoutInputSource();
    [DllImport(Carbon)] private static extern nint TISGetInputSourceProperty(nint source, nint key);
    [DllImport(Carbon)] private static extern byte LMGetKbdType();
    [DllImport(Carbon)] private static extern int UCKeyTranslate(nint layout, ushort keyCode, ushort action, uint modifiers, uint keyboardType, uint options, uint* deadKeys, nuint maxLength, nuint* length, char* text);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] private static extern nint CFDataGetBytePtr(nint data);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] private static extern void CFRelease(nint o);

    private static readonly List<nint> Registered = [];
    private static bool _installed;

    public static event Action<string>? ActionRequested;

    /// <summary>Replaces all shortcuts. Returns those that could not be registered.</summary>
    public static IReadOnlyList<string> Set(bool enabled, IReadOnlyDictionary<string, string> stored)
    {
        foreach (nint reference in Registered)
        {
            UnregisterEventHotKey(reference);
        }
        Registered.Clear();
        if (!enabled)
        {
            return [];
        }
        if (!_installed)
        {
            var type = new EventType { Class = 0x6B657962, Kind = 5 }; // 'keyb', hot key pressed
            InstallEventHandler(GetApplicationEventTarget(), &Pressed, 1, &type, 0, null);
            _installed = true;
        }

        var refused = new List<string>();
        for (int i = 0; i < HotkeyActions.All.Count; i++)
        {
            if (!HotkeyGesture.TryParse(HotkeyActions.Resolve(stored, HotkeyActions.All[i].Id), out var gesture) || gesture is null)
            {
                continue;
            }
            uint modifiers = ((gesture.Modifiers & HotkeyGesture.Win) != 0 ? 0x100u : 0) | ((gesture.Modifiers & HotkeyGesture.Shift) != 0 ? 0x200u : 0) |
                             ((gesture.Modifiers & HotkeyGesture.Alt) != 0 ? 0x800u : 0) | ((gesture.Modifiers & HotkeyGesture.Control) != 0 ? 0x1000u : 0);
            if (ToKeyCode((uint)gesture.VirtualKey) is { } code &&
                RegisterEventHotKey(code, modifiers, new HotKeyId { Signature = Signature, Id = (uint)i }, GetApplicationEventTarget(), 0, out nint reference) == 0)
            {
                Registered.Add(reference);
            }
            else
            {
                refused.Add(gesture.ToString());
            }
        }
        return refused;
    }

    [UnmanagedCallersOnly]
    private static int Pressed(nint call, nint e, nint data)
    {
        HotKeyId id;
        if (GetEventParameter(e, 0x2D2D2D2D, 0x686B6964, 0, (nuint)sizeof(HotKeyId), 0, &id) == 0 && // '----', 'hkid'
            id.Signature == Signature && id.Id < HotkeyActions.All.Count)
        {
            string action = HotkeyActions.All[(int)id.Id].Id;
            MainThread.Guard(() => ActionRequested?.Invoke(action));
        }
        return 0;
    }

    /// <summary>Mac key code for a Windows virtual key. Letters follow the current layout, so QWERTZ and AZERTY work.</summary>
    internal static uint? ToKeyCode(uint virtualKey)
    {
        if (virtualKey is >= 'A' and <= 'Z' && FindLetter((char)(virtualKey + 32)) is { } typed)
        {
            return typed;
        }
        return virtualKey switch
        {
            >= 'A' and <= 'Z' => (uint)Letters[(int)virtualKey - 'A'],
            >= '0' and <= '9' => (uint)Digits[(int)virtualKey - '0'],
            >= 0x60 and <= 0x69 => (uint)Pad[(int)virtualKey - 0x60],
            >= 0x70 and <= 0x83 => (uint)Function[(int)virtualKey - 0x70],
            0x20 => 49, 0x21 => 116, 0x22 => 121, 0x23 => 119, 0x24 => 115,
            0x25 => 123, 0x26 => 126, 0x27 => 124, 0x28 => 125, 0x2D => 114,
            _ => null
        };
    }

    // Positions on an ANSI keyboard: A-Z, 0-9, numeric pad 0-9 and F1-F20.
    private static ReadOnlySpan<byte> Letters => [0, 11, 8, 2, 14, 3, 5, 4, 34, 38, 40, 37, 46, 45, 31, 35, 12, 15, 1, 17, 32, 9, 13, 7, 16, 6];
    private static ReadOnlySpan<byte> Digits => [29, 18, 19, 20, 21, 23, 22, 26, 28, 25];
    private static ReadOnlySpan<byte> Pad => [82, 83, 84, 85, 86, 87, 88, 89, 91, 92];
    private static ReadOnlySpan<byte> Function => [122, 120, 99, 118, 96, 97, 98, 100, 101, 109, 103, 111, 105, 107, 113, 106, 64, 79, 80, 90];

    private static uint? FindLetter(char letter)
    {
        nint source = TISCopyCurrentKeyboardLayoutInputSource();
        if (source == 0)
        {
            return null;
        }
        try
        {
            nint key = Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(Carbon), "kTISPropertyUnicodeKeyLayoutData"));
            nint data = TISGetInputSourceProperty(source, key);
            nint layout = data == 0 ? 0 : CFDataGetBytePtr(data);
            char* text = stackalloc char[4];
            for (ushort code = 0; layout != 0 && code < 51; code++)
            {
                uint dead = 0;
                nuint length = 0;
                if (UCKeyTranslate(layout, code, 3, 0, LMGetKbdType(), 1, &dead, 4, &length, text) == 0 && length == 1 && text[0] == letter)
                {
                    return code;
                }
            }
            return null;
        }
        finally
        {
            CFRelease(source);
        }
    }
}
