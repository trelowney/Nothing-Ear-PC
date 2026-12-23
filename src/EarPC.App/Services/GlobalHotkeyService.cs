using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using EarPC.Bluetooth;

namespace EarPC.App.Services;

/// <summary>
/// Registers opt-in, user-configurable system-wide hotkeys via Win32 RegisterHotKey.
/// </summary>
internal sealed class GlobalHotkeyService(Window window) : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private const int FirstId = 0x4101;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Dictionary<int, string> _registered = [];
    private HwndSource? _source;
    private IntPtr _handle;

    public event Action<string>? ActionRequested;

    /// <summary>Replaces all registrations. Returns shortcuts Windows refused, usually because another program owns them.</summary>
    public IReadOnlyList<string> Apply(bool enabled, IReadOnlyDictionary<string, string> hotkeys)
    {
        Unregister();
        var refused = new List<string>();
        _handle = new WindowInteropHelper(window).Handle;
        if (!enabled || _handle == IntPtr.Zero || HwndSource.FromHwnd(_handle) is not { } source)
        {
            return refused;
        }

        _source = source;
        _source.AddHook(WndProc);
        for (int i = 0; i < HotkeyActions.All.Count; i++)
        {
            string action = HotkeyActions.All[i].Id;
            if (!HotkeyGesture.TryParse(HotkeyActions.Resolve(hotkeys, action), out HotkeyGesture? gesture))
            {
                continue;
            }
            if (RegisterHotKey(_handle, FirstId + i, gesture!.Modifiers | ModNoRepeat, gesture.VirtualKey))
            {
                _registered[FirstId + i] = action;
            }
            else
            {
                refused.Add(gesture.ToString());
            }
        }
        return refused;
    }

    private void Unregister()
    {
        foreach (int id in _registered.Keys)
        {
            UnregisterHotKey(_handle, id);
        }
        _registered.Clear();
        _source?.RemoveHook(WndProc);
        _source = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && _registered.TryGetValue(wParam.ToInt32(), out string? action))
        {
            handled = true;
            ActionRequested?.Invoke(action);
        }
        return IntPtr.Zero;
    }

    public void Dispose() => Unregister();
}
