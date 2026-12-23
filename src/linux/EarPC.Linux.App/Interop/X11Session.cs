using System.Runtime.InteropServices;
using EarPC.Bluetooth;
using EarPC.Linux.Core;

namespace EarPC.Linux.App.Interop;

/// <summary>
/// Global shortcuts and the active window on X11, over its own connection. Everything runs on the GTK thread.
/// Wayland offers neither to ordinary apps, so <see cref="TryOpen"/> returns null there.
/// </summary>
internal sealed class X11Session : IDisposable
{
    private const string X11 = "libX11.so.6";
    private const int KeyPress = 2, KeyRelease = 3, GrabModeAsync = 1;
    private static readonly uint[] LockVariants = [0, X11Keys.CapsLock, X11Keys.NumLock, X11Keys.CapsLock | X11Keys.NumLock];

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ErrorHandler(IntPtr display, IntPtr error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FdCallback(int fd, int condition, IntPtr data);

    [DllImport(X11)] private static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(X11)] private static extern int XCloseDisplay(IntPtr display);
    [DllImport(X11)] private static extern nuint XDefaultRootWindow(IntPtr display);
    [DllImport(X11)] private static extern int XConnectionNumber(IntPtr display);
    [DllImport(X11)] private static extern int XSync(IntPtr display, int discard);
    [DllImport(X11)] private static extern int XPending(IntPtr display);
    [DllImport(X11)] private static extern int XNextEvent(IntPtr display, IntPtr xevent);
    [DllImport(X11)] private static extern byte XKeysymToKeycode(IntPtr display, nuint keysym);
    [DllImport(X11)] private static extern int XGrabKey(IntPtr display, int keycode, uint modifiers, nuint window, int ownerEvents, int pointerMode, int keyboardMode);
    [DllImport(X11)] private static extern int XUngrabKey(IntPtr display, int keycode, uint modifiers, nuint window);
    [DllImport(X11)] private static extern int XkbSetDetectableAutoRepeat(IntPtr display, int detectable, IntPtr supported);
    [DllImport(X11)] private static extern nuint XInternAtom(IntPtr display, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int onlyIfExists);
    [DllImport(X11)] private static extern IntPtr XSetErrorHandler(IntPtr handler);
    [DllImport(X11)] private static extern int XFree(IntPtr data);
    [DllImport(X11)] private static extern int XGetWindowProperty(
        IntPtr display, nuint window, nuint property, nint offset, nint length, int delete, nuint type,
        out nuint actualType, out int actualFormat, out nuint items, out nuint bytesAfter, out IntPtr data);

    [DllImport("libglib-2.0.so.0")] private static extern uint g_unix_fd_add(int fd, int condition, IntPtr callback, IntPtr data);
    [DllImport("libglib-2.0.so.0")] private static extern int g_source_remove(uint id);

    private readonly IntPtr _display;
    private readonly nuint _root;
    private readonly IntPtr _event = Marshal.AllocHGlobal(256);
    private readonly ErrorHandler _errorHandler;
    private readonly FdCallback _fdCallback;
    private readonly uint _source;
    private readonly Dictionary<(uint KeyCode, uint Modifiers), string> _shortcuts = [];
    private bool _failed;
    private uint _heldKey;

    public event Action<string>? ActionRequested;

    /// <summary>Null on Wayland or without libX11.</summary>
    public static X11Session? TryOpen()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
            string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        try
        {
            IntPtr display = XOpenDisplay(IntPtr.Zero);
            return display == IntPtr.Zero ? null : new X11Session(display);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private X11Session(IntPtr display)
    {
        _display = display;
        _root = XDefaultRootWindow(display);
        _errorHandler = (_, _) =>
        {
            _failed = true;
            return 0;
        };
        // Holding a key then reports one press instead of many.
        XkbSetDetectableAutoRepeat(display, 1, IntPtr.Zero);
        _fdCallback = (_, _, _) =>
        {
            ReadEvents();
            return 1;
        };
        _source = g_unix_fd_add(XConnectionNumber(display), 1, Marshal.GetFunctionPointerForDelegate(_fdCallback), IntPtr.Zero);
    }

    /// <summary>Replaces all shortcuts. Returns those another program already uses.</summary>
    public IReadOnlyList<string> SetShortcuts(bool enabled, IReadOnlyDictionary<string, string> stored)
    {
        foreach (var (code, modifiers) in _shortcuts.Keys)
        {
            Trap(() => Ungrab((int)code, modifiers));
        }
        _shortcuts.Clear();
        _heldKey = 0;

        var refused = new List<string>();
        foreach (var (id, _, _) in enabled ? HotkeyActions.All : [])
        {
            if (!HotkeyGesture.TryParse(HotkeyActions.Resolve(stored, id), out var gesture) || gesture is null)
            {
                continue;
            }
            uint modifiers = X11Keys.ToModifiers(gesture);
            int code = XKeysymToKeycode(_display, X11Keys.ToKeySym(gesture));
            bool grabbed = code != 0 && Trap(() =>
            {
                foreach (uint locks in LockVariants)
                {
                    XGrabKey(_display, code, modifiers | locks, _root, 0, GrabModeAsync, GrabModeAsync);
                }
            });
            if (grabbed)
            {
                _shortcuts[((uint)code, modifiers)] = id;
            }
            else
            {
                Trap(() => Ungrab(code, modifiers));
                refused.Add(gesture.ToString());
            }
        }
        return refused;
    }

    private void Ungrab(int code, uint modifiers)
    {
        foreach (uint locks in LockVariants)
        {
            XUngrabKey(_display, code, modifiers | locks, _root);
        }
    }

    /// <summary>Process id of the program whose window is active, or null.</summary>
    public int? GetActiveProcess()
    {
        int? pid = null;
        Trap(() =>
        {
            if (ReadNumber(_root, "_NET_ACTIVE_WINDOW") is { } window and not 0)
            {
                pid = (int?)ReadNumber(window, "_NET_WM_PID");
            }
        });
        ReadEvents();
        return pid;
    }

    private nuint? ReadNumber(nuint window, string property)
    {
        nuint atom = XInternAtom(_display, property, 1);
        if (atom == 0 || XGetWindowProperty(_display, window, atom, 0, 1, 0, 0, out _, out int format, out nuint items, out _, out IntPtr data) != 0)
        {
            return null;
        }
        // Xlib hands out 32-bit values as native longs.
        nuint? value = data != IntPtr.Zero && format == 32 && items > 0 ? (nuint)Marshal.ReadIntPtr(data) : null;
        if (data != IntPtr.Zero)
        {
            XFree(data);
        }
        return value;
    }

    /// <summary>X11 reports failures later through a handler shared by the process, so borrow it and wait.</summary>
    private bool Trap(Action action)
    {
        _failed = false;
        IntPtr previous = XSetErrorHandler(Marshal.GetFunctionPointerForDelegate(_errorHandler));
        try
        {
            action();
            XSync(_display, 0);
        }
        finally
        {
            XSetErrorHandler(previous);
        }
        return !_failed;
    }

    private void ReadEvents()
    {
        while (XPending(_display) > 0)
        {
            XNextEvent(_display, _event);
            int type = Marshal.ReadInt32(_event);
            if (type is not (KeyPress or KeyRelease))
            {
                continue;
            }
            // Offsets of state and keycode in XKeyEvent on 64-bit systems.
            uint state = (uint)Marshal.ReadInt32(_event, 80);
            uint code = (uint)Marshal.ReadInt32(_event, 84);
            if (type == KeyRelease)
            {
                _heldKey = code == _heldKey ? 0 : _heldKey;
                continue;
            }
            uint modifiers = state & (X11Keys.Shift | X11Keys.Control | X11Keys.Alt | X11Keys.Super);
            if (code != _heldKey && _shortcuts.TryGetValue((code, modifiers), out string? action))
            {
                _heldKey = code;
                ActionRequested?.Invoke(action);
            }
        }
    }

    public void Dispose()
    {
        g_source_remove(_source);
        XCloseDisplay(_display);
        Marshal.FreeHGlobal(_event);
    }
}
