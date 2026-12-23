using System.Runtime.InteropServices;
using EarPC.Bluetooth;
using EarPC.Linux.App.Interop;

namespace EarPC.Linux.App;

/// <summary>
/// Remembers size, position and monitor of the main window. Wayland places windows itself, so only the size
/// and the maximized state return there.
/// </summary>
internal sealed class LinuxWindowPlacement
{
    private readonly IntPtr _window;
    private readonly bool _canMove;
    private readonly LinuxGtkInterop.DeleteEventCallback _configure;
    private bool _ready;
    private WindowBounds? _requested;
    private long _settledAt;
    private int _offsetX, _offsetY;

    public WindowBounds? Current { get; private set; }

    public LinuxWindowPlacement(IntPtr window, WindowBounds? saved)
    {
        _window = window;
        _canMove = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        Current = saved is { Width: > 0, Height: > 0 } ? saved : null;
        if (Current is { } last)
        {
            WindowBounds target = Fit(last);
            Current = target;
            LinuxGtkInterop.gtk_window_set_default_size(window, target.Width, target.Height);
            if (_canMove)
            {
                LinuxGtkInterop.gtk_window_set_position(window, 0);
                LinuxGtkInterop.gtk_window_move(window, target.Left, target.Top);
                _requested = target.Maximized ? null : target;
            }
            if (target.Maximized)
            {
                LinuxGtkInterop.gtk_window_maximize(window);
            }
        }
        _configure = (_, _, _) =>
        {
            Track();
            return false;
        };
        LinuxGtkInterop.g_signal_connect_data(
            window, "configure-event", Marshal.GetFunctionPointerForDelegate(_configure), IntPtr.Zero, IntPtr.Zero, 0);
    }

    /// <summary>Call once the window is on screen; earlier sizes are only GTK setting it up.</summary>
    public void Start()
    {
        _ready = true;
        _settledAt = Environment.TickCount64 + 1500;
    }

    /// <summary>Call after showing a hidden window, which the window manager would otherwise place anew.</summary>
    public void Restore()
    {
        if (Current is not { Maximized: false } last)
        {
            return;
        }
        WindowBounds target = Fit(last);
        LinuxGtkInterop.gtk_window_resize(_window, target.Width, target.Height);
        if (_canMove)
        {
            LinuxGtkInterop.gtk_window_move(_window, target.Left, target.Top);
        }
    }

    public void Track()
    {
        if (!_ready || !LinuxGtkInterop.gtk_widget_get_visible(_window))
        {
            return;
        }
        LinuxGtkInterop.gtk_window_get_size(_window, out int width, out int height);
        LinuxGtkInterop.gtk_window_get_position(_window, out int x, out int y);
        if (LinuxGtkInterop.gtk_window_is_maximized(_window))
        {
            // Keep the normal size, and the monitor the window is on now.
            WindowBounds normal = Current ?? new WindowBounds(x + 40, y + 40, 1060, 780);
            WindowBounds? now = MonitorAt(x + width / 2, y + height / 2);
            WindowBounds? before = MonitorAt(normal.Left + normal.Width / 2, normal.Top + normal.Height / 2);
            Current = (now is null || now == before
                ? normal
                : normal with
                {
                    Left = now.Left + Math.Max(0, (now.Width - normal.Width) / 2),
                    Top = now.Top + Math.Max(0, (now.Height - normal.Height) / 2)
                }) with { Maximized = true };
            return;
        }
        if (_requested is { } wanted && Environment.TickCount64 < _settledAt &&
            Math.Abs(x - wanted.Left) <= 48 && Math.Abs(y - wanted.Top) <= 48)
        {
            // Window managers may add their frame to the requested place. Without this, the window would creep with every start.
            (_offsetX, _offsetY) = (x - wanted.Left, y - wanted.Top);
        }
        x -= _offsetX;
        y -= _offsetY;
        Current = _canMove || Current is null
            ? new WindowBounds(x, y, width, height)
            : Current with { Width = width, Height = height, Maximized = false };
    }

    private static WindowBounds? MonitorAt(int x, int y) => Area(
        LinuxGtkInterop.gdk_display_get_monitor_at_point(LinuxGtkInterop.gdk_display_get_default(), x, y));

    private static WindowBounds Fit(WindowBounds bounds)
    {
        IntPtr display = LinuxGtkInterop.gdk_display_get_default();
        var areas = Enumerable.Range(0, LinuxGtkInterop.gdk_display_get_n_monitors(display))
            .Select(i => Area(LinuxGtkInterop.gdk_display_get_monitor(display, i))).OfType<WindowBounds>().ToList();
        return areas.Count == 0 ? bounds : bounds.FitTo(areas, Area(LinuxGtkInterop.gdk_display_get_primary_monitor(display)) ?? areas[0]);
    }

    private static WindowBounds? Area(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero)
        {
            return null;
        }
        LinuxGtkInterop.gdk_monitor_get_workarea(monitor, out var area);
        return new WindowBounds(area.X, area.Y, area.Width, area.Height);
    }
}
