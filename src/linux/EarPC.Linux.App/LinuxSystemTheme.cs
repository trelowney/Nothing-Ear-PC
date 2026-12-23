using System.Runtime.InteropServices;
using EarPC.Linux.App.Interop;
using Tmds.DBus;

namespace EarPC.Linux.App;

[DBusInterface("org.freedesktop.portal.Settings")]
public interface IPortalSettings : IDBusObject
{
    Task<object> ReadAsync(string group, string key);
    Task<IDisposable> WatchSettingChangedAsync(Action<(string group, string key, object value)> handler);
}

/// <summary>Follows the light or dark preference of the desktop through the settings portal, else the GTK theme name.</summary>
internal sealed class LinuxSystemTheme
{
    private const string Group = "org.freedesktop.appearance";
    private const string Key = "color-scheme";

    private volatile int _preference;
    private IDisposable? _subscription;

    public event Action? Changed;

    public bool UsesLight => _preference switch
    {
        1 => false,
        2 => true,
        _ => ReadGtkThemeName() is { Length: > 0 } name && !name.Contains("dark", StringComparison.OrdinalIgnoreCase)
    };

    public async Task ConnectAsync(string serviceName = "org.freedesktop.portal.Desktop")
    {
        try
        {
            var portal = Connection.Session.CreateProxy<IPortalSettings>(serviceName, new ObjectPath("/org/freedesktop/portal/desktop"));
            _subscription = await portal.WatchSettingChangedAsync(change =>
            {
                if (change.group == Group && change.key == Key)
                {
                    Update(change.value);
                }
            }).ConfigureAwait(false);
            Update(await portal.ReadAsync(Group, Key).ConfigureAwait(false));
        }
        catch (Exception)
        {
            // Desktops without the portal keep using the GTK theme name.
        }
    }

    private void Update(object value)
    {
        if (value is uint preference && preference != _preference)
        {
            _preference = (int)preference;
            Changed?.Invoke();
        }
    }

    private static string? ReadGtkThemeName()
    {
        const nuint stringType = 16 << 2;
        try
        {
            IntPtr settings = LinuxGtkInterop.gtk_settings_get_default();
            if (settings == IntPtr.Zero)
            {
                return null;
            }
            IntPtr value = Marshal.AllocHGlobal(24);
            try
            {
                Marshal.Copy(new byte[24], 0, value, 24);
                LinuxGtkInterop.g_value_init(value, stringType);
                LinuxGtkInterop.g_object_get_property(settings, "gtk-theme-name", value);
                string? name = Marshal.PtrToStringUTF8(LinuxGtkInterop.g_value_get_string(value));
                LinuxGtkInterop.g_value_unset(value);
                return name;
            }
            finally
            {
                Marshal.FreeHGlobal(value);
            }
        }
        catch (DllNotFoundException)
        {
            return null;
        }
    }
}
