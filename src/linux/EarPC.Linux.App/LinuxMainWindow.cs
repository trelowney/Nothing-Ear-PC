using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using EarPC.Bluetooth;
using EarPC.Linux.App.Dialogs;
using EarPC.Linux.App.Interop;
using EarPC.Linux.App.Tray;
using EarPC.Linux.Bluetooth;
using EarPC.Linux.Core;
using static EarPC.Bluetooth.UiText;

namespace EarPC.Linux.App;

internal sealed partial class LinuxMainWindow
{
    private const string CustomScheme = LinuxVirtualAssetRouter.CustomScheme;
    private const string StartUrl = LinuxVirtualAssetRouter.CustomOrigin + "/index.html";

    private static readonly LinuxGtkInterop.SourceFunc IdleTrampoline = ExecuteMarshaledAction;

    private readonly AppEnvironment _appEnv;
    private readonly LinuxVirtualAssetRouter _assetRouter = new();
    private readonly ProtocolDiagnosticsLog _diagnostics = new();
    private readonly LowBatteryMonitor _lowBatteryMonitor = new();
    private readonly List<Delegate> _pinnedDelegates = [];
    private readonly List<LinuxSettingsDialog> _activeSettingsDialogs = [];
    private readonly List<TaskCompletionSource> _pendingIdleTcs = [];
    private readonly object _idleLock = new();

    private readonly bool _debugMode;
    private readonly bool _smokeTestMode;
    private readonly bool _mockBtTestMode;
    private readonly bool _useMockTransport;
    private readonly bool _startInTray;

    private readonly LinuxSystemTheme _systemTheme = new();
    private readonly System.Threading.Channels.Channel<string> _serialMessages = System.Threading.Channels.Channel.CreateUnbounded<string>();
    private AppSettings _settings = new();
    private HeadphoneAutomation? _automation;
    private CompanionPage? _companionPage;
    private LinuxCompanionWindow? _companionWindow;
    private X11Session? _x11;
    private LinuxWindowPlacement? _placement;
    private DateTime _nextUpdateCheckUtc = DateTime.UtcNow.AddSeconds(5);
    private bool _updateOffered;
    private bool _exitRestoreDone;
    private SerialBridgeHost? _serialBridge;
    private BlueZTransport? _blueZTransport;
    private IAsyncDisposable? _transportDisposable;
    private MockNothingBluetoothTransport? _mockTransport;
    private RememberedConnectionMonitor? _connectionMonitor;
    private StatusNotifierItemTrayService? _trayService;
    private LinuxTrayFlyoutWindow? _flyoutWindow;
    private VolumeService? _volume;
    private CaseBatteryMemory? _caseBattery;
    private FlyoutState _latestFlyoutState = FlyoutState.Disconnected;
    private readonly ShortDropMemory _shortDrop = new();
    private string? _activeBluetoothAddress;
    private string? _pendingConnectionError;
    private bool _isOnHomeHub = true;
    private bool _forceExit;
    private volatile bool _isShuttingDown;

    private IntPtr _window;
    private IntPtr _headerBar;
    private IntPtr _headerIcon;
    private IntPtr _contextLabel;
    private IntPtr _batteryLabel;
    private IntPtr _versionButton;
    private IntPtr _homeButton;
    private IntPtr _cssProvider;
    private IntPtr _webContext;
    private IntPtr _webView;
    private IntPtr _darkWindowPixbuf;
    private IntPtr _lightWindowPixbuf;
    private IntPtr _darkHeaderPixbuf;
    private IntPtr _lightHeaderPixbuf;
    private IntPtr _darkFlyoutPixbuf;
    private IntPtr _lightFlyoutPixbuf;

    private bool _smokeProbeDispatched;
    private bool _mockBtConnectTriggered;
    private bool _mockBtPhaseVerified;
    private bool _mockBtDisconnectTested;
    private int _exitCode;

    public LinuxMainWindow(
        AppEnvironment appEnv,
        bool debugMode,
        bool smokeTestMode,
        bool mockBtTestMode = false,
        bool mockMode = false,
        bool startInTray = false)
    {
        _appEnv = appEnv;
        _debugMode = debugMode;
        _smokeTestMode = smokeTestMode;
        _mockBtTestMode = mockBtTestMode;
        _useMockTransport = mockBtTestMode || mockMode;
        _startInTray = startInTray;
    }

    public void RequestRestoreFromTray()
    {
        if (_window == IntPtr.Zero)
        {
            return;
        }

        MarshalToGtk(RestoreFromTray);
    }

    public int Run()
    {
        LinuxGtkInterop.EnsureInitialized();

        var argc = 0;
        var argv = IntPtr.Zero;
        if (!LinuxGtkInterop.gtk_init_check(ref argc, ref argv))
        {
            Console.Error.WriteLine("[EarPC Linux] Failed to initialize GTK display. Ensure DISPLAY or WAYLAND_DISPLAY is set (or run under xvfb-run).");
            return 1;
        }

        _appEnv.EnsureDirectoriesExist();
        _diagnostics.AttachLogDirectory(_appEnv.LogsDirectory);
        _settings = AppSettingsStore.Load(_appEnv);
        var automatedTest = _smokeTestMode || _mockBtTestMode;
        UiText.Initialize(automatedTest ? "en" : _settings.Language);
        AppSettings.SystemUsesLightTheme = () => _systemTheme.UsesLight;
        if (!automatedTest)
        {
            // Off the GTK thread, and not for long: a missing portal must not hold up the start.
            Task.Run(() => _systemTheme.ConnectAsync()).Wait(TimeSpan.FromMilliseconds(800));
            _systemTheme.Changed += () => MarshalToGtk(() =>
            {
                if (_settings.FollowsSystemTheme)
                {
                    ApplyTheme(null, persist: false, pushToWeb: true);
                }
            });
        }
        InitializeAutomation();

        LoadWindowIcons();
        BuildCssProvider();
        BuildWebKitView();
        BuildSerialBridge();
        BuildGtkWindow();
        InitializeTrayAndAutoConnect();
        ApplyTheme(null, persist: false, pushToWeb: false);

        if (_smokeTestMode || _mockBtTestMode)
        {
            var timeoutMs = _mockBtTestMode ? 25000u : 15000u;
            var timeoutCb = PinDelegate<LinuxGtkInterop.SourceFunc>(_ =>
            {
                Console.Error.WriteLine($"[EarPC Linux] {(_mockBtTestMode ? "Mock-BT test" : "Smoke test")} timed out.");
                _exitCode = 1;
                ForceExit();
                return 0;
            });
            LinuxGtkInterop.g_timeout_add(timeoutMs, timeoutCb, IntPtr.Zero);
        }

        if (_startInTray && !_smokeTestMode && !_mockBtTestMode)
        {
            LinuxGtkInterop.gtk_widget_show_all(_window);
            LinuxGtkInterop.gtk_widget_hide(_batteryLabel);
            LinuxGtkInterop.gtk_widget_hide(_window);
        }
        else
        {
            LinuxGtkInterop.gtk_widget_show_all(_window);
            LinuxGtkInterop.gtk_widget_hide(_batteryLabel);
        }

        LinuxGtkInterop.webkit_web_view_load_uri(_webView, StartUrl);
        _placement?.Start();

        LinuxGtkInterop.gtk_main();

        DisposeServicesSync();
        CleanupNativeResources();
        return _exitCode;
    }

    private void BuildSerialBridge()
    {
        IBluetoothSerialTransport transport;
        if (_useMockTransport)
        {
            _mockTransport = new MockNothingBluetoothTransport();
            transport = _mockTransport;
        }
        else
        {
            var blueZ = new BlueZTransport();
            _blueZTransport = blueZ;
            _transportDisposable = blueZ;
            transport = blueZ;
        }

        IDevicePicker picker = _mockBtTestMode
            ? new AutoSelectFirstDevicePicker()
            : new LinuxDevicePicker(
                () => _window,
                () => _settings.IsLightTheme,
                OpenBluetoothSettings,
                MarshalToGtk);

        _serialBridge = new SerialBridgeHost(
            transport,
            picker,
            new WebKitBridgeMessenger(this),
            _diagnostics);

        _ = Task.Run(() => HandleSerialMessagesAsync(_serialBridge));

        _serialBridge.DeviceAuthorized += choice =>
        {
            if (_mockBtTestMode || _smokeTestMode)
            {
                return;
            }

            MarshalToGtk(() =>
            {
                _pendingConnectionError = null;
                Volatile.Write(ref _activeBluetoothAddress, choice.BluetoothAddress);
                _connectionMonitor?.NotifyDeviceAuthorized(choice.BluetoothAddress);
                _settings.LastDeviceName = choice.DeviceName;
                _settings.LastDeviceAddress = choice.BluetoothAddress;
                AppSettingsStore.Save(_appEnv, _settings);
            });
        };

        _serialBridge.ErrorOccurred += err =>
        {
            if (_mockBtTestMode || _smokeTestMode)
            {
                return;
            }

            MarshalToGtk(() =>
            {
                _pendingConnectionError = err;
                var currentUri = GetCurrentWebViewUri();
                if (currentUri.Contains("index.html", StringComparison.OrdinalIgnoreCase))
                {
                    var msgJson = JsonSerializer.Serialize(err);
                    EvaluateJavaScript($"window.showHostConnectionError?.({msgJson});");
                }
            });
        };
    }

    private void InitializeTrayAndAutoConnect()
    {
        if (_smokeTestMode || _mockBtTestMode)
        {
            return;
        }

        try
        {
            XdgAutostartService.SetEnabled(_settings.StartWithWindows, isPortable: _appEnv.IsPortable);
        }
        catch
        {
            // Non-fatal in read-only environments.
        }

        _flyoutWindow = new LinuxTrayFlyoutWindow(_darkFlyoutPixbuf, _lightFlyoutPixbuf);
        _flyoutWindow.CommandRequested += cmd => MarshalToGtk(() =>
        {
            var json = JsonSerializer.Serialize(cmd);
            EvaluateJavaScript($"window.earDesktop?.executeFlyoutCommand({json});");
        });
        _volume = new VolumeService(new PactlVolumeControl(),
            () => Volatile.Read(ref _activeBluetoothAddress) ?? _settings.LastDeviceAddress,
            state => MarshalToGtk(() => _flyoutWindow?.UpdateVolume(state)),
            message => _diagnostics.Record("ERR", "volume", message));
        _flyoutWindow.VolumeRefreshRequested += _volume.Refresh;
        _flyoutWindow.VolumeChangeRequested += _volume.SetPercent;
        _flyoutWindow.MuteChangeRequested += _volume.SetMuted;
        _flyoutWindow.OpenMainWindowRequested += () => MarshalToGtk(RestoreFromTray);
        _flyoutWindow.ConnectRequested += () => MarshalToGtk(() =>
        {
            RestoreFromTray();
            EvaluateJavaScript("document.getElementById('scan_button')?.click();");
        });
        _flyoutWindow.OpenSettingsRequested += () => MarshalToGtk(OpenSettingsDialog);
        _flyoutWindow.ThemeToggleRequested += () => MarshalToGtk(() =>
        {
            var nextTheme = _settings.IsLightTheme ? "dark" : "light";
            ApplyTheme(nextTheme, persist: true, pushToWeb: true);
        });
        _flyoutWindow.ProjectPageRequested += () => OpenExternalUrl(UpdateChecker.RepositoryUrl);
        _flyoutWindow.QuitRequested += () => MarshalToGtk(ForceExit);

        _trayService = new StatusNotifierItemTrayService();
        _trayService.ActivateRequested += () => MarshalToGtk(() => _flyoutWindow?.ToggleNearCursor(_settings.IsLightTheme));

        _trayService.OpenWindowRequested += () => MarshalToGtk(RestoreFromTray);
        _trayService.BluetoothSettingsRequested += () => MarshalToGtk(OpenBluetoothSettings);
        _trayService.QuitRequested += () => MarshalToGtk(ForceExit);

        var darkIconData = _darkWindowPixbuf != IntPtr.Zero
            ? StatusNotifierItemTrayService.ConvertPixbufToArgb32(_darkWindowPixbuf)
            : (0, 0, Array.Empty<byte>());
        var lightIconData = _lightWindowPixbuf != IntPtr.Zero
            ? StatusNotifierItemTrayService.ConvertPixbufToArgb32(_lightWindowPixbuf)
            : (0, 0, Array.Empty<byte>());
        var startInTray = _startInTray && !_smokeTestMode && !_mockBtTestMode;
        _ = Task.Run(async () =>
        {
            await _trayService.InitializeAsync(darkIconData, lightIconData, _settings.IsLightTheme).ConfigureAwait(false);
            if (startInTray && !_trayService.IsTrayHostAvailable)
            {
                // Ensure the user is not stuck with an invisible window on desktops without a StatusNotifierWatcher.
                MarshalToGtk(RestoreFromTray);
            }
        });

        _x11 = X11Session.TryOpen();
        if (_x11 is not null)
        {
            _x11.ActionRequested += action => _ = RunShortcutActionAsync(action);
            ApplyShortcuts();
        }
        var tick = PinDelegate<LinuxGtkInterop.SourceFunc>(_ =>
        {
            OnEverySecond();
            return _isShuttingDown ? 0 : 1;
        });
        LinuxGtkInterop.g_timeout_add(1000, tick, IntPtr.Zero);

        if (_serialBridge is not null)
        {
            _connectionMonitor = new RememberedConnectionMonitor(
                _serialBridge,
                () => _settings,
                () => _isOnHomeHub && !_forceExit,
                OpenRememberedAsync,
                status => MarshalToGtk(() => EvaluateJavaScript($"window.earRememberedStatus?.({JsonSerializer.Serialize(status)});")),
                () => _isOnHomeHub && !_forceExit);
            _connectionMonitor.Start();
        }
    }

    private Task OpenRememberedAsync(BluetoothDeviceChoice choice, RememberedBluetoothDevice remembered)
    {
        if (_isShuttingDown)
        {
            return Task.CompletedTask;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_idleLock)
        {
            _pendingIdleTcs.Add(tcs);
        }
        MarshalToGtk(() =>
        {
            try
            {
                if (_isShuttingDown || !_isOnHomeHub || _serialBridge is null || _serialBridge.HasOpenPorts || _webView == IntPtr.Zero)
                {
                    return;
                }

                _serialBridge.AuthorizeDeviceChoice(choice);
                var payloadJson = JsonSerializer.Serialize(new
                {
                    bluetoothAddress = choice.BluetoothAddress,
                    deviceName = string.IsNullOrWhiteSpace(choice.DeviceName) ? remembered.DeviceName : choice.DeviceName,
                    sku = remembered.Sku,
                    modelJson = remembered.ModelJson
                });
                EvaluateJavaScript($"window.earDesktopAutoConnect?.({payloadJson});");
            }
            finally
            {
                lock (_idleLock)
                {
                    _pendingIdleTcs.Remove(tcs);
                }
                tcs.TrySetResult();
            }
        }, onDropped: () =>
        {
            lock (_idleLock)
            {
                _pendingIdleTcs.Remove(tcs);
            }
            tcs.TrySetResult();
        });
        return tcs.Task;
    }

    private async Task ConnectRememberedAsync(string? address)
    {
        var remembered = _settings.RememberedDevices.FirstOrDefault(d =>
            string.Equals(d.BluetoothAddress, address, StringComparison.OrdinalIgnoreCase));
        if (remembered is null || _serialBridge is null)
        {
            return;
        }
        try
        {
            var choice = await _serialBridge.FindConnectedDeviceChoiceAsync(remembered.BluetoothAddress).ConfigureAwait(false);
            if (choice is not null)
            {
                await OpenRememberedAsync(choice, remembered).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _diagnostics.Record("ERR", "connect", ex.Message);
        }
    }

    private void RestoreFromTray()
    {
        if (_window == IntPtr.Zero)
        {
            return;
        }

        if (!LinuxGtkInterop.gtk_widget_get_visible(_window))
        {
            LinuxGtkInterop.gtk_widget_show(_window);
            _placement?.Restore();
        }
        LinuxGtkInterop.gtk_window_present(_window);
    }

    private async void ForceExit()
    {
        if (!_exitRestoreDone)
        {
            // Hand back settings changed by a program profile before the connection closes.
            _exitRestoreDone = true;
            if (_automation is not null && await _automation.RestoreBeforeExitAsync())
            {
                await Task.Delay(700).ConfigureAwait(false);
                MarshalToGtk(ForceExit);
                return;
            }
        }
        SavePlacement();
        _forceExit = true;
        _companionWindow?.Close();
        _flyoutWindow?.Destroy();
        if (_window != IntPtr.Zero)
        {
            LinuxGtkInterop.gtk_widget_destroy(_window);
            _window = IntPtr.Zero;
        }
        else
        {
            LinuxGtkInterop.gtk_main_quit();
        }
    }

    private void BuildGtkWindow()
    {
        _window = LinuxGtkInterop.gtk_window_new(LinuxGtkInterop.GtkWindowToplevel);
        LinuxGtkInterop.gtk_window_set_title(_window, "Nothing Ear (PC)");
        LinuxGtkInterop.gtk_window_set_default_size(_window, 1060, 780);
        LinuxGtkInterop.gtk_widget_set_size_request(_window, 760, 560);
        LinuxGtkInterop.gtk_window_set_position(_window, LinuxGtkInterop.GtkWindowPositionCenter);
        if (!_smokeTestMode && !_mockBtTestMode)
        {
            _placement = new LinuxWindowPlacement(_window, _settings.MainWindowBounds);
        }

        var deleteCb = PinDelegate<LinuxGtkInterop.DeleteEventCallback>((_, _, _) =>
        {
            SavePlacement();
            if (!_forceExit && !_smokeTestMode && !_mockBtTestMode &&
                _settings.CloseToTray && (_trayService?.IsTrayHostAvailable ?? false))
            {
                LinuxGtkInterop.gtk_widget_hide(_window);
                return true;
            }

            return false;
        });
        LinuxGtkInterop.g_signal_connect_data(
            _window,
            "delete-event",
            Marshal.GetFunctionPointerForDelegate(deleteCb),
            IntPtr.Zero,
            IntPtr.Zero,
            0);

        var winStateCb = PinDelegate<LinuxGtkInterop.WindowStateEventCallback>((_, evPtr, _) =>
        {
            if (!_forceExit && !_smokeTestMode && !_mockBtTestMode &&
                _settings.MinimizeToTray && (_trayService?.IsTrayHostAvailable ?? false) && evPtr != IntPtr.Zero)
            {
                var state = Marshal.PtrToStructure<LinuxGtkInterop.GdkEventWindowState>(evPtr);
                if ((state.ChangedMask & LinuxGtkInterop.GdkWindowStateIconified) != 0 &&
                    (state.NewWindowState & LinuxGtkInterop.GdkWindowStateIconified) != 0)
                {
                    LinuxGtkInterop.gtk_widget_hide(_window);
                }
            }

            return false;
        });
        LinuxGtkInterop.g_signal_connect_data(
            _window,
            "window-state-event",
            Marshal.GetFunctionPointerForDelegate(winStateCb),
            IntPtr.Zero,
            IntPtr.Zero,
            0);

        var destroyCb = PinDelegate<LinuxGtkInterop.DestroyCallback>((_, _) =>
        {
            LinuxGtkInterop.gtk_main_quit();
        });
        LinuxGtkInterop.g_signal_connect_data(
            _window,
            "destroy",
            Marshal.GetFunctionPointerForDelegate(destroyCb),
            IntPtr.Zero,
            IntPtr.Zero,
            0);

        _headerBar = LinuxGtkInterop.gtk_header_bar_new();
        LinuxGtkInterop.gtk_header_bar_set_show_close_button(_headerBar, true);
        AddCssClass(_headerBar, "ear-headerbar");

        // Left: App icon + Title + Mode badge + Context & Battery pills
        var leftBox = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        LinuxGtkInterop.gtk_widget_set_valign(leftBox, LinuxGtkInterop.GtkAlignCenter);

        _headerIcon = LinuxGtkInterop.gtk_image_new_from_pixbuf(_darkHeaderPixbuf);
        LinuxGtkInterop.gtk_widget_set_valign(_headerIcon, LinuxGtkInterop.GtkAlignCenter);
        LinuxGtkInterop.gtk_box_pack_start(leftBox, _headerIcon, false, false, 2);

        var editionButton = AddHeaderButton(leftBox, "trelowney", T("Open the trelowney edition on GitHub"), () => OpenExternalUrl(UpdateChecker.RepositoryUrl));
        AddCssClass(editionButton, "ear-edition-btn");

        var badgeText = _appEnv.IsPortable ? T("PORTABLE") : "LINUX";
        var badgeLabel = LinuxGtkInterop.gtk_label_new(badgeText);
        LinuxGtkInterop.gtk_widget_set_valign(badgeLabel, LinuxGtkInterop.GtkAlignCenter);
        AddCssClass(badgeLabel, "ear-badge");
        AddCssClass(badgeLabel, "ear-mode-pill");
        LinuxGtkInterop.gtk_box_pack_start(leftBox, badgeLabel, false, false, 0);

        _versionButton = AddHeaderButton(leftBox, $"v{LinuxDesktopBridgeHelpers.GetAppVersion()}", T("Check for updates"), () => _ = CheckForUpdatesNowAsync());

        _contextLabel = LinuxGtkInterop.gtk_label_new(T("Connection Hub"));
        LinuxGtkInterop.gtk_widget_set_valign(_contextLabel, LinuxGtkInterop.GtkAlignCenter);
        AddCssClass(_contextLabel, "ear-badge");
        AddCssClass(_contextLabel, "ear-context-pill");
        LinuxGtkInterop.gtk_box_pack_start(leftBox, _contextLabel, false, false, 0);

        _batteryLabel = LinuxGtkInterop.gtk_label_new(string.Empty);
        LinuxGtkInterop.gtk_widget_set_valign(_batteryLabel, LinuxGtkInterop.GtkAlignCenter);
        AddCssClass(_batteryLabel, "ear-battery-pill");
        LinuxGtkInterop.gtk_box_pack_start(leftBox, _batteryLabel, false, false, 0);

        LinuxGtkInterop.gtk_header_bar_pack_start(_headerBar, leftBox);

        // Blank custom title so centered GTK header label doesn't duplicate left title.
        var emptyTitle = LinuxGtkInterop.gtk_label_new(string.Empty);
        LinuxGtkInterop.gtk_header_bar_set_custom_title(_headerBar, emptyTitle);

        // Right: Navigation & utility actions
        var rightBox = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 6);
        LinuxGtkInterop.gtk_widget_set_valign(rightBox, LinuxGtkInterop.GtkAlignCenter);
        _homeButton = AddHeaderButton(rightBox, T("Home"), T("Return to Connection Hub"), () =>
        {
            var activeAddr = Volatile.Read(ref _activeBluetoothAddress);
            if (!string.IsNullOrWhiteSpace(activeAddr))
            {
                _connectionMonitor?.NotifyDeviceDisconnectedManually(activeAddr);
            }
            _shortDrop.Forget();
            LinuxGtkInterop.webkit_web_view_load_uri(_webView, StartUrl);
        });
        // Bluetooth settings are on the start page and in the tray menu; a wider header would not let the window shrink.
        AddHeaderButton(rightBox, "⟳", T("Reload UI"), () =>
        {
            LinuxGtkInterop.webkit_web_view_reload(_webView);
        });

        AddHeaderButton(rightBox, "◐", T("Toggle Light / Dark theme"), () =>
        {
            var nextTheme = _settings.IsLightTheme ? "dark" : "light";
            ApplyTheme(nextTheme, persist: true, pushToWeb: true);
        });

        AddHeaderButton(rightBox, T("Profiles"), T("Program profiles, saved EQ and keyboard shortcuts"), () => OpenCompanion("profiles"));

        AddHeaderButton(rightBox, T("Panel"), T("Open Quick Control Tray Flyout"), () =>
        {
            _flyoutWindow?.ToggleNearCursor(_settings.IsLightTheme);
        });

        AddHeaderButton(rightBox, T("Settings"), T("Application Settings & Diagnostics"), OpenSettingsDialog);

        if (_debugMode)
        {
            AddHeaderButton(rightBox, T("DevTools"), T("Open WebKit Inspector"), () =>
            {
                var inspector = LinuxGtkInterop.webkit_web_view_get_inspector(_webView);
                if (inspector != IntPtr.Zero)
                {
                    LinuxGtkInterop.webkit_web_inspector_show(inspector);
                }
            });
        }

        LinuxGtkInterop.gtk_header_bar_pack_end(_headerBar, rightBox);
        LinuxGtkInterop.gtk_window_set_titlebar(_window, _headerBar);

        var rootBox = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 0);
        LinuxGtkInterop.gtk_box_pack_start(rootBox, _webView, true, true, 0);
        LinuxGtkInterop.gtk_container_add(_window, rootBox);
    }

    private IntPtr AddHeaderButton(IntPtr container, string label, string tooltip, Action onClick)
    {
        var button = LinuxGtkInterop.gtk_button_new_with_label(label);
        LinuxGtkInterop.gtk_widget_set_valign(button, LinuxGtkInterop.GtkAlignCenter);
        LinuxGtkInterop.gtk_widget_set_tooltip_text(button, tooltip);
        AddCssClass(button, "ear-header-btn");

        var cb = PinDelegate<LinuxGtkInterop.ButtonClickedCallback>((_, _) => onClick());
        LinuxGtkInterop.g_signal_connect_data(
            button,
            "clicked",
            Marshal.GetFunctionPointerForDelegate(cb),
            IntPtr.Zero,
            IntPtr.Zero,
            0);

        LinuxGtkInterop.gtk_box_pack_start(container, button, false, false, 0);
        return button;
    }

    private void BuildWebKitView()
    {
        _webContext = CreateWebContext();

        var uriSchemeCb = PinDelegate<LinuxGtkInterop.UriSchemeRequestCallback>(HandleUriSchemeRequest);
        LinuxGtkInterop.webkit_web_context_register_uri_scheme(
            _webContext,
            CustomScheme,
            uriSchemeCb,
            IntPtr.Zero,
            IntPtr.Zero);

        var securityManager = LinuxGtkInterop.webkit_web_context_get_security_manager(_webContext);
        if (securityManager != IntPtr.Zero)
        {
            LinuxGtkInterop.webkit_security_manager_register_uri_scheme_as_secure(securityManager, CustomScheme);
            LinuxGtkInterop.webkit_security_manager_register_uri_scheme_as_cors_enabled(securityManager, CustomScheme);
        }

        _webView = LinuxGtkInterop.webkit_web_view_new_with_context(_webContext);

        var settings = LinuxGtkInterop.webkit_web_view_get_settings(_webView);
        if (settings != IntPtr.Zero)
        {
            LinuxGtkInterop.webkit_settings_set_enable_developer_extras(settings, _debugMode);
            LinuxGtkInterop.KeepTimersRunningWhileHidden(settings);
            if (Program.ShouldUseSoftwareWebKitCompositing())
            {
                LinuxGtkInterop.webkit_settings_set_hardware_acceleration_policy(
                    settings,
                    LinuxGtkInterop.WebKitHardwareAccelerationPolicyNever);
            }
        }

        var ucm = LinuxGtkInterop.webkit_web_view_get_user_content_manager(_webView);
        if (ucm != IntPtr.Zero)
        {
            var shimSource = _assetRouter.TryGetEmbeddedResource("desktop-ui/linux-bridge-shim.js", out var shimBytes)
                ? Encoding.UTF8.GetString(shimBytes)
                : string.Empty;

            var serialPolyfillSource = _assetRouter.TryGetEmbeddedResource("desktop-ui/serial-polyfill.js", out var serialBytes)
                ? Encoding.UTF8.GetString(serialBytes)
                : null;

            var bootstrapScript = LinuxDesktopBridgeHelpers.BuildStartupBootstrapScript(
                shimSource,
                ThemeName,
                _settings.RememberedDevices,
                serialPolyfillSource);

            if (UiText.Strings.Count > 0 && _assetRouter.TryGetEmbeddedResource("desktop-ui/ear-i18n.js", out var i18nBytes))
            {
                bootstrapScript += $"\nwindow.__earStrings = {JsonSerializer.Serialize(UiText.Strings)};\n{Encoding.UTF8.GetString(i18nBytes)}";
            }

            var userScript = LinuxGtkInterop.webkit_user_script_new(
                bootstrapScript,
                LinuxGtkInterop.WebKitUserContentInjectAllFrames,
                LinuxGtkInterop.WebKitUserScriptInjectAtDocumentStart,
                IntPtr.Zero,
                IntPtr.Zero);
            LinuxGtkInterop.webkit_user_content_manager_add_script(ucm, userScript);
            LinuxGtkInterop.webkit_user_script_unref(userScript);

            LinuxGtkInterop.webkit_user_content_manager_register_script_message_handler(ucm, "earHost");

            var msgCb = PinDelegate<LinuxGtkInterop.ScriptMessageReceivedCallback>(HandleScriptMessageReceived);
            LinuxGtkInterop.g_signal_connect_data(
                ucm,
                "script-message-received::earHost",
                Marshal.GetFunctionPointerForDelegate(msgCb),
                IntPtr.Zero,
                IntPtr.Zero,
                0);
        }

        var loadCb = PinDelegate<LinuxGtkInterop.LoadChangedCallback>(HandleLoadChanged);
        LinuxGtkInterop.g_signal_connect_data(
            _webView,
            "load-changed",
            Marshal.GetFunctionPointerForDelegate(loadCb),
            IntPtr.Zero,
            IntPtr.Zero,
            0);

        var policyCb = PinDelegate<LinuxGtkInterop.DecidePolicyCallback>(HandleDecidePolicy);
        LinuxGtkInterop.g_signal_connect_data(
            _webView,
            "decide-policy",
            Marshal.GetFunctionPointerForDelegate(policyCb),
            IntPtr.Zero,
            IntPtr.Zero,
            0);
    }

    private IntPtr CreateWebContext()
    {
        if (_smokeTestMode || _mockBtTestMode)
        {
            return LinuxGtkInterop.webkit_web_context_new_ephemeral();
        }

        try
        {
            var webKitDataDir = Path.Combine(_appEnv.DataDirectory, "WebKit", "data");
            var webKitCacheDir = Path.Combine(_appEnv.DataDirectory, "WebKit", "cache");
            Directory.CreateDirectory(webKitDataDir);
            Directory.CreateDirectory(webKitCacheDir);

            var managerType = LinuxGtkInterop.webkit_website_data_manager_get_type();
            if (managerType != 0)
            {
                var manager = CreateWebsiteDataManager(managerType, webKitDataDir, webKitCacheDir);
                if (manager != IntPtr.Zero)
                {
                    var context = LinuxGtkInterop.webkit_web_context_new_with_website_data_manager(manager);
                    LinuxGtkInterop.g_object_unref(manager);
                    if (context != IntPtr.Zero)
                    {
                        return context;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[EarPC Linux] Falling back to ephemeral WebKit context: {ex.Message}");
        }

        return LinuxGtkInterop.webkit_web_context_new_ephemeral();
    }

    private static IntPtr CreateWebsiteDataManager(nuint managerType, string dataDir, string cacheDir)
    {
        const nuint GTypeString = 16 << 2;
        const int GValueSize = 24;

        var propNames = new IntPtr[2];
        var gValues = Marshal.AllocHGlobal(GValueSize * 2);
        try
        {
            for (var i = 0; i < GValueSize * 2; i++)
            {
                Marshal.WriteByte(gValues, i, 0);
            }

            propNames[0] = Marshal.StringToCoTaskMemUTF8("base-data-directory");
            propNames[1] = Marshal.StringToCoTaskMemUTF8("base-cache-directory");

            var val0 = gValues;
            var val1 = IntPtr.Add(gValues, GValueSize);
            LinuxGtkInterop.g_value_init(val0, GTypeString);
            LinuxGtkInterop.g_value_set_string(val0, dataDir);
            LinuxGtkInterop.g_value_init(val1, GTypeString);
            LinuxGtkInterop.g_value_set_string(val1, cacheDir);

            var manager = LinuxGtkInterop.g_object_new_with_properties(managerType, 2, propNames, gValues);
            LinuxGtkInterop.g_value_unset(val0);
            LinuxGtkInterop.g_value_unset(val1);
            return manager;
        }
        finally
        {
            if (propNames[0] != IntPtr.Zero) Marshal.FreeCoTaskMem(propNames[0]);
            if (propNames[1] != IntPtr.Zero) Marshal.FreeCoTaskMem(propNames[1]);
            Marshal.FreeHGlobal(gValues);
        }
    }

    private void HandleUriSchemeRequest(IntPtr request, IntPtr userData)
    {
        var uriPtr = LinuxGtkInterop.webkit_uri_scheme_request_get_uri(request);
        var uriString = Marshal.PtrToStringUTF8(uriPtr) ?? string.Empty;

        if (_assetRouter.TryResolve(uriString, out var asset))
        {
            var len = asset.Content.Length;
            var nativeBuf = len > 0
                ? LinuxGtkInterop.g_malloc((nuint)len)
                : LinuxGtkInterop.g_malloc(1);
            if (len > 0)
            {
                Marshal.Copy(asset.Content, 0, nativeBuf, len);
            }

            var stream = LinuxGtkInterop.g_memory_input_stream_new_from_data(
                nativeBuf,
                len,
                LinuxGtkInterop.GetGFreePointer());
            LinuxGtkInterop.webkit_uri_scheme_request_finish(request, stream, len, asset.ContentType);
            LinuxGtkInterop.g_object_unref(stream);
            return;
        }

        var domain = LinuxGtkInterop.g_quark_from_string("earpc-uri-scheme");
        var err = LinuxGtkInterop.g_error_new_literal(domain, 404, $"Asset not found for URI '{uriString}'.");
        LinuxGtkInterop.webkit_uri_scheme_request_finish_error(request, err);
        LinuxGtkInterop.g_error_free(err);
    }

    private void HandleScriptMessageReceived(IntPtr manager, IntPtr jsResult, IntPtr userData)
    {
        var rawJson = LinuxGtkInterop.ReadScriptMessage(jsResult) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return;
        }

        // Commands for the headphones and state reports must keep the order the page sent them in.
        if (LinuxDesktopBridgeHelpers.TryParseHostMessageType(rawJson, out var type, out var doc) &&
            type!.StartsWith("serial:", StringComparison.Ordinal))
        {
            doc?.Dispose();
            _serialMessages.Writer.TryWrite(rawJson);
            return;
        }
        doc?.Dispose();
        MarshalToGtk(() => DispatchHostWebMessage(rawJson));
    }

    /// <summary>Starts serial messages one after another, off the GTK thread. Opening a port may take long, so it is not awaited.</summary>
    private async Task HandleSerialMessagesAsync(SerialBridgeHost bridge)
    {
        await foreach (var rawJson in _serialMessages.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            _ = HandleAsync(rawJson);
        }

        async Task HandleAsync(string rawJson)
        {
            try
            {
                await bridge.HandleWebMessageAsync(rawJson).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _diagnostics.Record("ERR", "serial", ex.Message);
            }
        }
    }

    private void DispatchHostWebMessage(string rawJson)
    {
        if (!LinuxDesktopBridgeHelpers.TryParseHostMessageType(rawJson, out var type, out var doc) || doc is null)
        {
            return;
        }

        using (doc)
        {
            switch (type)
            {
                case "smokeCheck":
                    HandleSmokeCheckPayload(doc.RootElement);
                    break;
                case "mockBtVerified":
                    if (_mockBtTestMode)
                    {
                        HandleMockBtVerified(doc.RootElement.Clone());
                    }
                    break;
                case "setTheme":
                case "themeChanged":
                    if (doc.RootElement.TryGetProperty("theme", out var themeProp) &&
                        themeProp.ValueKind == JsonValueKind.String)
                    {
                        ApplyTheme(themeProp.GetString(), persist: true, pushToWeb: false);
                    }
                    break;
                case "openBluetoothSettings":
                    OpenBluetoothSettings();
                    break;
                case "openDiagnostics":
                    OpenSettingsDialog();
                    break;
                case "webDiagnostic":
                    RecordWebDiagnostic(doc.RootElement);
                    break;
                case "deviceRecognized":
                    HandleDeviceRecognized(doc.RootElement);
                    break;
                case "contextChanged":
                    if (doc.RootElement.TryGetProperty("label", out var labelEl) &&
                        labelEl.GetString() is { Length: > 0 } label)
                    {
                        LinuxGtkInterop.gtk_label_set_text(_contextLabel, label);
                    }
                    break;
                case "deviceStatus":
                    UpdateLiveDeviceStatus(doc.RootElement);
                    break;
                case "flyoutState":
                    if (doc.RootElement.TryGetProperty("state", out var stateEl))
                    {
                        var parsed = JsonSerializer.Deserialize<FlyoutState>(stateEl.GetRawText());
                        if (parsed is not null)
                        {
                            _caseBattery ??= new CaseBatteryMemory(_settings, SaveSettings);
                            parsed = _caseBattery.Update(parsed, Volatile.Read(ref _activeBluetoothAddress) ?? _settings.LastDeviceAddress, DateTimeOffset.UtcNow);
                            EvaluateJavaScript(CaseBatteryMemory.PageScript(parsed));
                            ShowFlyoutState(parsed);
                            CheckLowBatteryAlerts(parsed);
                        }
                    }
                    break;
                case "personalSound":
                    _ = ReportPersonalSoundAsync(
                        doc.RootElement.GetProperty("source").GetString() == "user",
                        doc.RootElement.GetProperty("enabled").GetBoolean());
                    break;
                case "connectRemembered":
                    _ = ConnectRememberedAsync(doc.RootElement.GetProperty("bluetoothAddress").GetString());
                    break;
                case "showMainWindow":
                    RestoreFromTray();
                    break;
                case "openExternalUrl":
                    if (doc.RootElement.TryGetProperty("url", out var urlProp))
                    {
                        OpenExternalUrl(urlProp.GetString());
                    }
                    break;
                case "openSettings":
                    OpenSettingsDialog();
                    break;
                case "getInitialState":
                case "requestState":
                    PostJsonToWeb(new
                    {
                        type = "hostState",
                        platform = "linux",
                        theme = ThemeName,
                        rememberedDevices = _settings.RememberedDevices,
                        isPortable = _appEnv.IsPortable,
                        bluetoothSupported = true
                    });
                    break;
            }
        }
    }

    public Task<IpcResponse> HandleIpcRequestAsync(IpcRequest request)
    {
        var tcs = new TaskCompletionSource<IpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        MarshalToGtk(() =>
        {
            try
            {
                var ver = LinuxDesktopBridgeHelpers.GetAppVersion();
                switch (request.Command.ToUpperInvariant())
                {
                    case IpcCommandProtocol.CmdActivate:
                        RestoreFromTray();
                        tcs.TrySetResult(IpcResponse.Success("Restored main window.", _latestFlyoutState, ver));
                        return;
                    case IpcCommandProtocol.CmdStatus:
                        tcs.TrySetResult(IpcResponse.Success(null, _latestFlyoutState, ver));
                        return;
                    case IpcCommandProtocol.CmdFlyout:
                        _flyoutWindow?.ToggleNearCursor(_settings.IsLightTheme);
                        tcs.TrySetResult(IpcResponse.Success("Toggled tray flyout.", _latestFlyoutState, ver));
                        return;
                    case IpcCommandProtocol.CmdQuit:
                        tcs.TrySetResult(IpcResponse.Success("Quitting.", version: ver));
                        ForceExit();
                        return;
                    case IpcCommandProtocol.CmdOpen:
                        // The dialog runs its own loop, so answer first.
                        tcs.TrySetResult(IpcResponse.Success($"Opened {request.Value}.", _latestFlyoutState, ver));
                        RestoreFromTray();
                        if (request.Value == "settings")
                        {
                            OpenSettingsDialog();
                        }
                        else
                        {
                            OpenCompanion("profiles");
                        }
                        return;
                    case IpcCommandProtocol.CmdRun when request.Value == HotkeyActions.ToggleFlyout:
                        _ = RunShortcutActionAsync(request.Value);
                        tcs.TrySetResult(IpcResponse.Success("Toggled tray flyout.", _latestFlyoutState, ver));
                        return;
                    default:
                        if (!_latestFlyoutState.IsConnected)
                        {
                            tcs.TrySetResult(IpcResponse.Fail("No device is currently connected."));
                            return;
                        }
                        if (request.Command.Equals(IpcCommandProtocol.CmdRun, StringComparison.OrdinalIgnoreCase))
                        {
                            _ = RunShortcutActionAsync(request.Value ?? "");
                        }
                        var cmd = IpcCommandProtocol.ToFlyoutCommand(request, _latestFlyoutState);
                        if (cmd is not null)
                        {
                            var json = JsonSerializer.Serialize(cmd);
                            EvaluateJavaScript($"window.earDesktop?.executeFlyoutCommand({json});");
                        }
                        tcs.TrySetResult(IpcResponse.Success($"Executed {request.Command}.", _latestFlyoutState, ver));
                        return;
                }
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(IpcResponse.Fail(ex.Message));
            }
        });
        return tcs.Task;
    }

    private void CheckLowBatteryAlerts(FlyoutState state)
    {
        if (!_settings.LowBatteryAlertsEnabled || _smokeTestMode || _mockBtTestMode)
        {
            return;
        }

        foreach (var alert in _lowBatteryMonitor.Evaluate(state, _settings.LowBatteryThreshold))
        {
            var title = LocalizationService.Get("low_battery_title", _settings.Language, alert.DeviceName);
            var body = LocalizationService.Get("low_battery_body", _settings.Language, T(alert.Component), alert.Percent);
            TrySendDesktopNotification(title, body, urgent: true);
            _diagnostics.Record("BAT", alert.Component, $"{alert.DeviceName} dropped to {alert.Percent}%");
        }
    }

    private static void TrySendDesktopNotification(string title, string body, bool urgent)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            var psi = new ProcessStartInfo("notify-send") { UseShellExecute = false };
            psi.ArgumentList.Add("--app-name=Nothing Ear (PC)");
            if (urgent)
            {
                psi.ArgumentList.Add("--urgency=normal");
            }
            psi.ArgumentList.Add(title);
            psi.ArgumentList.Add(body);
            using var proc = Process.Start(psi);
        }
        catch
        {
            // notify-send is optional on minimal Linux installs.
        }
    }

    private void HandleDeviceRecognized(JsonElement root)
    {
        if (_mockBtTestMode || _smokeTestMode)
        {
            return;
        }

        var btAddress = root.TryGetProperty("bluetoothAddress", out var addrEl) ? addrEl.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(btAddress))
        {
            btAddress = Volatile.Read(ref _activeBluetoothAddress) ?? _settings.LastDeviceAddress ?? "";
        }

        var deviceName = root.TryGetProperty("deviceName", out var nameEl) ? nameEl.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            deviceName = _settings.LastDeviceName ?? "";
        }

        var sku = root.TryGetProperty("sku", out var skuEl) ? skuEl.GetString() ?? "" : "";
        var modelBase = root.TryGetProperty("modelBase", out var baseEl) ? baseEl.GetString() ?? "" : "";
        var modelJson = root.TryGetProperty("modelJson", out var mjEl) ? mjEl.GetString() ?? "" : "";

        if (string.IsNullOrWhiteSpace(sku) || string.IsNullOrWhiteSpace(modelJson))
        {
            return;
        }

        _settings.UpsertRememberedDevice(btAddress, deviceName, sku, modelBase, modelJson);
        AppSettingsStore.Save(_appEnv, _settings);

        var rememberedJson = LinuxDesktopBridgeHelpers.SerializeRememberedDevices(_settings.RememberedDevices);
        EvaluateJavaScript($"window.__earRememberedDevices = {rememberedJson};");
    }

    private void RecordWebDiagnostic(JsonElement root)
    {
        var level = root.TryGetProperty("level", out var lvlEl) ? lvlEl.GetString() ?? "info" : "info";
        var source = root.TryGetProperty("source", out var srcEl) ? srcEl.GetString() ?? "web" : "web";
        var message = root.TryGetProperty("message", out var msgEl) ? msgEl.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var tag = level.Equals("error", StringComparison.OrdinalIgnoreCase)
            ? "WEB-ERR"
            : level.Equals("warn", StringComparison.OrdinalIgnoreCase) ? "WEB-WARN" : "WEB";
        _diagnostics.Record(tag, source, message);
        if (_debugMode)
        {
            Console.Error.WriteLine($"[EarPC Linux {tag}] ({source}) {message}");
        }
    }

    private void UpdateLiveDeviceStatus(JsonElement payload)
    {
        var model = payload.TryGetProperty("model", out var mEl) ? mEl.GetString() ?? "" : "";
        var battery = payload.TryGetProperty("batterySummary", out var bEl) ? bEl.GetString() ?? "" : "";
        if (!string.IsNullOrWhiteSpace(battery))
        {
            LinuxGtkInterop.gtk_label_set_text(_batteryLabel, battery);
            LinuxGtkInterop.gtk_widget_show(_batteryLabel);
        }
        else
        {
            LinuxGtkInterop.gtk_widget_hide(_batteryLabel);
        }

        var traySummary = string.IsNullOrWhiteSpace(model)
            ? T("Connected")
            : string.IsNullOrWhiteSpace(battery) ? model : $"{model} · {battery}";
        _trayService?.UpdateStatus(traySummary);
    }

    private void ShowFlyoutState(FlyoutState state)
    {
        _latestFlyoutState = _shortDrop.Update(state, DateTimeOffset.UtcNow);
        _automation?.UpdateState(_latestFlyoutState);
        _flyoutWindow?.UpdateState(_latestFlyoutState);
    }

    private void HandleLoadChanged(IntPtr webView, int loadEvent, IntPtr userData)
    {
        if (loadEvent != LinuxGtkInterop.WebKitLoadFinished)
        {
            return;
        }

        var currentUri = GetCurrentWebViewUri();
        _isOnHomeHub = currentUri.Contains("index.html", StringComparison.OrdinalIgnoreCase);

        if (_isOnHomeHub)
        {
            ShowFlyoutState(FlyoutState.Disconnected);
            LinuxGtkInterop.gtk_label_set_text(_contextLabel, T("Connection Hub"));
            _trayService?.UpdateStatus(T("Disconnected"));
            LinuxGtkInterop.gtk_widget_hide(_batteryLabel);
        }

        if (!string.IsNullOrEmpty(_pendingConnectionError) &&
            currentUri.Contains("index.html", StringComparison.OrdinalIgnoreCase))
        {
            var msgJson = JsonSerializer.Serialize(_pendingConnectionError);
            _pendingConnectionError = null;
            EvaluateJavaScript($"window.showHostConnectionError?.({msgJson});");
        }

        EvaluateJavaScript(LinuxDesktopBridgeHelpers.BuildApplyThemeScript(ThemeName));
        if (_isOnHomeHub)
        {
            // The start script still has the list from when the app started.
            EvaluateJavaScript($"window.__earRememberedDevices = {LinuxDesktopBridgeHelpers.SerializeRememberedDevices(_settings.RememberedDevices)};");
            LinuxGtkInterop.gtk_widget_hide(_homeButton);
        }
        else
        {
            LinuxGtkInterop.gtk_widget_show(_homeButton);
        }

        if (_mockBtTestMode)
        {
            RunMockBtVerificationStep(currentUri);
            return;
        }

        if (_smokeTestMode && !_smokeProbeDispatched)
        {
            _smokeProbeDispatched = true;
            const string probeScript = """
                (() => {
                  const report = async () => {
                    let routeOk = false;
                    try {
                      const res = await fetch('/MainControl_twos');
                      routeOk = res.ok;
                    } catch {
                      routeOk = false;
                    }
                    window.chrome?.webview?.postMessage({
                      type: 'smokeCheck',
                      hasBridge: Boolean(window.chrome?.webview && window.earDesktop),
                      hasSerialPolyfill: 'serial' in navigator,
                      hasConnectButton: Boolean(document.querySelector('#scan_button-c')),
                      deviceCount: document.querySelectorAll('[data-device-card]').length,
                      mainControlRouteOk: routeOk,
                      href: window.location.href
                    });
                  };
                  setTimeout(report, 150);
                })();
                """;
            EvaluateJavaScript(probeScript);
        }
    }

    private void RunMockBtVerificationStep(string currentUri)
    {
        if (!_mockBtConnectTriggered &&
            currentUri.Contains("index.html", StringComparison.OrdinalIgnoreCase))
        {
            _mockBtConnectTriggered = true;
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                MarshalToGtk(() => EvaluateJavaScript("document.getElementById('scan_button')?.click();"));
            });
            return;
        }

        if (_mockBtDisconnectTested &&
            currentUri.Contains("index.html", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("[EarPC Linux MockBT] Disconnect recovery back to index.html succeeded.");
            LinuxGtkInterop.gtk_main_quit();
            return;
        }

        if (currentUri.Contains("MainControl_twos", StringComparison.OrdinalIgnoreCase))
        {
            const string verifyScript = """
                (() => {
                  const deadline = Date.now() + 7000;
                  const timer = setInterval(() => {
                    const fw = (document.getElementById('settings_subtitle_firmware')?.textContent || '').trim();
                    const batL = (document.getElementById('battery-l')?.textContent || '').trim();
                    const batR = (document.getElementById('battery-r')?.textContent || '').trim();
                    const prod = (document.getElementById('prod_name')?.textContent || '').trim();
                    const overlay = document.getElementById('device_loading_overlay');
                    const overlayHidden = !overlay || window.getComputedStyle(overlay).display === 'none';
                    if ((overlayHidden && fw === '1.0.1.54' && batL.includes('85') && batR.includes('90')) || Date.now() > deadline) {
                      clearInterval(timer);
                      if (window.earDesktop && typeof window.earDesktop.executeFlyoutCommand === 'function') {
                        window.earDesktop.executeFlyoutCommand({ action: 'selectEqMode', index: 1 });
                        window.earDesktop.executeFlyoutCommand({ action: 'setAncMode', mode: 'on' });
                        window.earDesktop.executeFlyoutCommand({ action: 'setAncStrength', strength: 'low' });
                        window.earDesktop.executeFlyoutCommand({ action: 'setAncStrength', strength: 'high' });
                      }
                      const rightArrow = document.getElementById('right-arrow');
                      if (rightArrow) {
                        rightArrow.click();
                        setTimeout(() => { rightArrow.click(); }, 250);
                      }
                      if (window.earDesktop && typeof window.earDesktop.applyTheme === 'function') {
                        window.earDesktop.applyTheme('light');
                      }
                      setTimeout(() => {
                        const p1 = document.getElementById('page_1_container');
                        const p2 = document.getElementById('page_2_container');
                        const p3 = document.getElementById('page_3_container');
                        const op1 = p1 ? parseFloat(window.getComputedStyle(p1).opacity || '1') : -1;
                        const op2 = p2 ? parseFloat(window.getComputedStyle(p2).opacity || '1') : -1;
                        const op3 = p3 ? parseFloat(window.getComputedStyle(p3).opacity || '0') : -1;
                        const themeVal = document.documentElement.dataset.theme || '';
                        const hasCredit = !!document.getElementById('mr1124_credit_line');
                        const ancSupportedNow = typeof ancSupported === 'function' ? !!ancSupported() : false;
                        const ancSelectorMl = document.getElementById('selector')?.style?.marginLeft || '';
                        const ancOnEl = document.getElementById('ANC_on');
                        const ancOnFill = ancOnEl ? window.getComputedStyle(ancOnEl).fill : '';
                        const ancOnPriority = ancOnEl ? ancOnEl.style.getPropertyPriority('fill') : '';
                        const stage1Height = document.getElementById('stage_one_button')?.style?.height || '';
                        window.chrome?.webview?.postMessage({
                          type: 'mockBtVerified',
                          firmware: fw,
                          batteryLeft: batL,
                          batteryRight: batR,
                          prodName: prod,
                          op1,
                          op2,
                          op3,
                          carouselPage: window.__earCurrentCarouselPage ?? -1,
                          inlineOp1: p1 ? p1.style.opacity : '',
                          inlineOp3: p3 ? p3.style.opacity : '',
                          themeVal,
                          hasCredit,
                          ancSupportedNow,
                          ancSelectorMl,
                          ancOnFill,
                          ancOnPriority,
                          stage1Height
                        });
                      }, 850);
                    }
                  }, 100);
                })();
                """;
            EvaluateJavaScript(verifyScript);
        }
    }

    private bool HasExpectedMockFlyoutState() =>
        _latestFlyoutState.IsConnected &&
        _latestFlyoutState.Battery.Left == 85 &&
        _latestFlyoutState.Battery.Right == 90 &&
        _latestFlyoutState.Equalizer.Supported &&
        _latestFlyoutState.Equalizer.Modes.Count >= 4 &&
        _latestFlyoutState.Anc.Supported &&
        _latestFlyoutState.Anc.Mode == "on" &&
        _latestFlyoutState.Anc.Strength == "high";

    private void HandleMockBtVerified(JsonElement payload, int flyoutChecksLeft = 30)
    {
        if (_mockBtPhaseVerified)
        {
            return;
        }
        if (!HasExpectedMockFlyoutState() && flyoutChecksLeft > 0)
        {
            // The page reports its state to the tray panel a moment later, which takes longer on a slow machine.
            _ = Task.Run(async () =>
            {
                await Task.Delay(100).ConfigureAwait(false);
                MarshalToGtk(() => HandleMockBtVerified(payload, flyoutChecksLeft - 1));
            });
            return;
        }
        _mockBtPhaseVerified = true;

        var fw = payload.TryGetProperty("firmware", out var fwEl) ? fwEl.GetString() ?? "" : "";
        var batL = payload.TryGetProperty("batteryLeft", out var blEl) ? blEl.GetString() ?? "" : "";
        var batR = payload.TryGetProperty("batteryRight", out var brEl) ? brEl.GetString() ?? "" : "";
        var prodName = payload.TryGetProperty("prodName", out var prodEl) ? prodEl.GetString() ?? "" : "";
        var op1 = payload.TryGetProperty("op1", out var o1El) ? o1El.GetDouble() : -1;
        var op2 = payload.TryGetProperty("op2", out var o2El) ? o2El.GetDouble() : -1;
        var op3 = payload.TryGetProperty("op3", out var o3El) ? o3El.GetDouble() : -1;
        var carouselPage = payload.TryGetProperty("carouselPage", out var cpEl) ? cpEl.GetInt32() : -1;
        var inlineOp1 = payload.TryGetProperty("inlineOp1", out var io1El) ? io1El.GetString() ?? "" : "";
        var inlineOp3 = payload.TryGetProperty("inlineOp3", out var io3El) ? io3El.GetString() ?? "" : "";
        var themeVal = payload.TryGetProperty("themeVal", out var thEl) ? thEl.GetString() ?? "" : "";
        var hasCredit = payload.TryGetProperty("hasCredit", out var crEl) && crEl.GetBoolean();
        var ancSupportedNow = payload.TryGetProperty("ancSupportedNow", out var asEl) && asEl.GetBoolean();
        var ancSelectorMl = payload.TryGetProperty("ancSelectorMl", out var mlEl) ? mlEl.GetString() ?? "" : "";
        var ancOnFill = payload.TryGetProperty("ancOnFill", out var afEl) ? afEl.GetString() ?? "" : "";
        var ancOnPriority = payload.TryGetProperty("ancOnPriority", out var apEl) ? apEl.GetString() ?? "" : "";
        var stage1Height = payload.TryGetProperty("stage1Height", out var s1El) ? s1El.GetString() ?? "" : "";

        var hasEqSet = _mockTransport?.ReceivedSppCommands.Any(c => c.Command == 0xF010 && c.Payload.Length > 0 && c.Payload[0] == 3) == true;
        var hasAncSet = _mockTransport?.ReceivedSppCommands.Any(c => c.Command == 0xF00F) == true;
        var hasAncHighSet = _mockTransport?.ReceivedSppCommands.Any(c => c.Command == 0xF00F && c.Payload.Length >= 2 && c.Payload[0] == 0x01 && c.Payload[1] == 0x01) == true;
        var hasAncDom = ancSupportedNow &&
                        ancSelectorMl == "16px" &&
                        ancOnPriority != "important" &&
                        !string.IsNullOrWhiteSpace(ancOnFill) &&
                        stage1Height.Contains("0.75rem", StringComparison.OrdinalIgnoreCase);
        var hasCleanCarousel = op1 > 0.9 && op2 > 0.9 && op3 > 0.9;
        var hasThemeAndCredit = themeVal == "light" && hasCredit;
        var hasFlyoutState = HasExpectedMockFlyoutState();

        Console.WriteLine(
            $"[EarPC Linux MockBT] prod='{prodName}' fw={fw} batL='{batL}' batR='{batR}' eq={hasEqSet} anc={hasAncSet} ancHigh={hasAncHighSet} ancDom={hasAncDom}(ml='{ancSelectorMl}',fill='{ancOnFill}',prio='{ancOnPriority}',dot='{stage1Height}') carousel=({op1:F2},{op2:F2},{op3:F2}) page={carouselPage} inline=({inlineOp1},{inlineOp3}) theme={themeVal} credit={hasCredit} flyout={hasFlyoutState}");

        if (fw != "1.0.1.54" || !batL.Contains("85", StringComparison.Ordinal) || !batR.Contains("90", StringComparison.Ordinal) ||
            !hasEqSet || !hasAncSet || !hasAncHighSet || !hasAncDom || !hasCleanCarousel || !hasThemeAndCredit || !hasFlyoutState)
        {
            Console.Error.WriteLine($"[EarPC Linux MockBT] Verification assertion failed. Tray panel state: {JsonSerializer.Serialize(_latestFlyoutState)}");
            _exitCode = 1;
            LinuxGtkInterop.gtk_main_quit();
            return;
        }

        _mockBtDisconnectTested = true;
        _mockTransport?.SimulateRemoteDisconnect();

        _ = Task.Run(async () =>
        {
            await Task.Delay(4500).ConfigureAwait(false);
            MarshalToGtk(() =>
            {
                if (_mockBtDisconnectTested &&
                    !GetCurrentWebViewUri().Contains("index.html", StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine("[EarPC Linux MockBT] Timed out waiting for disconnect redirect back to index.html.");
                    _exitCode = 1;
                    LinuxGtkInterop.gtk_main_quit();
                }
            });
        });
    }

    private bool HandleDecidePolicy(IntPtr webView, IntPtr decision, int decisionType, IntPtr userData)
    {
        if (decisionType != LinuxGtkInterop.WebKitPolicyDecisionTypeNavigationAction &&
            decisionType != LinuxGtkInterop.WebKitPolicyDecisionTypeNewWindowAction)
        {
            return false;
        }

        var action = LinuxGtkInterop.webkit_navigation_policy_decision_get_navigation_action(decision);
        if (action == IntPtr.Zero)
        {
            return false;
        }

        var req = LinuxGtkInterop.webkit_navigation_action_get_request(action);
        var uriString = req != IntPtr.Zero
            ? Marshal.PtrToStringUTF8(LinuxGtkInterop.webkit_uri_request_get_uri(req))
            : null;

        if (string.IsNullOrWhiteSpace(uriString))
        {
            return false;
        }

        if (uriString.StartsWith(LinuxVirtualAssetRouter.CustomOrigin, StringComparison.OrdinalIgnoreCase))
        {
            if (_serialBridge is not null && _serialBridge.HasOpenPorts)
            {
                _ = Task.Run(async () =>
                {
                    try { await _serialBridge.CloseAllOpenPortsAsync().ConfigureAwait(false); } catch { }
                });
            }
            return false;
        }

        LinuxGtkInterop.webkit_policy_decision_ignore(decision);
        OpenExternalUrl(uriString);
        return true;
    }

    private void HandleSmokeCheckPayload(JsonElement root)
    {
        var hasBridge = root.TryGetProperty("hasBridge", out var b) && b.GetBoolean();
        var hasSerial = root.TryGetProperty("hasSerialPolyfill", out var s) && s.GetBoolean();
        var hasButton = root.TryGetProperty("hasConnectButton", out var btn) && btn.GetBoolean();
        var routeOk = root.TryGetProperty("mainControlRouteOk", out var r) && r.GetBoolean();
        var deviceCount = root.TryGetProperty("deviceCount", out var d) ? d.GetInt32() : 0;

        Console.WriteLine(
            $"[EarPC Linux Smoke] webkit4.1={LinuxGtkInterop.IsWebKit41Active} bridge={hasBridge} serial={hasSerial} button={hasButton} routeOk={routeOk} devices={deviceCount}");

        _exitCode = hasBridge && hasSerial && hasButton && routeOk && deviceCount > 0 ? 0 : 1;
        LinuxGtkInterop.gtk_main_quit();
    }

    private string ThemeName => _settings.IsLightTheme ? "light" : "dark";

    /// <summary>Applies "system", "dark" or "light"; null applies the current setting again.</summary>
    private void ApplyTheme(string? requestedTheme, bool persist, bool pushToWeb)
    {
        if (requestedTheme is not null)
        {
            _settings.Theme = requestedTheme.ToLowerInvariant() is "light" or "dark" ? requestedTheme.ToLowerInvariant() : "system";
        }
        var normalized = ThemeName;
        if (persist)
        {
            AppSettingsStore.Save(_appEnv, _settings);
        }

        if (_window != IntPtr.Zero)
        {
            var isDark = normalized == "dark";
            var windowContext = LinuxGtkInterop.gtk_widget_get_style_context(_window);
            var barContext = LinuxGtkInterop.gtk_widget_get_style_context(_headerBar);

            if (isDark)
            {
                LinuxGtkInterop.gtk_style_context_remove_class(windowContext, "ear-light");
                LinuxGtkInterop.gtk_style_context_add_class(windowContext, "ear-dark");
                LinuxGtkInterop.gtk_style_context_remove_class(barContext, "ear-light");
                LinuxGtkInterop.gtk_style_context_add_class(barContext, "ear-dark");
            }
            else
            {
                LinuxGtkInterop.gtk_style_context_remove_class(windowContext, "ear-dark");
                LinuxGtkInterop.gtk_style_context_add_class(windowContext, "ear-light");
                LinuxGtkInterop.gtk_style_context_remove_class(barContext, "ear-dark");
                LinuxGtkInterop.gtk_style_context_add_class(barContext, "ear-light");
            }

            var windowIcon = isDark ? _darkWindowPixbuf : _lightWindowPixbuf;
            if (windowIcon != IntPtr.Zero)
            {
                LinuxGtkInterop.gtk_window_set_icon(_window, windowIcon);
            }

            var headerIcon = isDark ? _darkHeaderPixbuf : _lightHeaderPixbuf;
            if (_headerIcon != IntPtr.Zero && headerIcon != IntPtr.Zero)
            {
                LinuxGtkInterop.gtk_image_set_from_pixbuf(_headerIcon, headerIcon);
            }
        }

        _trayService?.SetTheme(normalized == "light");
        _flyoutWindow?.ApplyTheme(normalized == "light");
        _companionWindow?.ApplyTheme(normalized == "light");

        if (pushToWeb)
        {
            EvaluateJavaScript(LinuxDesktopBridgeHelpers.BuildApplyThemeScript(normalized));
        }
    }

    private void PostJsonToWeb(object payload)
    {
        var json = JsonSerializer.Serialize(payload);
        EvaluateJavaScript(LinuxDesktopBridgeHelpers.BuildReceiveHostMessageScript(json));
    }

    private void PostRawJsonToWeb(string json)
    {
        EvaluateJavaScript(LinuxDesktopBridgeHelpers.BuildReceiveHostMessageScript(json));
    }

    private void EvaluateJavaScript(string script)
    {
        if (_webView == IntPtr.Zero || string.IsNullOrWhiteSpace(script))
        {
            return;
        }

        LinuxGtkInterop.webkit_web_view_run_javascript(_webView, script, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    private string GetCurrentWebViewUri()
    {
        if (_webView == IntPtr.Zero)
        {
            return string.Empty;
        }

        var ptr = LinuxGtkInterop.webkit_web_view_get_uri(_webView);
        return ptr != IntPtr.Zero ? (Marshal.PtrToStringUTF8(ptr) ?? string.Empty) : string.Empty;
    }

    private void MarshalToGtk(Action action) => MarshalToGtk(action, null);

    private void MarshalToGtk(Action action, Action? onDropped)
    {
        if (_isShuttingDown)
        {
            onDropped?.Invoke();
            return;
        }

        var handle = GCHandle.Alloc(action);
        var sourceId = LinuxGtkInterop.g_idle_add(IdleTrampoline, GCHandle.ToIntPtr(handle));
        if (sourceId == 0)
        {
            handle.Free();
            onDropped?.Invoke();
        }
    }

    private static int ExecuteMarshaledAction(IntPtr userData)
    {
        var handle = GCHandle.FromIntPtr(userData);
        try
        {
            if (handle.Target is Action action)
            {
                action();
            }
        }
        finally
        {
            handle.Free();
        }

        return 0;
    }

    private void LoadWindowIcons()
    {
        _darkWindowPixbuf = LoadEmbeddedPixbuf("desktop-ui/icons/dark_mode.png", 64);
        _lightWindowPixbuf = LoadEmbeddedPixbuf("desktop-ui/icons/light_mode.png", 64);
        _darkHeaderPixbuf = LoadEmbeddedPixbuf("desktop-ui/icons/dark_mode.png", 20);
        _lightHeaderPixbuf = LoadEmbeddedPixbuf("desktop-ui/icons/light_mode.png", 20);
        _darkFlyoutPixbuf = LoadEmbeddedPixbuf("desktop-ui/icons/dark_mode.png", 28);
        _lightFlyoutPixbuf = LoadEmbeddedPixbuf("desktop-ui/icons/light_mode.png", 28);
    }

    private IntPtr LoadEmbeddedPixbuf(string logicalName, int size)
    {
        if (!_assetRouter.TryGetEmbeddedResource(logicalName, out var bytes) || bytes.Length == 0)
        {
            return IntPtr.Zero;
        }

        var loader = LinuxGtkInterop.gdk_pixbuf_loader_new();
        if (loader == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        try
        {
            if (!LinuxGtkInterop.gdk_pixbuf_loader_write(loader, bytes, (nuint)bytes.Length, out var writeErr))
            {
                if (writeErr != IntPtr.Zero) LinuxGtkInterop.g_error_free(writeErr);
                return IntPtr.Zero;
            }

            if (!LinuxGtkInterop.gdk_pixbuf_loader_close(loader, out var closeErr))
            {
                if (closeErr != IntPtr.Zero) LinuxGtkInterop.g_error_free(closeErr);
                return IntPtr.Zero;
            }

            var rawPixbuf = LinuxGtkInterop.gdk_pixbuf_loader_get_pixbuf(loader);
            if (rawPixbuf == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            var scaled = LinuxGtkInterop.gdk_pixbuf_scale_simple(rawPixbuf, size, size, LinuxGtkInterop.GdkInterpBilinear);
            if (scaled != IntPtr.Zero)
            {
                return scaled;
            }

            LinuxGtkInterop.g_object_ref(rawPixbuf);
            return rawPixbuf;
        }
        finally
        {
            LinuxGtkInterop.g_object_unref(loader);
        }
    }

    private void BuildCssProvider()
    {
        const string css = """
            * {
              outline-width: 0;
              outline-style: none;
            }
            window.ear-dark, headerbar.ear-dark, window.ear-picker-window.ear-dark {
              background-color: #0D0D11;
              background-image: linear-gradient(to bottom, #16161C, #0F0F13);
              color: #F4F4F6;
              border-bottom: 1px solid #26262F;
            }
            window.ear-light, headerbar.ear-light, window.ear-picker-window.ear-light {
              background-color: #F8F9FB;
              background-image: linear-gradient(to bottom, #FFFFFF, #F3F4F8);
              color: #111114;
              border-bottom: 1px solid #DFE1EA;
            }
            headerbar.ear-dark {
              min-height: 46px;
              padding: 4px 12px;
              box-shadow: none;
            }
            headerbar.ear-light {
              min-height: 46px;
              padding: 4px 12px;
              box-shadow: none;
            }
            window.ear-dark label,
            headerbar.ear-dark label,
            headerbar.ear-dark label.ear-title,
            window.ear-picker-window.ear-dark label {
              color: #F4F4F6;
              text-shadow: none;
            }
            window.ear-light label,
            headerbar.ear-light label,
            headerbar.ear-light label.ear-title,
            window.ear-picker-window.ear-light label {
              color: #111114;
              text-shadow: none;
            }
            label.ear-title {
              font-weight: 700;
              letter-spacing: 0.7px;
              font-size: 12px;
            }
            headerbar.ear-dark button.titlebutton,
            headerbar.ear-dark button.titlebutton:backdrop {
              background-color: #1E1E24;
              background-image: none;
              color: #E4E4E7;
              border: 1px solid #2E2E36;
              border-radius: 999px;
              min-height: 24px;
              min-width: 24px;
              padding: 2px;
              margin: 0 2px;
              box-shadow: none;
              text-shadow: none;
              -gtk-icon-shadow: none;
            }
            headerbar.ear-dark button.titlebutton image {
              color: #E4E4E7;
            }
            headerbar.ear-dark button.titlebutton:hover {
              background-color: #2B2B34;
              color: #FFFFFF;
            }
            headerbar.ear-dark button.titlebutton.close:hover {
              background-color: #D71921;
              border-color: #D71921;
              color: #FFFFFF;
            }
            headerbar.ear-light button.titlebutton,
            headerbar.ear-light button.titlebutton:backdrop {
              background-color: #F2F2F6;
              background-image: none;
              color: #18181B;
              border: 1px solid #D8D8E0;
              border-radius: 999px;
              min-height: 24px;
              min-width: 24px;
              padding: 2px;
              margin: 0 2px;
              box-shadow: none;
              text-shadow: none;
              -gtk-icon-shadow: none;
            }
            headerbar.ear-light button.titlebutton image {
              color: #18181B;
            }
            headerbar.ear-light button.titlebutton:hover {
              background-color: #E4E4EC;
              color: #09090B;
            }
            headerbar.ear-light button.titlebutton.close:hover {
              background-color: #D71921;
              border-color: #D71921;
              color: #FFFFFF;
            }
            label.ear-badge,
            .ear-badge {
              min-height: 0;
              min-width: 0;
              font-family: monospace;
              font-size: 10px;
              font-weight: 700;
              letter-spacing: 0.5px;
              padding: 2px 9px;
              border-radius: 999px;
            }
            headerbar.ear-dark label.ear-badge,
            headerbar.ear-dark .ear-badge {
              background-color: #1E1E24;
              color: #D4D4D8;
              border: 1px solid #2E2E36;
            }
            headerbar.ear-light label.ear-badge,
            headerbar.ear-light .ear-badge {
              background-color: #F2F2F6;
              color: #27272A;
              border: 1px solid #DCDCE3;
            }
            headerbar.ear-dark label.ear-mode-pill {
              background-color: #281316;
              color: #FDA4AF;
              border-color: #5C1D24;
            }
            headerbar.ear-light label.ear-mode-pill {
              background-color: #FEE2E2;
              color: #B91C1C;
              border-color: #FECACA;
            }
            button.ear-edition-btn label {
              color: #D71921;
              font-weight: 700;
            }
            label.ear-battery-pill,
            .ear-battery-pill {
              min-height: 0;
              min-width: 0;
              font-family: monospace;
              font-size: 10px;
              font-weight: 700;
              padding: 2px 9px;
              border-radius: 999px;
              background-color: #153824;
              color: #4ADE80;
              border: 1px solid #1E5636;
            }
            headerbar.ear-light label.ear-battery-pill,
            headerbar.ear-light .ear-battery-pill {
              background-color: #DCFCE7;
              color: #15803D;
              border: 1px solid #BBF7D0;
            }
            button.ear-header-btn,
            .ear-header-btn {
              min-height: 0;
              min-width: 0;
              padding: 4px 9px;
              border-radius: 999px;
              font-size: 11px;
              font-weight: 600;
              box-shadow: none;
              text-shadow: none;
              background-image: none;
              transition: background-color 180ms ease, border-color 180ms ease, color 180ms ease;
            }
            .ear-dark button.ear-header-btn,
            .ear-dark .ear-header-btn {
              background-color: #1B1B22;
              background-image: linear-gradient(to bottom, #22222B, #191920);
              color: #F4F4F6;
              border: 1px solid #2B2B36;
              border-top-color: #3E3E4E;
            }
            .ear-dark button.ear-header-btn label {
              color: #F4F4F6;
            }
            .ear-dark button.ear-header-btn:hover,
            .ear-dark .ear-header-btn:hover {
              background-color: #282832;
              background-image: linear-gradient(to bottom, #30303C, #24242E);
              border-color: #454556;
            }
            .ear-light button.ear-header-btn,
            .ear-light .ear-header-btn {
              background-color: #F2F3F7;
              background-image: linear-gradient(to bottom, #FFFFFF, #ECEEF3);
              color: #111114;
              border: 1px solid #D8DAE4;
              border-top-color: #D8DAE4;
            }
            .ear-light button.ear-header-btn label {
              color: #111114;
            }
            .ear-light button.ear-header-btn:hover,
            .ear-light .ear-header-btn:hover {
              background-color: #E5E7EF;
              border-color: #C3C6D4;
            }
            window.ear-picker-window button {
              min-height: 0;
              padding: 5px 12px;
              border-radius: 8px;
              background-image: none;
              box-shadow: none;
              text-shadow: none;
            }
            window.ear-picker-window.ear-dark button {
              background-color: #1E1E24;
              color: #F4F4F6;
              border: 1px solid #2E2E36;
            }
            window.ear-picker-window.ear-light button {
              background-color: #F4F4F7;
              color: #111114;
              border: 1px solid #D4D4DC;
            }
            window.ear-picker-window.ear-dark button.ear-primary-btn {
              background-color: #F4F4F5;
              color: #09090B;
              border-color: #FFFFFF;
            }
            window.ear-picker-window.ear-dark button.ear-primary-btn label {
              color: #09090B;
            }
            window.ear-picker-window.ear-light button.ear-primary-btn {
              background-color: #18181B;
              color: #FFFFFF;
              border-color: #18181B;
            }
            window.ear-picker-window.ear-light button.ear-primary-btn label {
              color: #FFFFFF;
            }
            .ear-primary-btn {
              font-weight: 700;
            }
            window.ear-picker-window.ear-dark button.ear-primary-btn,
            window.ear-picker-window.ear-dark button.ear-seg-active {
              background-color: #F4F4F5;
              background-image: none;
              border-color: #FFFFFF;
            }
            window.ear-picker-window.ear-dark button.ear-seg-active label { color: #09090B; }
            window.ear-picker-window.ear-light button.ear-seg-active label { color: #FFFFFF; }
            window.ear-picker-window.ear-light button.ear-primary-btn,
            window.ear-picker-window.ear-light button.ear-seg-active {
              background-color: #18181B;
              background-image: none;
              border-color: #18181B;
            }
            .ear-console-scroll {
              border-radius: 10px;
              border: 1px solid #262630;
            }
            .ear-dark .ear-console-scroll,
            .ear-dark .ear-console-list {
              background-color: #07070A;
              border-color: #24242E;
            }
            .ear-light .ear-console-scroll,
            .ear-light .ear-console-list {
              background-color: #F4F5F8;
              border-color: #D8DBE4;
            }
            .ear-log-row {
              padding: 2px 6px;
              font-family: monospace;
              font-size: 11px;
            }
            .ear-log-time, .ear-log-tag, .ear-log-msg, .ear-log-auth, .ear-log-open, .ear-log-tx, .ear-log-rx, .ear-log-err, .ear-log-warn {
              font-family: monospace;
              font-size: 11px;
            }
            .ear-dark .ear-log-time { color: #6E6E7C; }
            .ear-light .ear-log-time { color: #6B7280; }
            .ear-dark .ear-log-msg { color: #D4D4DC; }
            .ear-light .ear-log-msg { color: #18181B; }
            .ear-dark .ear-log-auth { color: #4ADE80; font-weight: 700; }
            .ear-light .ear-log-auth { color: #15803D; font-weight: 700; }
            .ear-dark .ear-log-open { color: #60A5FA; font-weight: 700; }
            .ear-light .ear-log-open { color: #1D4ED8; font-weight: 700; }
            .ear-dark .ear-log-tx { color: #C084FC; font-weight: 700; }
            .ear-light .ear-log-tx { color: #7E22CE; font-weight: 700; }
            .ear-dark .ear-log-rx { color: #22D3EE; font-weight: 700; }
            .ear-light .ear-log-rx { color: #0E7490; font-weight: 700; }
            .ear-dark .ear-log-err { color: #F87171; font-weight: 700; }
            .ear-light .ear-log-err { color: #B91C1C; font-weight: 700; }
            .ear-dark .ear-log-warn { color: #FBBF24; font-weight: 700; }
            .ear-light .ear-log-warn { color: #B45309; font-weight: 700; }
            switch {
              border-radius: 999px;
              min-width: 40px;
              min-height: 22px;
            }
            .ear-dark switch {
              background-color: #2A2A34;
              border: 1px solid #3C3C4A;
            }
            .ear-dark switch:checked {
              background-color: #F4F4F5;
              border-color: #FFFFFF;
            }
            .ear-light switch {
              background-color: #D5D7E0;
              border: 1px solid #C2C5D0;
            }
            .ear-light switch:checked {
              background-color: #111114;
              border-color: #111114;
            }
            switch slider {
              border-radius: 999px;
              min-width: 16px;
              min-height: 16px;
            }
            .ear-dark switch slider { background-color: #A1A1AA; }
            .ear-dark switch:checked slider { background-color: #09090B; }
            .ear-light switch slider { background-color: #FFFFFF; }
            .ear-picker-heading {
              font-size: 15px;
              font-weight: 700;
            }
            .ear-picker-subtitle {
              font-size: 12px;
              opacity: 0.78;
            }
            .ear-picker-list {
              background-color: transparent;
            }
            .ear-picker-name {
              font-size: 13px;
              font-weight: 600;
            }
            .ear-picker-detail {
              font-size: 11px;
              opacity: 0.72;
            }
            .ear-picker-empty {
              font-size: 12px;
              padding: 24px;
              opacity: 0.8;
            }
            .ear-status-connected {
              font-size: 10px;
              font-weight: 700;
              padding: 3px 8px;
              border-radius: 999px;
              background-color: #153824;
              color: #4ADE80;
            }
            .ear-status-paired {
              font-size: 10px;
              font-weight: 600;
              padding: 3px 8px;
              border-radius: 999px;
              background-color: #27272A;
              color: #A1A1AA;
            }
            window.ear-flyout-window.ear-dark {
              background-color: #0F0F13;
              background-image: linear-gradient(to bottom, #17171D, #0E0E12);
              color: #F4F4F6;
              border: 1px solid #2A2A35;
              border-top-color: #414152;
            }
            window.ear-flyout-window.ear-light {
              background-color: #F7F8FB;
              background-image: linear-gradient(to bottom, #FFFFFF, #F2F3F7);
              color: #111114;
              border: 1px solid #D5D7E2;
              border-top-color: #D8DAE4;
            }
            .ear-flyout-card {
              padding: 12px;
              border-radius: 14px;
            }
            .ear-dark .ear-flyout-card {
              background-color: #18181F;
              background-image: linear-gradient(to bottom, #1F1F27, #16161C);
              border: 1px solid #282833;
              border-top-color: #3A3A4A;
            }
            .ear-light .ear-flyout-card {
              background-color: #FFFFFF;
              background-image: linear-gradient(to bottom, #FFFFFF, #F6F7FB);
              border: 1px solid #E1E3EC;
              border-top-color: #D8DAE4;
            }
            .ear-flyout-title {
              font-size: 13px;
              font-weight: 700;
            }
            .ear-flyout-subtitle {
              font-size: 11px;
              opacity: 0.78;
            }
            .ear-flyout-section {
              font-size: 11px;
              font-weight: 700;
              opacity: 0.85;
            }
            button.ear-flyout-seg,
            .ear-flyout-seg {
              min-height: 0;
              min-width: 0;
              padding: 6px 10px;
              border-radius: 10px;
              font-size: 11px;
              font-weight: 600;
              box-shadow: none;
              text-shadow: none;
              background-image: none;
              transition: background-color 180ms ease, border-color 180ms ease, color 180ms ease;
            }
            .ear-dark button.ear-flyout-seg,
            .ear-dark .ear-flyout-seg {
              background-color: #1C1C22;
              color: #D4D4D8;
              border: 1px solid #2B2B34;
            }
            .ear-dark button.ear-flyout-seg label {
              color: #D4D4D8;
            }
            .ear-light button.ear-flyout-seg,
            .ear-light .ear-flyout-seg {
              background-color: #EFEFF4;
              color: #18181B;
              border: 1px solid #D8D8E2;
            }
            .ear-light button.ear-flyout-seg label {
              color: #18181B;
            }
            .ear-dark button.ear-seg-active,
            .ear-dark .ear-seg-active {
              background-color: #F4F4F5;
              color: #09090B;
              border: 1px solid #FFFFFF;
              font-weight: 700;
            }
            .ear-dark button.ear-seg-active label {
              color: #09090B;
            }
            .ear-light button.ear-seg-active,
            .ear-light .ear-seg-active {
              background-color: #18181B;
              color: #FFFFFF;
              border: 1px solid #18181B;
              font-weight: 700;
            }
            .ear-light button.ear-seg-active label {
              color: #FFFFFF;
            }
            button.ear-flyout-accent-btn,
            .ear-flyout-accent-btn {
              min-height: 0;
              padding: 7px 12px;
              border-radius: 999px;
              font-weight: 700;
              font-size: 12px;
              background-image: none;
              box-shadow: none;
              text-shadow: none;
            }
            .ear-dark button.ear-flyout-accent-btn,
            .ear-dark .ear-flyout-accent-btn {
              background-color: #FFFFFF;
              color: #09090B;
              border: 1px solid #FFFFFF;
            }
            .ear-dark button.ear-flyout-accent-btn label {
              color: #09090B;
            }
            .ear-light button.ear-flyout-accent-btn,
            .ear-light .ear-flyout-accent-btn {
              background-color: #18181B;
              color: #FFFFFF;
              border: 1px solid #18181B;
            }
            .ear-light button.ear-flyout-accent-btn label {
              color: #FFFFFF;
            }
            button.ear-flyout-accent-btn:hover {
              background-color: #D71921;
              border-color: #D71921;
              color: #FFFFFF;
            }
            button.ear-flyout-accent-btn:hover label {
              color: #FFFFFF;
            }
            button.ear-flyout-mini-btn,
            .ear-flyout-mini-btn {
              min-height: 0;
              min-width: 0;
              padding: 3px 7px;
              border-radius: 6px;
              font-size: 10px;
              font-weight: 600;
              background-image: none;
              box-shadow: none;
              text-shadow: none;
            }
            .ear-dark button.ear-flyout-mini-btn,
            .ear-dark .ear-flyout-mini-btn {
              background-color: #202026;
              color: #E4E4E7;
              border: 1px solid #303039;
            }
            .ear-dark button.ear-flyout-mini-btn label {
              color: #E4E4E7;
            }
            .ear-dark button.ear-flyout-mini-btn:hover,
            .ear-dark .ear-flyout-mini-btn:hover {
              background-color: #2C2C34;
              color: #FFFFFF;
            }
            .ear-dark button.ear-flyout-mini-btn:hover label {
              color: #FFFFFF;
            }
            .ear-light button.ear-flyout-mini-btn,
            .ear-light .ear-flyout-mini-btn {
              background-color: #EFEFF4;
              color: #18181B;
              border: 1px solid #D4D4DC;
            }
            .ear-light button.ear-flyout-mini-btn label {
              color: #18181B;
            }
            .ear-light button.ear-flyout-mini-btn:hover,
            .ear-light .ear-flyout-mini-btn:hover {
              background-color: #E2E2EA;
              color: #09090B;
            }
            .ear-light button.ear-flyout-mini-btn:hover label {
              color: #09090B;
            }
            .ear-dark progressbar trough {
              background-color: #27272E;
              border-color: #27272E;
              min-height: 4px;
              border-radius: 999px;
            }
            .ear-light progressbar trough {
              background-color: #E4E4EA;
              border-color: #E4E4EA;
              min-height: 4px;
              border-radius: 999px;
            }
            scale { padding: 6px 8px; min-height: 0; }
            scale trough { min-height: 5px; border: none; border-radius: 999px; background-image: none; box-shadow: none; }
            scale highlight { min-height: 5px; border: none; border-radius: 999px; background-image: none; }
            scale slider { min-width: 14px; min-height: 14px; margin: -5px; border: none; border-radius: 999px; background-image: none; box-shadow: none; }
            .ear-dark scale trough { background-color: #2E2E38; }
            .ear-dark scale highlight, .ear-dark scale slider { background-color: #F4F4F5; }
            .ear-light scale trough { background-color: #D5D7E0; }
            .ear-light scale highlight, .ear-light scale slider { background-color: #111114; }
            progressbar progress {
              background-color: #22C55E;
              border-color: #22C55E;
              min-height: 4px;
              border-radius: 999px;
            }
            .ear-dark separator {
              background-color: #282830;
              min-height: 1px;
            }
            .ear-light separator {
              background-color: #E2E2E8;
              min-height: 1px;
            }
            .ear-light checkbutton label,
            .ear-light radiobutton label {
              color: #18181B;
            }
            .ear-dark checkbutton label,
            .ear-dark radiobutton label {
              color: #F4F4F6;
            }
            .ear-flyout-credit {
              font-size: 10px;
              opacity: 0.72;
            }
            .ear-diag-view {
              font-size: 11px;
            }
            """;

        _cssProvider = LinuxGtkInterop.gtk_css_provider_new();
        if (LinuxGtkInterop.gtk_css_provider_load_from_data(_cssProvider, css, -1, out var err))
        {
            var screen = LinuxGtkInterop.gdk_screen_get_default();
            if (screen != IntPtr.Zero)
            {
                LinuxGtkInterop.gtk_style_context_add_provider_for_screen(
                    screen,
                    _cssProvider,
                    LinuxGtkInterop.GtkStyleProviderPriorityApplication);
            }
        }
        else if (err != IntPtr.Zero)
        {
            LinuxGtkInterop.g_error_free(err);
        }
    }

    private void OpenSettingsDialog()
    {
        if (_window == IntPtr.Zero || _smokeTestMode || _mockBtTestMode)
        {
            return;
        }

        LinuxSettingsDialog? dialog = null;
        dialog = new LinuxSettingsDialog(
            _window,
            _appEnv,
            _settings,
            _diagnostics,
            _trayService?.IsTrayHostAvailable ?? false,
            theme => ApplyTheme(theme, persist: false, pushToWeb: true),
            folderPath => TryStartDetached("xdg-open", [folderPath]),
            () =>
            {
                var rememberedJson = LinuxDesktopBridgeHelpers.SerializeRememberedDevices(_settings.RememberedDevices);
                EvaluateJavaScript($"window.__earRememberedDevices = {rememberedJson};");
                _connectionMonitor?.WakeNow();
            },
            () =>
            {
                if (dialog is not null)
                {
                    _activeSettingsDialogs.Remove(dialog);
                }
            });
        _activeSettingsDialogs.Add(dialog);
        dialog.Show();
    }

    private void ShowDiagnosticsInfo()
    {
        if (_window == IntPtr.Zero || _smokeTestMode || _mockBtTestMode)
        {
            return;
        }

        var adapterSummary = "Mock Bluetooth transport active";
        if (_blueZTransport is not null)
        {
            try
            {
                var adapters = Task.Run(() => _blueZTransport.GetAdaptersAsync())
                    .WaitAsync(TimeSpan.FromMilliseconds(900))
                    .GetAwaiter()
                    .GetResult();
                adapterSummary = adapters.Count == 0
                    ? "No BlueZ Bluetooth adapters detected (verify bluetooth.service & VM/hardware adapter)."
                    : string.Join(", ", adapters.Select(a => $"{a.Alias} [{a.Address}] ({(a.Powered ? "Powered" : "Off")})"));
            }
            catch
            {
                adapterSummary = "Unable to query BlueZ adapters (ensure bluetoothd is running).";
            }
        }

        var ver = LinuxDesktopBridgeHelpers.GetAppVersion();
        var recent = _diagnostics.Snapshot();
        var tail = string.Join("\n", recent.TakeLast(8).Select(e => $"[{e.Timestamp:HH:mm:ss}] {e.Direction} {e.PortId}: {e.Summary}"));
        var message = string.IsNullOrWhiteSpace(tail)
            ? $"Nothing Ear (PC) v{ver}\nDiagnostics log directory:\n{_appEnv.LogsDirectory}\n\nBlueZ Adapters: {adapterSummary}\n\nNo RFCOMM events recorded yet."
            : $"Nothing Ear (PC) v{ver}\nDiagnostics log directory:\n{_appEnv.LogsDirectory}\n\nBlueZ Adapters: {adapterSummary}\n\nRecent BlueZ / Serial events:\n{tail}";

        var dialog = LinuxGtkInterop.gtk_message_dialog_new(
            _window,
            LinuxGtkInterop.GtkDialogModal,
            LinuxGtkInterop.GtkMessageInfo,
            LinuxGtkInterop.GtkButtonsOk,
            "%s",
            message);
        LinuxGtkInterop.gtk_window_set_title(dialog, $"Nothing Ear (PC) v{ver} — Diagnostics");
        LinuxGtkInterop.gtk_dialog_run(dialog);
        LinuxGtkInterop.gtk_widget_destroy(dialog);
    }

    private void OpenBluetoothSettings()
    {
        string[][] candidates =
        [
            ["gnome-control-center", "bluetooth"],
            ["systemsettings", "kcm_bluetooth"],
            ["kcmshell6", "kcm_bluetooth"],
            ["kcmshell5", "kcm_bluetooth"],
            ["blueman-manager"],
            ["blueberry"],
            ["overskride"]
        ];

        foreach (var cmd in candidates)
        {
            if (TryStartDetached(cmd[0], cmd.Skip(1)))
            {
                return;
            }
        }

        if (_window != IntPtr.Zero && !_smokeTestMode && !_mockBtTestMode)
        {
            var dialog = LinuxGtkInterop.gtk_message_dialog_new(
                _window,
                LinuxGtkInterop.GtkDialogModal,
                LinuxGtkInterop.GtkMessageInfo,
                LinuxGtkInterop.GtkButtonsOk,
                "%s",
                "No graphical Bluetooth settings manager was found on PATH.\n\nPair via terminal with bluetoothctl:\n  sudo systemctl enable --now bluetooth\n  bluetoothctl power on\n  bluetoothctl scan on\n  bluetoothctl pair <MAC_ADDRESS>\n  bluetoothctl trust <MAC_ADDRESS>\n  bluetoothctl connect <MAC_ADDRESS>");
            LinuxGtkInterop.gtk_window_set_title(dialog, "Bluetooth Settings Not Found");
            LinuxGtkInterop.gtk_dialog_run(dialog);
            LinuxGtkInterop.gtk_widget_destroy(dialog);
        }
    }

    private static void OpenExternalUrl(string? url)
    {
        if (!LinuxDesktopBridgeHelpers.IsAllowedExternalUri(url, out var parsedUri) || parsedUri is null)
        {
            return;
        }

        TryStartDetached("xdg-open", [parsedUri.AbsoluteUri]);
    }

    private static bool TryStartDetached(string executable, IEnumerable<string> arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false
            };
            foreach (var arg in arguments)
            {
                startInfo.ArgumentList.Add(arg);
            }

            Process.Start(startInfo);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void AddCssClass(IntPtr widget, string className)
    {
        var context = LinuxGtkInterop.gtk_widget_get_style_context(widget);
        if (context != IntPtr.Zero)
        {
            LinuxGtkInterop.gtk_style_context_add_class(context, className);
        }
    }

    private TDelegate PinDelegate<TDelegate>(TDelegate del) where TDelegate : Delegate
    {
        _pinnedDelegates.Add(del);
        return del;
    }

    private void DisposeServicesSync()
    {
        _isShuttingDown = true;
        List<TaskCompletionSource> pending;
        lock (_idleLock)
        {
            pending = [.. _pendingIdleTcs];
            _pendingIdleTcs.Clear();
        }
        foreach (var tcs in pending)
        {
            tcs.TrySetResult();
        }

        _x11?.Dispose();
        _x11 = null;

        try
        {
            _flyoutWindow?.Destroy();

            if (_connectionMonitor is not null)
            {
                _connectionMonitor.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
                _connectionMonitor = null;
            }

            if (_trayService is not null)
            {
                _trayService.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
                _trayService = null;
            }

            if (_serialBridge is not null)
            {
                _serialBridge.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
                _serialBridge = null;
            }

            if (_transportDisposable is not null)
            {
                _transportDisposable.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
                _transportDisposable = null;
            }
        }
        catch
        {
            // Ignore shutdown timeout errors.
        }
    }

    private void CleanupNativeResources()
    {
        UnrefIfValid(ref _darkWindowPixbuf);
        UnrefIfValid(ref _lightWindowPixbuf);
        UnrefIfValid(ref _darkHeaderPixbuf);
        UnrefIfValid(ref _lightHeaderPixbuf);
        UnrefIfValid(ref _darkFlyoutPixbuf);
        UnrefIfValid(ref _lightFlyoutPixbuf);
        UnrefIfValid(ref _cssProvider);
        UnrefIfValid(ref _webContext);
    }

    private static void UnrefIfValid(ref IntPtr ptr)
    {
        if (ptr != IntPtr.Zero)
        {
            LinuxGtkInterop.g_object_unref(ptr);
            ptr = IntPtr.Zero;
        }
    }

    private sealed class WebKitBridgeMessenger : IWebBridgeMessenger
    {
        private readonly LinuxMainWindow _owner;

        public WebKitBridgeMessenger(LinuxMainWindow owner)
        {
            _owner = owner;
        }

        public void PostJson(string json)
        {
            _owner.MarshalToGtk(() => _owner.PostRawJsonToWeb(json));
        }
    }

    private sealed class AutoSelectFirstDevicePicker : IDevicePicker
    {
        public Task<BluetoothDeviceChoice?> PickDeviceAsync(
            IReadOnlyList<BluetoothDeviceChoice> availableDevices,
            Func<Task<IReadOnlyList<BluetoothDeviceChoice>>> refreshAsync,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(availableDevices.FirstOrDefault());
        }
    }
}
