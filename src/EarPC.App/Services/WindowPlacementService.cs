using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using EarPC.Bluetooth;
using Screen = System.Windows.Forms.Screen;

namespace EarPC.App.Services;

/// <summary>Remembers the main window's size, position and monitor, and rescues it from a disconnected monitor.</summary>
internal sealed class WindowPlacementService
{
    private const uint NoZOrderNoActivate = 0x0004 | 0x0010;

    private readonly Window _window;
    private readonly WindowBounds? _saved;
    private WindowBounds? _last;
    private bool _restorePending;

    public WindowPlacementService(Window window, WindowBounds? saved)
    {
        _window = window;
        _saved = saved is { Width: > 0, Height: > 0 } ? saved : null;
        _last = _saved;
        if (_last is not null)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            // WPF applies its own size after creating the native window, so set ours once that is done.
            window.Loaded += (_, _) => Restore();
        }
        window.LocationChanged += (_, _) => Track();
        window.SizeChanged += (_, _) => Track();
        window.StateChanged += (_, _) => Track();
    }

    /// <summary>The bounds to store, or null when the window was never shown normally.</summary>
    public WindowBounds? Current => _last;

    /// <summary>Moves the window to the primary monitor when the one it was on is gone.</summary>
    public void EnsureOnScreen()
    {
        if (_restorePending)
        {
            Restore();
            return;
        }
        if (_last is not { } last || Fit(last) == last)
        {
            return;
        }
        WindowState state = _window.WindowState;
        _window.WindowState = WindowState.Normal;
        Move(Fit(last));
        _window.WindowState = state;
    }

    private void Restore()
    {
        // Take the target first: moving the window already updates the tracked bounds.
        WindowBounds target = Fit(_saved!);
        if (_window.WindowState == WindowState.Minimized)
        {
            // Started in the tray; the first opening from there restores it.
            _restorePending = true;
            return;
        }
        _restorePending = false;
        Move(target);
        // Moving to a monitor with another scale makes Windows resize the window, so set the size again there.
        Move(target);
        if (target.Maximized)
        {
            _window.WindowState = WindowState.Maximized;
        }
    }

    private void Track()
    {
        // Ask Windows, because WPF updates WindowState only after the size already changed.
        if (!_window.IsLoaded || !_window.IsVisible || _restorePending || IsIconic(Handle))
        {
            return;
        }
        if (IsZoomed(Handle))
        {
            // Restoring opens it maximized on the monitor where it is now, so follow it there.
            if (_last is { } last && GetWindowRect(Handle, out Rect max))
            {
                Screen now = Screen.FromRectangle(new System.Drawing.Rectangle(max.Left, max.Top, max.Right - max.Left, max.Bottom - max.Top));
                Screen before = Screen.FromRectangle(new System.Drawing.Rectangle(last.Left, last.Top, last.Width, last.Height));
                _last = now.DeviceName == before.DeviceName
                    ? last with { Maximized = true }
                    : last with
                    {
                        Left = now.WorkingArea.Left + Math.Max(0, (now.WorkingArea.Width - last.Width) / 2),
                        Top = now.WorkingArea.Top + Math.Max(0, (now.WorkingArea.Height - last.Height) / 2),
                        Maximized = true
                    };
            }
            return;
        }
        if (GetWindowRect(Handle, out Rect r))
        {
            _last = new WindowBounds(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }
    }

    private nint Handle => new WindowInteropHelper(_window).Handle;

    private void Move(WindowBounds b) => SetWindowPos(Handle, 0, b.Left, b.Top, b.Width, b.Height, NoZOrderNoActivate);

    private static WindowBounds Fit(WindowBounds bounds) =>
        bounds.FitTo(Screen.AllScreens.Select(s => Area(s)), Area(Screen.PrimaryScreen ?? Screen.AllScreens[0]));

    private static WindowBounds Area(Screen screen) =>
        new(screen.WorkingArea.Left, screen.WorkingArea.Top, screen.WorkingArea.Width, screen.WorkingArea.Height);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
