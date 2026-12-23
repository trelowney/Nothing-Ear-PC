using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using EarPC.Bluetooth;
using EarPC.Linux.App.Interop;
using EarPC.Linux.Bluetooth.DBus;
using Tmds.DBus;

[assembly: InternalsVisibleTo("Tmds.DBus.Emit")]

namespace EarPC.Linux.App.Tray;

[DBusInterface("org.kde.StatusNotifierWatcher")]
public interface IStatusNotifierWatcher : IDBusObject
{
    Task RegisterStatusNotifierItemAsync(string service);
}

[Dictionary]
public sealed class StatusNotifierItemProperties
{
    public string Category { get; set; } = "ApplicationStatus";
    public string Id { get; set; } = "nothing-ear-pc";
    public string Title { get; set; } = "Nothing Ear (PC)";
    public string Status { get; set; } = "Active";
    public uint WindowId { get; set; } = 0;
    public string IconName { get; set; } = string.Empty;
    public (int Width, int Height, byte[] Argb32Data)[] IconPixmap { get; set; } = [];
    public string OverlayIconName { get; set; } = string.Empty;
    public (int Width, int Height, byte[] Argb32Data)[] OverlayIconPixmap { get; set; } = [];
    public string AttentionIconName { get; set; } = string.Empty;
    public (int Width, int Height, byte[] Argb32Data)[] AttentionIconPixmap { get; set; } = [];
    public string AttentionMovieName { get; set; } = string.Empty;
    public (string IconName, (int Width, int Height, byte[] Argb32Data)[] IconPixmap, string Title, string Description) ToolTip { get; set; }
        = (string.Empty, [], "Nothing Ear (PC)", "Disconnected");
    public bool ItemIsMenu { get; set; } = false;
    public ObjectPath Menu { get; set; } = new("/MenuBar");
}

[DBusInterface("org.kde.StatusNotifierItem")]
public interface IStatusNotifierItem : IDBusObject
{
    Task ActivateAsync(int x, int y);
    Task SecondaryActivateAsync(int x, int y);
    Task ContextMenuAsync(int x, int y);
    Task ScrollAsync(int delta, string orientation);

    Task<IDisposable> WatchNewTitleAsync(Action handler);
    Task<IDisposable> WatchNewIconAsync(Action handler);
    Task<IDisposable> WatchNewAttentionIconAsync(Action handler);
    Task<IDisposable> WatchNewOverlayIconAsync(Action handler);
    Task<IDisposable> WatchNewToolTipAsync(Action handler);
    Task<IDisposable> WatchNewStatusAsync(Action<string> handler);

    Task<object> GetAsync(string prop);
    Task<StatusNotifierItemProperties> GetAllAsync();
    Task SetAsync(string prop, object val);
    Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
}

[Dictionary]
public sealed class DBusMenuProperties
{
    public uint Version { get; set; } = 3;
    public string TextDirection { get; set; } = "ltr";
    public string Status { get; set; } = "normal";
    public string[] IconThemePath { get; set; } = [];
}

[DBusInterface("com.canonical.dbusmenu")]
public interface IDBusMenu : IDBusObject
{
    Task<(uint revision, (int id, IDictionary<string, object> properties, object[] children) layout)> GetLayoutAsync(
        int parentId,
        int recursionDepth,
        string[] propertyNames);

    Task<(int id, IDictionary<string, object> properties)[]> GetGroupPropertiesAsync(int[] ids, string[] propertyNames);
    Task<object> GetPropertyAsync(int id, string name);
    Task EventAsync(int id, string eventId, object data, uint timestamp);
    Task<int[]> EventGroupAsync((int id, string eventId, object data, uint timestamp)[] events);
    Task<bool> AboutToShowAsync(int id);
    Task<(int[] updatesNeeded, int[] idErrors)> AboutToShowGroupAsync(int[] ids);

    Task<IDisposable> WatchItemsPropertiesUpdatedAsync(
        Action<((int id, IDictionary<string, object> properties)[] updatedProps, (int id, string[] removedProps)[] removedProps)> handler);
    Task<IDisposable> WatchLayoutUpdatedAsync(Action<(uint revision, int parent)> handler);
    Task<IDisposable> WatchItemActivationRequestedAsync(Action<(int id, uint timestamp)> handler);

    Task<object> GetAsync(string prop);
    Task<DBusMenuProperties> GetAllAsync();
    Task SetAsync(string prop, object val);
    Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler);
}

/// <summary>
/// Cross-desktop Linux system tray service implementing freedesktop/KDE <c>StatusNotifierItem</c>
/// + <c>com.canonical.dbusmenu</c> over session D-Bus (KDE Plasma, GNOME AppIndicator, XFCE, Waybar, Hyprland).
/// </summary>
public sealed class StatusNotifierItemTrayService : IAsyncDisposable
{
    public const int MenuIdRoot = 0;
    public const int MenuIdStatus = 1;
    public const int MenuIdSep1 = 2;
    public const int MenuIdFlyout = 3;
    public const int MenuIdOpenApp = 4;
    public const int MenuIdBluetooth = 5;
    public const int MenuIdSep2 = 6;
    public const int MenuIdQuit = 7;

    private readonly SniItemObject _sniObject;
    private readonly DBusMenuObject _menuObject;
    private readonly string _serviceName;

    private Connection? _connection;
    private bool _ownsConnection;
    private readonly object _stateLock = new();
    private IDisposable? _watcherOwnerSub;
    private (int Width, int Height, byte[] Argb32Data)[] _darkPixmap = [];
    private (int Width, int Height, byte[] Argb32Data)[] _lightPixmap = [];
    private bool _isLightTheme;

    public event Action? ActivateRequested;
    public event Action? OpenWindowRequested;
    public event Action? BluetoothSettingsRequested;
    public event Action? QuitRequested;

    public string ServiceName => _serviceName;
    public bool IsTrayHostAvailable { get; private set; }

    public StatusNotifierItemTrayService(Connection? connection = null)
    {
        _connection = connection;
        _serviceName = $"org.kde.StatusNotifierItem-{Environment.ProcessId}-1";
        _sniObject = new SniItemObject(this);
        _menuObject = new DBusMenuObject(this);
    }

    public Task InitializeAsync(IntPtr darkPixbuf, IntPtr lightPixbuf, bool isLightTheme)
    {
        // Convert native GdkPixbuf pixel buffers on the caller (GTK) thread before async D-Bus calls.
        var dark = darkPixbuf != IntPtr.Zero ? ConvertPixbufToArgb32(darkPixbuf) : (0, 0, Array.Empty<byte>());
        var light = lightPixbuf != IntPtr.Zero ? ConvertPixbufToArgb32(lightPixbuf) : (0, 0, Array.Empty<byte>());
        return InitializeAsync(dark, light, isLightTheme);
    }

    public async Task InitializeAsync(
        (int Width, int Height, byte[] Data) dark,
        (int Width, int Height, byte[] Data) light,
        bool isLightTheme)
    {
        lock (_stateLock)
        {
            if (dark.Data.Length > 0)
            {
                _darkPixmap = [(dark.Width, dark.Height, dark.Data)];
            }
            if (light.Data.Length > 0)
            {
                _lightPixmap = [(light.Width, light.Height, light.Data)];
            }
            _isLightTheme = isLightTheme;
            SyncIconPixmapLocked();
        }

        try
        {
            if (_connection is null)
            {
                if (string.IsNullOrWhiteSpace(Address.Session))
                {
                    return;
                }

                _connection = new Connection(Address.Session);
                _ownsConnection = true;
                await _connection.ConnectAsync().ConfigureAwait(false);
            }

            await _connection.RegisterServiceAsync(_serviceName).ConfigureAwait(false);
            await _connection.RegisterObjectAsync(_sniObject).ConfigureAwait(false);
            await _connection.RegisterObjectAsync(_menuObject).ConfigureAwait(false);

            await TryRegisterWithWatcherAsync().ConfigureAwait(false);

            try
            {
                var daemon = _connection.CreateProxy<IDBusDaemon>("org.freedesktop.DBus", new ObjectPath("/org/freedesktop/DBus"));
                _watcherOwnerSub = await daemon.WatchNameOwnerChangedAsync(change =>
                {
                    if (string.Equals(change.name, "org.kde.StatusNotifierWatcher", StringComparison.Ordinal))
                    {
                        if (string.IsNullOrEmpty(change.newOwner))
                        {
                            IsTrayHostAvailable = false;
                        }
                        else
                        {
                            _ = TryRegisterWithWatcherAsync();
                        }
                    }
                }).ConfigureAwait(false);
            }
            catch
            {
                // Watcher restart monitoring is best-effort.
            }
        }
        catch
        {
            // Non-fatal: app remains usable via main GTK window & HeaderBar Flyout button.
        }
    }

    private async Task TryRegisterWithWatcherAsync()
    {
        if (_connection is null)
        {
            return;
        }
        try
        {
            var watcher = _connection.CreateProxy<IStatusNotifierWatcher>(
                "org.kde.StatusNotifierWatcher",
                new ObjectPath("/StatusNotifierWatcher"));
            await watcher.RegisterStatusNotifierItemAsync(_serviceName).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            IsTrayHostAvailable = true;
        }
        catch
        {
            IsTrayHostAvailable = false;
        }
    }

    public void SetTheme(bool isLight)
    {
        lock (_stateLock)
        {
            _isLightTheme = isLight;
            SyncIconPixmapLocked();
        }
        _sniObject.NotifyNewIcon();
    }

    public void UpdateStatus(string statusSummary)
    {
        var summary = string.IsNullOrWhiteSpace(statusSummary) ? UiText.T("Disconnected") : statusSummary.Trim();
        lock (_stateLock)
        {
            _sniObject.Props.ToolTip = (string.Empty, _sniObject.Props.IconPixmap, "Nothing Ear (PC)", summary);
        }
        _menuObject.UpdateStatusLabel($"Nothing Ear (PC) · {summary}");
        _sniObject.NotifyNewToolTip();
    }

    private void SyncIconPixmapLocked()
    {
        var chosen = _isLightTheme && _lightPixmap.Length > 0
            ? _lightPixmap
            : (_darkPixmap.Length > 0 ? _darkPixmap : _lightPixmap);

        _sniObject.Props.IconPixmap = chosen;
        _sniObject.Props.ToolTip = (
            string.Empty,
            chosen,
            _sniObject.Props.ToolTip.Title,
            _sniObject.Props.ToolTip.Description);
    }

    internal static (int Width, int Height, byte[] Data) ConvertPixbufToArgb32(IntPtr pixbuf)
    {
        var width = LinuxGtkInterop.gdk_pixbuf_get_width(pixbuf);
        var height = LinuxGtkInterop.gdk_pixbuf_get_height(pixbuf);
        var stride = LinuxGtkInterop.gdk_pixbuf_get_rowstride(pixbuf);
        var channels = LinuxGtkInterop.gdk_pixbuf_get_n_channels(pixbuf);
        var pixels = LinuxGtkInterop.gdk_pixbuf_get_pixels(pixbuf);

        if (width <= 0 || height <= 0 || pixels == IntPtr.Zero || channels < 3)
        {
            return (0, 0, Array.Empty<byte>());
        }

        var argb = new byte[width * height * 4];
        var srcRow = new byte[stride];
        var dstIdx = 0;

        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(IntPtr.Add(pixels, y * stride), srcRow, 0, stride);
            for (var x = 0; x < width; x++)
            {
                var off = x * channels;
                var r = srcRow[off];
                var g = srcRow[off + 1];
                var b = srcRow[off + 2];
                var a = channels >= 4 ? srcRow[off + 3] : (byte)255;

                // StatusNotifierItem expects network byte order (big-endian) ARGB32.
                argb[dstIdx++] = a;
                argb[dstIdx++] = r;
                argb[dstIdx++] = g;
                argb[dstIdx++] = b;
            }
        }

        return (width, height, argb);
    }

    internal void RaiseActivate() => ActivateRequested?.Invoke();
    internal void RaiseOpenWindow() => OpenWindowRequested?.Invoke();
    internal void RaiseBluetoothSettings() => BluetoothSettingsRequested?.Invoke();
    internal void RaiseQuit() => QuitRequested?.Invoke();

    public ValueTask DisposeAsync()
    {
        var watcherSub = Interlocked.Exchange(ref _watcherOwnerSub, null);
        try { watcherSub?.Dispose(); } catch { }

        if (_connection is not null)
        {
            try
            {
                _connection.UnregisterObject(_sniObject);
                _connection.UnregisterObject(_menuObject);
            }
            catch
            {
                // Ignore
            }

            if (_ownsConnection)
            {
                _connection.Dispose();
            }

            _connection = null;
        }

        return ValueTask.CompletedTask;
    }

    private sealed class SniItemObject : IStatusNotifierItem
    {
        private readonly StatusNotifierItemTrayService _owner;
        private Action? _newIcon;
        private Action? _newToolTip;
        private Action<PropertyChanges>? _propsChanged;

        public ObjectPath ObjectPath => new("/StatusNotifierItem");
        public StatusNotifierItemProperties Props { get; } = new();

        public SniItemObject(StatusNotifierItemTrayService owner) => _owner = owner;

        public Task ActivateAsync(int x, int y)
        {
            _owner.RaiseActivate();
            return Task.CompletedTask;
        }

        public Task SecondaryActivateAsync(int x, int y)
        {
            _owner.RaiseOpenWindow();
            return Task.CompletedTask;
        }

        public Task ContextMenuAsync(int x, int y) => Task.CompletedTask;
        public Task ScrollAsync(int delta, string orientation) => Task.CompletedTask;

        public Task<IDisposable> WatchNewTitleAsync(Action handler) => Task.FromResult<IDisposable>(NoopDisposable.Instance);

        public Task<IDisposable> WatchNewIconAsync(Action handler)
        {
            _newIcon += handler;
            return Task.FromResult<IDisposable>(new CallbackUnsub(() => _newIcon -= handler));
        }

        public Task<IDisposable> WatchNewAttentionIconAsync(Action handler) => Task.FromResult<IDisposable>(NoopDisposable.Instance);
        public Task<IDisposable> WatchNewOverlayIconAsync(Action handler) => Task.FromResult<IDisposable>(NoopDisposable.Instance);

        public Task<IDisposable> WatchNewToolTipAsync(Action handler)
        {
            _newToolTip += handler;
            return Task.FromResult<IDisposable>(new CallbackUnsub(() => _newToolTip -= handler));
        }

        public Task<IDisposable> WatchNewStatusAsync(Action<string> handler) => Task.FromResult<IDisposable>(NoopDisposable.Instance);

        public Task<object> GetAsync(string prop)
        {
            object value = prop switch
            {
                "Category" => Props.Category,
                "Id" => Props.Id,
                "Title" => Props.Title,
                "Status" => Props.Status,
                "WindowId" => Props.WindowId,
                "IconName" => Props.IconName,
                "IconPixmap" => Props.IconPixmap,
                "OverlayIconName" => Props.OverlayIconName,
                "OverlayIconPixmap" => Props.OverlayIconPixmap,
                "AttentionIconName" => Props.AttentionIconName,
                "AttentionIconPixmap" => Props.AttentionIconPixmap,
                "AttentionMovieName" => Props.AttentionMovieName,
                "ToolTip" => Props.ToolTip,
                "ItemIsMenu" => Props.ItemIsMenu,
                "Menu" => Props.Menu,
                _ => string.Empty
            };
            return Task.FromResult(value);
        }

        public Task<StatusNotifierItemProperties> GetAllAsync() => Task.FromResult(Props);
        public Task SetAsync(string prop, object val) => Task.CompletedTask;

        public Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler)
        {
            _propsChanged += handler;
            return Task.FromResult<IDisposable>(new CallbackUnsub(() => _propsChanged -= handler));
        }

        public void NotifyNewIcon()
        {
            _newIcon?.Invoke();
            _propsChanged?.Invoke(PropertyChanges.ForProperty("IconPixmap", Props.IconPixmap));
        }

        public void NotifyNewToolTip()
        {
            _newToolTip?.Invoke();
            _propsChanged?.Invoke(PropertyChanges.ForProperty("ToolTip", Props.ToolTip));
        }
    }

    private sealed class DBusMenuObject : IDBusMenu
    {
        private readonly StatusNotifierItemTrayService _owner;
        private readonly DBusMenuProperties _props = new();
        private string _statusLabel = "Nothing Ear (PC) · Disconnected";
        private uint _revision = 1;
        private Action<(uint revision, int parent)>? _layoutUpdated;

        public ObjectPath ObjectPath => new("/MenuBar");

        public DBusMenuObject(StatusNotifierItemTrayService owner) => _owner = owner;

        public void UpdateStatusLabel(string label)
        {
            _statusLabel = label;
            _revision++;
            _layoutUpdated?.Invoke((_revision, MenuIdRoot));
        }

        public Task<(uint revision, (int id, IDictionary<string, object> properties, object[] children) layout)> GetLayoutAsync(
            int parentId,
            int recursionDepth,
            string[] propertyNames)
        {
            var layout = BuildItemTree(parentId);
            return Task.FromResult((_revision, layout));
        }

        public Task<(int id, IDictionary<string, object> properties)[]> GetGroupPropertiesAsync(int[] ids, string[] propertyNames)
        {
            var list = ids.Select(id => (id, BuildProperties(id))).ToArray();
            return Task.FromResult(list);
        }

        public Task<object> GetPropertyAsync(int id, string name)
        {
            var props = BuildProperties(id);
            return Task.FromResult(props.TryGetValue(name, out var val) ? val : string.Empty);
        }

        public Task EventAsync(int id, string eventId, object data, uint timestamp)
        {
            if (string.Equals(eventId, "clicked", StringComparison.OrdinalIgnoreCase))
            {
                switch (id)
                {
                    case MenuIdFlyout:
                        _owner.RaiseActivate();
                        break;
                    case MenuIdOpenApp:
                        _owner.RaiseOpenWindow();
                        break;
                    case MenuIdBluetooth:
                        _owner.RaiseBluetoothSettings();
                        break;
                    case MenuIdQuit:
                        _owner.RaiseQuit();
                        break;
                }
            }

            return Task.CompletedTask;
        }

        public Task<int[]> EventGroupAsync((int id, string eventId, object data, uint timestamp)[] events)
        {
            foreach (var ev in events)
            {
                _ = EventAsync(ev.id, ev.eventId, ev.data, ev.timestamp);
            }

            return Task.FromResult(Array.Empty<int>());
        }

        public Task<bool> AboutToShowAsync(int id) => Task.FromResult(false);

        public Task<(int[] updatesNeeded, int[] idErrors)> AboutToShowGroupAsync(int[] ids) =>
            Task.FromResult((Array.Empty<int>(), Array.Empty<int>()));

        public Task<IDisposable> WatchItemsPropertiesUpdatedAsync(
            Action<((int id, IDictionary<string, object> properties)[] updatedProps, (int id, string[] removedProps)[] removedProps)> handler) =>
            Task.FromResult<IDisposable>(NoopDisposable.Instance);

        public Task<IDisposable> WatchLayoutUpdatedAsync(Action<(uint revision, int parent)> handler)
        {
            _layoutUpdated += handler;
            return Task.FromResult<IDisposable>(new CallbackUnsub(() => _layoutUpdated -= handler));
        }

        public Task<IDisposable> WatchItemActivationRequestedAsync(Action<(int id, uint timestamp)> handler) =>
            Task.FromResult<IDisposable>(NoopDisposable.Instance);

        public Task<object> GetAsync(string prop)
        {
            object value = prop switch
            {
                "Version" => _props.Version,
                "TextDirection" => _props.TextDirection,
                "Status" => _props.Status,
                "IconThemePath" => _props.IconThemePath,
                _ => string.Empty
            };
            return Task.FromResult(value);
        }

        public Task<DBusMenuProperties> GetAllAsync() => Task.FromResult(_props);
        public Task SetAsync(string prop, object val) => Task.CompletedTask;
        public Task<IDisposable> WatchPropertiesAsync(Action<PropertyChanges> handler) => Task.FromResult<IDisposable>(NoopDisposable.Instance);

        private (int id, IDictionary<string, object> properties, object[] children) BuildItemTree(int parentId)
        {
            if (parentId != MenuIdRoot)
            {
                return (parentId, BuildProperties(parentId), Array.Empty<object>());
            }

            object[] children =
            [
                (MenuIdStatus, BuildProperties(MenuIdStatus), Array.Empty<object>()),
                (MenuIdSep1, BuildProperties(MenuIdSep1), Array.Empty<object>()),
                (MenuIdFlyout, BuildProperties(MenuIdFlyout), Array.Empty<object>()),
                (MenuIdOpenApp, BuildProperties(MenuIdOpenApp), Array.Empty<object>()),
                (MenuIdBluetooth, BuildProperties(MenuIdBluetooth), Array.Empty<object>()),
                (MenuIdSep2, BuildProperties(MenuIdSep2), Array.Empty<object>()),
                (MenuIdQuit, BuildProperties(MenuIdQuit), Array.Empty<object>())
            ];

            return (MenuIdRoot, BuildProperties(MenuIdRoot), children);
        }

        private IDictionary<string, object> BuildProperties(int id)
        {
            return id switch
            {
                MenuIdRoot => new Dictionary<string, object> { ["children-display"] = "submenu" },
                MenuIdStatus => new Dictionary<string, object> { ["label"] = _statusLabel, ["enabled"] = false },
                MenuIdSep1 or MenuIdSep2 => new Dictionary<string, object> { ["type"] = "separator" },
                MenuIdFlyout => new Dictionary<string, object> { ["label"] = LocalizationService.Get("tray_open_panel", UiText.LanguageSetting), ["enabled"] = true },
                MenuIdOpenApp => new Dictionary<string, object> { ["label"] = LocalizationService.Get("tray_show_app", UiText.LanguageSetting), ["enabled"] = true },
                MenuIdBluetooth => new Dictionary<string, object> { ["label"] = LocalizationService.Get("tray_bluetooth_settings", UiText.LanguageSetting), ["enabled"] = true },
                MenuIdQuit => new Dictionary<string, object> { ["label"] = LocalizationService.Get("tray_quit", UiText.LanguageSetting), ["enabled"] = true },
                _ => new Dictionary<string, object>()
            };
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }

    private sealed class CallbackUnsub : IDisposable
    {
        private readonly Action _unsub;
        public CallbackUnsub(Action unsub) => _unsub = unsub;
        public void Dispose() => _unsub();
    }
}
