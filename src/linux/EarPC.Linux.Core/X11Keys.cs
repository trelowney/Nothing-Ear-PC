using EarPC.Bluetooth;

namespace EarPC.Linux.Core;

/// <summary>Translates a shortcut stored with Windows key codes to X11 key symbols and modifiers.</summary>
public static class X11Keys
{
    public const uint Shift = 1, CapsLock = 2, Control = 4, Alt = 8, NumLock = 16, Super = 64;

    public static uint ToModifiers(HotkeyGesture gesture) =>
        ((gesture.Modifiers & HotkeyGesture.Control) != 0 ? Control : 0) |
        ((gesture.Modifiers & HotkeyGesture.Alt) != 0 ? Alt : 0) |
        ((gesture.Modifiers & HotkeyGesture.Shift) != 0 ? Shift : 0) |
        ((gesture.Modifiers & HotkeyGesture.Win) != 0 ? Super : 0);

    public static uint ToKeySym(HotkeyGesture gesture) => gesture.VirtualKey switch
    {
        >= 'A' and <= 'Z' and var letter => letter + 32,
        >= '0' and <= '9' and var digit => digit,
        >= 0x70 and <= 0x87 and var function => 0xFFBE + (function - 0x70),
        >= 0x60 and <= 0x69 and var pad => 0xFFB0 + (pad - 0x60),
        0x20 => 0x20,
        0x21 => 0xFF55,
        0x22 => 0xFF56,
        0x23 => 0xFF57,
        0x24 => 0xFF50,
        0x25 => 0xFF51,
        0x26 => 0xFF52,
        0x27 => 0xFF53,
        0x28 => 0xFF54,
        0x2D => 0xFF63,
        _ => 0
    };
}
