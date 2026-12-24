using System.Diagnostics;
using System.Text;
using System.Text.Json;
using EarPC.Bluetooth;
using EarPC.Linux.Core;
using static EarPC.Bluetooth.UiText;

namespace EarPC.Mac.App;

/// <summary>Windows, menus, menu bar panel and the web pages of the macOS app.</summary>
internal sealed class MacApp(AppEnvironment environment, bool mock, bool startHidden, bool smokeTest)
    : ICompanionHost, IDevicePicker, IWebBridgeMessenger
{
    private const string Origin = LinuxVirtualAssetRouter.CustomOrigin;
    private const double HeaderHeight = 44;

    private readonly LinuxVirtualAssetRouter _assets = new(platform: "Mac");
    private readonly ProtocolDiagnosticsLog _log = new();
    private readonly LowBatteryMonitor _lowBattery = new();
    private readonly string _version = LinuxDesktopBridgeHelpers.GetAppVersion();
    private readonly Dictionary<string, (nint Window, nint WebView)> _companions = [];
    private AppSettings _settings = new();
    private HeadphoneAutomation _automation = null!;
    private CompanionPage _companionPage = null!;
    private SerialBridgeHost _bridge = null!;
    private RememberedConnectionMonitor? _monitor;
    private VolumeService _volume = null!;
    private CaseBatteryMemory _caseBattery = null!;
    private readonly ShortDropMemory _shortDrop = new();

    private nint _application, _window, _webView, _header, _leftBar, _rightBar, _statusItem, _popover, _panelWebView, _statusMenu;
    private nint _versionButton, _homeButton, _themeButton, _contextLabel, _batteryLabel;
    private bool _onHomePage = true, _quitting, _lastLight, _windowReady, _updateOffered, _bluetoothReady;
    private string? _connectionError, _activeAddress;
    private DateTime _nextUpdateCheck = DateTime.UtcNow.AddSeconds(5);
    private WindowBounds? _bounds;

    public int Run()
    {
        environment.EnsureDirectoriesExist();
        _log.AttachLogDirectory(environment.LogsDirectory);
        MainThread.Failed += ex => _log.Record("ERR", "app", ex.ToString());
        _settings = AppSettingsStore.Load(environment);
        UiText.Initialize(smokeTest ? "en" : _settings.Language);
        AppSettings.SystemUsesLightTheme = MacDesktop.UsesLightTheme;
        _automation = new HeadphoneAutomation(
            _settings, SendCommandAsync, (text, _) => MacDesktop.Notify("Nothing Ear (PC)", text),
            SaveSettings, (source, text) => _log.Record("SYS", source, text));
        _automation.WorkingConnectionLost += () => _monitor?.RetryAtOnce();
        _companionPage = new CompanionPage(environment, _settings, _log, _automation, _version, this);
        _caseBattery = new CaseBatteryMemory(_settings, SaveSettings);
        _volume = new VolumeService(new MacVolumeControl(), () => _activeAddress ?? _settings.LastDeviceAddress,
            state => MainThread.Post(() =>
            {
                if (_panelWebView != 0)
                {
                    _companionPage.ShowVolume(state);
                }
            }),
            message => _log.Record("ERR", "volume", message));

        _bridge = new SerialBridgeHost(mock ? new MockNothingBluetoothTransport() : new MacBluetoothTransport(), this, this, _log);
        _bridge.DeviceAuthorized += choice => MainThread.Post(() =>
        {
            _connectionError = null;
            _activeAddress = choice.BluetoothAddress;
            _monitor?.NotifyDeviceAuthorized(choice.BluetoothAddress);
            _settings.LastDeviceName = choice.DeviceName;
            _settings.LastDeviceAddress = choice.BluetoothAddress;
            SaveSettings();
        });
        _bridge.ErrorOccurred += error => MainThread.Post(() =>
        {
            _connectionError = error;
            if (_onHomePage)
            {
                Evaluate(_webView, $"window.showHostConnectionError?.({JsonSerializer.Serialize(error)});");
            }
        });

        _application = ObjC.Send(ObjC.Class("NSApplication"), "sharedApplication");
        MacDelegate.Create(this);
        ObjC.Send(_application, "setDelegate:", MacDelegate.Instance);
        // Without this macOS puts the hidden app to sleep and the menu bar shows old values.
        ObjC.Retain(ObjC.Send(ObjC.Send(ObjC.Class("NSProcessInfo"), "processInfo"), "beginActivityWithOptions:reason:",
            0x00FFFFFF & ~(1 << 20), ObjC.Str("Watches the headphones")));
        _lastLight = _settings.IsLightTheme;
        BuildMenu();
        BuildWindow();
        ApplyTheme(null, save: false);
        ObjC.Send(_webView, "loadRequest:", ObjC.Send(ObjC.Class("NSURLRequest"), "requestWithURL:", ObjC.Url($"{Origin}/index.html")));
        if (!smokeTest)
        {
            BuildStatusItem();
            try { MacDesktop.SetStartAtLogin(_settings.StartWithWindows); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Record("ERR", "login-item", ex.Message); }
            MacHotkeys.ActionRequested += action => _ = RunShortcutAsync(action);
            ApplyShortcuts();
            _monitor = new RememberedConnectionMonitor(
                _bridge, () => _settings, () => _onHomePage && !_quitting && _bluetoothReady, OpenRememberedAsync,
                status => MainThread.Post(() => Evaluate(_webView, $"window.earRememberedStatus?.({JsonSerializer.Serialize(status)});")),
                () => _onHomePage && !_quitting && _bluetoothReady);
            _monitor.Start();
        }
        else
        {
            _ = Task.Delay(30000).ContinueWith(_ =>
            {
                Console.Error.WriteLine("[EarPC macOS] Smoke test timed out.");
                Environment.Exit(1);
            }, TaskScheduler.Default);
        }

        nint timer = ObjC.Timer(1, MacDelegate.Instance, "tick:");
        nint loop = ObjC.Send(ObjC.Class("NSRunLoop"), "mainRunLoop");
        ObjC.Send(loop, "addTimer:forMode:", timer, ObjC.Str("kCFRunLoopCommonModes"));

        if (startHidden)
        {
            ObjC.Send(_application, "setActivationPolicy:", 1);
        }
        else
        {
            ShowMainWindow();
        }
        ObjC.Send(_application, "run");
        return 0;
    }

    // ---- Building the windows ----

    private void BuildMenu()
    {
        nint bar = ObjC.New("NSMenu");
        nint Menu(string title)
        {
            nint item = ObjC.New("NSMenuItem");
            nint menu = ObjC.Send(ObjC.Alloc("NSMenu"), "initWithTitle:", title);
            ObjC.Send(item, "setSubmenu:", menu);
            ObjC.Send(bar, "addItem:", item);
            return menu;
        }

        nint app = Menu("Nothing Ear (PC)");
        AddItem(app, T("Open the trelowney edition on GitHub"), "", OpenProject);
        AddItem(app, T("Check for updates"), "", () => _ = CheckForUpdatesAsync(true));
        AddSeparator(app);
        AddItem(app, T("Settings"), ",", () => OpenCompanion("settings"));
        AddItem(app, T("Bluetooth Settings"), "", MacDesktop.OpenBluetoothSettings);
        AddSeparator(app);
        AddItem(app, T("Quit"), "q", Quit);

        // Copy and paste work in web pages only through these menu items.
        nint edit = Menu(T("Edit"));
        foreach (var (title, selector, key) in new[]
                 {
                     ("Undo", "undo:", "z"), ("Cut", "cut:", "x"), ("Copy", "copy:", "c"), ("Paste", "paste:", "v"), ("Select All", "selectAll:", "a")
                 })
        {
            ObjC.Send(edit, "addItemWithTitle:action:keyEquivalent:", ObjC.Str(T(title)), ObjC.Sel(selector), ObjC.Str(key));
        }

        nint view = Menu(T("View"));
        AddItem(view, T("Home"), "1", GoHome);
        AddItem(view, T("Profiles"), "2", () => OpenCompanion("profiles"));
        AddItem(view, T("Reload"), "r", () => ObjC.Send(_webView, "reload"));

        nint window = Menu(T("Window"));
        ObjC.Send(window, "addItemWithTitle:action:keyEquivalent:", ObjC.Str(T("Close")), ObjC.Sel("performClose:"), ObjC.Str("w"));
        ObjC.Send(window, "addItemWithTitle:action:keyEquivalent:", ObjC.Str(T("Minimize")), ObjC.Sel("performMiniaturize:"), ObjC.Str("m"));
        ObjC.Send(_application, "setMainMenu:", bar);
        ObjC.Send(_application, "setWindowsMenu:", window);
    }

    private static void AddItem(nint menu, string title, string key, Action action) =>
        MacDelegate.OnClick(ObjC.Send(menu, "addItemWithTitle:action:keyEquivalent:", ObjC.Str(title), 0, ObjC.Str(key)), action);

    private static void AddSeparator(nint menu) =>
        ObjC.Send(menu, "addItem:", ObjC.Send(ObjC.Class("NSMenuItem"), "separatorItem"));

    private static nint CreateWindow(string title, double width, double height, double minWidth, double minHeight)
    {
        nint window = ObjC.Send(ObjC.Alloc("NSWindow"), "initWithContentRect:styleMask:backing:defer:", new Rect(0, 0, width, height), 15, 2, 0);
        ObjC.Send(window, "setReleasedWhenClosed:", 0);
        ObjC.Send(window, "setTitle:", title);
        ObjC.Send(window, "setContentMinSize:", new Size(minWidth, minHeight));
        ObjC.Send(window, "center");
        ObjC.Send(window, "setDelegate:", MacDelegate.Instance);
        return window;
    }

    private void BuildWindow()
    {
        _window = CreateWindow("Nothing Ear (PC)", 1060, 780 + HeaderHeight, 900, 560);
        RestoreBounds();
        nint content = ObjC.Send(_window, "contentView");
        Size size = new(ObjC.GetRect(content, "frame").Width, ObjC.GetRect(content, "frame").Height);

        _webView = CreateWebView(new Rect(0, 0, size.Width, size.Height - HeaderHeight), BuildMainScript());
        ObjC.Send(_webView, "setAutoresizingMask:", 2 | 16);
        ObjC.Send(content, "addSubview:", _webView);

        _header = ObjC.Send(ObjC.Alloc("NSView"), "initWithFrame:", new Rect(0, size.Height - HeaderHeight, size.Width, HeaderHeight));
        ObjC.Send(_header, "setAutoresizingMask:", 2 | 8);
        ObjC.Send(content, "addSubview:", _header);

        nint edition = Button("trelowney", T("Open the trelowney edition on GitHub"), OpenProject);
        ObjC.Send(edition, "setContentTintColor:", ObjC.Send(ObjC.Class("NSColor"), "systemRedColor"));
        _versionButton = Button($"v{_version}", T("Check for updates"), () => _ = CheckForUpdatesAsync(true));
        _contextLabel = Label(T("Connection Hub"));
        _batteryLabel = Label("");
        ObjC.Send(_batteryLabel, "setHidden:", 1);
        _leftBar = Bar(1, edition, _versionButton, _contextLabel, _batteryLabel);
        if (environment.IsPortable)
        {
            ObjC.Send(_leftBar, "insertArrangedSubview:atIndex:", Label(T("PORTABLE")), 1);
        }

        _homeButton = Button(T("Home"), T("Return to Connection Hub"), GoHome);
        _themeButton = Button(T("Light"), T("Toggle Light / Dark theme"), ToggleTheme);
        _rightBar = Bar(3,
            _homeButton, Button("Bluetooth", T("Bluetooth Settings"), MacDesktop.OpenBluetoothSettings), _themeButton,
            Button(T("Profiles"), T("Program profiles, saved EQ and keyboard shortcuts"), () => OpenCompanion("profiles")),
            Button(T("Settings"), T("Settings & Diagnostics"), () => OpenCompanion("settings")));
        LayoutHeader();
        _windowReady = true;
    }

    private static nint Button(string title, string hint, Action action)
    {
        nint button = ObjC.Send(ObjC.Class("NSButton"), "buttonWithTitle:target:action:", ObjC.Str(title), 0, 0);
        ObjC.Send(button, "setToolTip:", hint);
        MacDelegate.OnClick(button, action);
        return button;
    }

    private static nint Label(string text)
    {
        nint label = ObjC.Send(ObjC.Class("NSTextField"), "labelWithString:", text);
        ObjC.Send(label, "setTextColor:", ObjC.Send(ObjC.Class("NSColor"), "secondaryLabelColor"));
        return label;
    }

    private nint Bar(nint gravityMask, params nint[] views)
    {
        nint bar = ObjC.New("NSStackView");
        ObjC.SendDouble(bar, "setSpacing:", 8);
        foreach (nint view in views)
        {
            ObjC.Send(bar, "addArrangedSubview:", view);
        }
        // The left bar keeps its distance to the left edge and the right one to the right edge.
        ObjC.Send(bar, "setAutoresizingMask:", gravityMask == 1 ? 4 : 1);
        ObjC.Send(bar, "setTranslatesAutoresizingMaskIntoConstraints:", 1);
        ObjC.Send(_header, "addSubview:", bar);
        return bar;
    }

    /// <summary>Call after a text in the header changed.</summary>
    private void LayoutHeader()
    {
        double width = ObjC.GetRect(_header, "frame").Width;
        Size left = ObjC.GetSize(_leftBar, "fittingSize"), right = ObjC.GetSize(_rightBar, "fittingSize");
        ObjC.Send(_leftBar, "setFrame:", new Rect(14, (HeaderHeight - left.Height) / 2, left.Width, left.Height));
        ObjC.Send(_rightBar, "setFrame:", new Rect(width - right.Width - 14, (HeaderHeight - right.Height) / 2, right.Width, right.Height));
    }

    private static void SetText(nint label, string text) => ObjC.Send(label, "setStringValue:", text);

    private nint CreateWebView(Rect frame, string startScript)
    {
        nint configuration = ObjC.New("WKWebViewConfiguration");
        ObjC.Send(configuration, "setURLSchemeHandler:forURLScheme:", MacDelegate.Instance, ObjC.Str(LinuxVirtualAssetRouter.CustomScheme));
        nint preferences = ObjC.Send(configuration, "preferences");
        // Keep the pages running while their window is hidden: they talk to the headphones.
        if (ObjC.RespondsTo(preferences, "setInactiveSchedulingPolicy:"))
        {
            ObjC.Send(preferences, "setInactiveSchedulingPolicy:", 2);
        }
        foreach (string selector in new[] { "_setHiddenPageDOMTimerThrottlingEnabled:", "_setPageVisibilityBasedProcessSuppressionEnabled:" })
        {
            if (ObjC.RespondsTo(preferences, selector))
            {
                ObjC.Send(preferences, selector, 0);
            }
        }
        nint content = ObjC.Send(configuration, "userContentController");
        ObjC.Send(content, "addScriptMessageHandler:name:", MacDelegate.Instance, ObjC.Str("earHost"));
        nint script = ObjC.Send(ObjC.Alloc("WKUserScript"), "initWithSource:injectionTime:forMainFrameOnly:", ObjC.Str(startScript), 0, 0);
        ObjC.Send(content, "addUserScript:", script);
        nint webView = ObjC.Send(ObjC.Alloc("WKWebView"), "initWithFrame:configuration:", frame, configuration);
        ObjC.Send(webView, "setNavigationDelegate:", MacDelegate.Instance);
        ObjC.Send(webView, "setUIDelegate:", MacDelegate.Instance);
        ObjC.Release(script);
        ObjC.Release(configuration);
        return webView;
    }

    private string ReadAsset(string name) =>
        _assets.TryGetEmbeddedResource($"desktop-ui/{name}", out var bytes) ? Encoding.UTF8.GetString(bytes) : "";

    private string BuildMainScript()
    {
        string script = LinuxDesktopBridgeHelpers.BuildStartupBootstrapScript(
            ReadAsset("linux-bridge-shim.js"), ThemeName, _settings.RememberedDevices, ReadAsset("serial-polyfill.js"), _version, "macos");
        return UiText.Strings.Count == 0
            ? script
            : $"{script}\nwindow.__earStrings = {JsonSerializer.Serialize(UiText.Strings)};\n{ReadAsset("ear-i18n.js")}";
    }

    // ---- Menu bar ----

    private void BuildStatusItem()
    {
        _statusItem = ObjC.Retain(ObjC.SendDouble(ObjC.Send(ObjC.Class("NSStatusBar"), "systemStatusBar"), "statusItemWithLength:", -1));
        nint button = ObjC.Send(_statusItem, "button");
        nint image = 0;
        foreach (string symbol in new[] { "earbuds", "headphones" })
        {
            if (image == 0)
            {
                image = ObjC.Send(ObjC.Class("NSImage"), "imageWithSystemSymbolName:accessibilityDescription:", ObjC.Str(symbol), ObjC.Str("Nothing Ear (PC)"));
            }
        }
        if (image != 0)
        {
            ObjC.Send(button, "setImage:", image);
        }
        else
        {
            ObjC.Send(button, "setTitle:", "ear");
        }
        ObjC.Send(button, "sendActionOn:", (1 << 2) | (1 << 4));
        MacDelegate.OnClick(button, () =>
        {
            nint e = ObjC.Send(_application, "currentEvent");
            bool menu = e != 0 && (ObjC.Send(e, "type") == 4 || (ObjC.Send(e, "modifierFlags") & (1 << 18)) != 0);
            if (menu)
            {
                ObjC.Send(_statusMenu, "popUpMenuPositioningItem:atLocation:inView:", 0, new Point(0, 28), button);
            }
            else
            {
                TogglePanel();
            }
        });

        _statusMenu = ObjC.New("NSMenu");
        AddItem(_statusMenu, T("Open App"), "", ShowMainWindow);
        AddItem(_statusMenu, T("Settings"), "", () => OpenCompanion("settings"));
        AddItem(_statusMenu, T("Bluetooth Settings"), "", MacDesktop.OpenBluetoothSettings);
        AddSeparator(_statusMenu);
        AddItem(_statusMenu, T("Quit"), "", Quit);
        UpdateStatusItem(T("Disconnected"));
    }

    private void UpdateStatusItem(string text)
    {
        if (_statusItem != 0)
        {
            ObjC.Send(ObjC.Send(_statusItem, "button"), "setToolTip:", $"Nothing Ear (PC): {text}");
        }
    }

    private void TogglePanel()
    {
        if (_statusItem == 0)
        {
            return;
        }
        if (_popover == 0)
        {
            _panelWebView = CreateWebView(new Rect(0, 0, 380, 540), CompanionScript());
            Load(_panelWebView, "panel");
            nint controller = ObjC.New("NSViewController");
            ObjC.Send(controller, "setView:", _panelWebView);
            _popover = ObjC.New("NSPopover");
            ObjC.Send(_popover, "setContentSize:", new Size(380, 540));
            ObjC.Send(_popover, "setBehavior:", 1);
            ObjC.Send(_popover, "setContentViewController:", controller);
        }
        if (ObjC.Is(_popover, "isShown"))
        {
            ObjC.Send(_popover, "performClose:", 0);
            return;
        }
        nint button = ObjC.Send(_statusItem, "button");
        ObjC.Send(_popover, "setAppearance:", Appearance());
        ObjC.Send(_popover, "showRelativeToRect:ofView:preferredEdge:", ObjC.GetRect(button, "bounds"), button, 1);
        ObjC.Send(_application, "activateIgnoringOtherApps:", 1);
        _companionPage.Load("panel");
        _volume.Refresh();
    }

    // ---- Companion windows ----

    private string CompanionScript() => CompanionPage.BuildBootstrapScript(ReadAsset("linux-bridge-shim.js"), _settings.IsLightTheme);

    private static void Load(nint webView, string view) =>
        ObjC.Send(webView, "loadRequest:", ObjC.Send(ObjC.Class("NSURLRequest"), "requestWithURL:", ObjC.Url($"{Origin}/companion.html#{view}")));

    private void OpenCompanion(string view)
    {
        if (!_companions.TryGetValue(view, out var open))
        {
            nint window = CreateWindow(T(view == "settings" ? "Settings & Diagnostics" : "Profiles & Shortcuts"), 860, 640, 760, 520);
            nint webView = CreateWebView(new Rect(0, 0, 860, 640), CompanionScript());
            ObjC.Send(window, "setContentView:", webView);
            open = _companions[view] = (window, webView);
            Load(webView, view);
            if (view == "profiles")
            {
                // Release the shortcuts so they can be typed into the editor.
                MacHotkeys.Set(false, _settings.Hotkeys);
            }
        }
        ObjC.Send(_application, "setActivationPolicy:", 0);
        ObjC.Send(open.Window, "makeKeyAndOrderFront:", 0);
        ObjC.Send(_application, "activateIgnoringOtherApps:", 1);
    }

    private void CloseCompanion(string view)
    {
        if (!_companions.Remove(view, out var open))
        {
            return;
        }
        ObjC.Send(open.Window, "orderOut:", 0);
        nint content = ObjC.Send(ObjC.Send(open.WebView, "configuration"), "userContentController");
        ObjC.Send(content, "removeScriptMessageHandlerForName:", "earHost");
        ObjC.Send(open.Window, "setDelegate:", 0);
        ObjC.Send(open.Window, "autorelease");
        ObjC.Send(open.WebView, "autorelease");
        if (view == "profiles")
        {
            ApplyShortcuts();
        }
        if (view == "settings")
        {
            // Undo a theme that was only being tried out.
            _settings.Theme = AppSettingsStore.Load(environment).Theme;
            ApplyTheme(null, save: false);
        }
        HideDockIconIfUnused();
    }

    // ---- Window handling ----

    public void ShowMainWindow()
    {
        ObjC.Send(_application, "setActivationPolicy:", 0);
        ObjC.Send(_window, "makeKeyAndOrderFront:", 0);
        ObjC.Send(_application, "activateIgnoringOtherApps:", 1);
    }

    public void CloseWindow(nint window)
    {
        if (window == _window)
        {
            SaveBounds();
            if (!_settings.CloseToTray)
            {
                Quit();
                return;
            }
            ObjC.Send(_window, "orderOut:", 0);
            HideDockIconIfUnused();
            return;
        }
        if (_companions.FirstOrDefault(c => c.Value.Window == window).Key is { } view)
        {
            CloseCompanion(view);
        }
    }

    private void HideDockIconIfUnused()
    {
        if (!ObjC.Is(_window, "isVisible") && !ObjC.Is(_window, "isMiniaturized") && _companions.Count == 0)
        {
            ObjC.Send(_application, "setActivationPolicy:", 1);
        }
    }

    public void WindowChanged(nint window)
    {
        // Full screen has its own size, which is not the one to come back to.
        if (window == _window && _windowReady && ObjC.Is(_window, "isVisible") && (ObjC.Send(_window, "styleMask") & (1 << 14)) == 0)
        {
            _bounds = ToBounds(ObjC.GetRect(_window, "frame"));
        }
    }

    // macOS counts from the bottom of the main screen, the settings from its top.
    private static double MainScreenHeight =>
        ObjC.Items(ObjC.Send(ObjC.Class("NSScreen"), "screens")).Select(s => ObjC.GetRect(s, "frame").Height).FirstOrDefault();

    private static WindowBounds ToBounds(Rect r) =>
        new((int)r.X, (int)(MainScreenHeight - r.Y - r.Height), (int)r.Width, (int)r.Height);

    private void RestoreBounds()
    {
        if (_settings.MainWindowBounds is not { Width: > 0, Height: > 0 } saved)
        {
            return;
        }
        var areas = ObjC.Items(ObjC.Send(ObjC.Class("NSScreen"), "screens")).Select(s => ToBounds(ObjC.GetRect(s, "visibleFrame"))).ToList();
        if (areas.Count > 0)
        {
            WindowBounds b = saved.FitTo(areas, areas[0]);
            _bounds = b;
            ObjC.Send(_window, "setFrame:display:", new Rect(b.Left, MainScreenHeight - b.Top - b.Height, b.Width, b.Height), 0);
        }
    }

    private void SaveBounds()
    {
        if (_bounds is not null && _bounds != _settings.MainWindowBounds)
        {
            _settings.MainWindowBounds = _bounds;
            SaveSettings();
        }
    }

    private void GoHome()
    {
        _monitor?.NotifyDeviceDisconnectedManually(_activeAddress);
        _shortDrop.Forget();
        ObjC.Send(_webView, "loadRequest:", ObjC.Send(ObjC.Class("NSURLRequest"), "requestWithURL:", ObjC.Url($"{Origin}/index.html")));
    }

    public async void Quit()
    {
        if (_quitting)
        {
            return;
        }
        _quitting = true;
        SaveBounds();
        try
        {
            // Hand back settings changed by a program profile before the connection closes.
            if (await _automation.RestoreBeforeExitAsync())
            {
                await Task.Delay(700);
            }
            await _bridge.CloseAllOpenPortsAsync();
        }
        catch (Exception ex)
        {
            _log.Record("ERR", "quit", ex.Message);
        }
        Environment.Exit(0);
    }

    // ---- Every second ----

    public void OnEverySecond()
    {
        if (_quitting)
        {
            return;
        }
        if (_settings.IsLightTheme != _lastLight)
        {
            ApplyTheme(null, save: false);
        }
        if (smokeTest)
        {
            return;
        }
        _ = _automation.FollowProgramsAsync(MacDesktop.ActiveProgram(), MacDesktop.RunningPrograms);
        _ = _automation.WatchPersonalSoundAsync();
        if (_shortDrop.HasExpired(DateTimeOffset.UtcNow))
        {
            SetState(FlyoutState.Disconnected);
        }
        if (_popover != 0 && ObjC.Is(_popover, "isShown"))
        {
            _volume.Refresh();
        }
        if (_settings.CheckForUpdates && !_updateOffered && DateTime.UtcNow >= _nextUpdateCheck)
        {
            _nextUpdateCheck = DateTime.UtcNow.AddHours(24);
            _ = CheckForUpdatesAsync(false);
        }
    }

    // ---- Theme ----

    private string ThemeName => _settings.IsLightTheme ? "light" : "dark";

    private nint Appearance() => ObjC.Send(ObjC.Class("NSAppearance"), "appearanceNamed:",
        _settings.IsLightTheme ? "NSAppearanceNameAqua" : "NSAppearanceNameDarkAqua");

    private void ToggleTheme() => ApplyTheme(_settings.IsLightTheme ? "dark" : "light", save: true);

    /// <summary>Applies "system", "dark" or "light"; null applies the current setting again.</summary>
    private void ApplyTheme(string? theme, bool save)
    {
        if (theme is not null)
        {
            _settings.Theme = theme.ToLowerInvariant() is "light" or "dark" ? theme.ToLowerInvariant() : "system";
        }
        if (save)
        {
            SaveSettings();
        }
        _lastLight = _settings.IsLightTheme;
        ObjC.Send(_application, "setAppearance:", Appearance());
        ObjC.Send(_themeButton, "setTitle:", T(_settings.IsLightTheme ? "Dark" : "Light"));
        LayoutHeader();
        string script = LinuxDesktopBridgeHelpers.BuildApplyThemeScript(ThemeName);
        foreach (nint view in _companions.Values.Select(c => c.WebView).Append(_webView).Append(_panelWebView))
        {
            Evaluate(view, script);
        }
    }

    // ---- Web pages ----

    private static void Evaluate(nint webView, string script)
    {
        if (webView != 0)
        {
            ObjC.Send(webView, "evaluateJavaScript:completionHandler:", ObjC.Str(script), 0);
        }
    }

    /// <summary>Answers a request of a page from the files inside the app.</summary>
    public void Serve(nint task)
    {
        nint url = ObjC.Send(ObjC.Send(task, "request"), "URL");
        bool found = _assets.TryResolve(ObjC.Text(ObjC.Send(url, "absoluteString")) ?? "", out var asset);
        byte[] content = found ? asset.Content : [];
        nint headers = ObjC.New("NSMutableDictionary");
        ObjC.Send(headers, "setObject:forKey:", ObjC.Str(found ? asset.ContentType : "text/plain"), ObjC.Str("Content-Type"));
        ObjC.Send(headers, "setObject:forKey:", ObjC.Str(content.Length.ToString()), ObjC.Str("Content-Length"));
        nint response = ObjC.Send(ObjC.Alloc("NSHTTPURLResponse"), "initWithURL:statusCode:HTTPVersion:headerFields:",
            url, found ? 200 : 404, ObjC.Str("HTTP/1.1"), headers);
        ObjC.Send(task, "didReceiveResponse:", response);
        ObjC.Send(task, "didReceiveData:", ObjC.Data(content));
        ObjC.Send(task, "didFinish");
        ObjC.Release(response);
        ObjC.Release(headers);
    }

    public bool AllowNavigation(nint webView, string url)
    {
        if (!url.StartsWith(Origin, StringComparison.OrdinalIgnoreCase))
        {
            if (url != "about:blank")
            {
                OpenLink(url);
            }
            return false;
        }
        if (webView == _webView && _bridge.HasOpenPorts)
        {
            _ = _bridge.CloseAllOpenPortsAsync();
        }
        return true;
    }

    public void OpenLink(string? url)
    {
        if (LinuxDesktopBridgeHelpers.IsAllowedExternalUri(url, out var uri) && uri is not null)
        {
            MacDesktop.Open(uri.AbsoluteUri);
        }
    }

    private static void OpenProject() => MacDesktop.Open(UpdateChecker.RepositoryUrl);

    public void PageLoaded(nint webView)
    {
        Evaluate(webView, LinuxDesktopBridgeHelpers.BuildApplyThemeScript(ThemeName));
        if (webView != _webView)
        {
            return;
        }
        string address = ObjC.Text(ObjC.Send(ObjC.Send(_webView, "URL"), "absoluteString")) ?? "";
        _onHomePage = address.Contains("index.html", StringComparison.OrdinalIgnoreCase);
        ObjC.Send(_homeButton, "setHidden:", _onHomePage ? 1 : 0);
        if (_onHomePage)
        {
            // The start script still has the list from when the app started.
            Evaluate(_webView, $"window.__earRememberedDevices = {LinuxDesktopBridgeHelpers.SerializeRememberedDevices(_settings.RememberedDevices)};");
            SetState(FlyoutState.Disconnected);
            SetText(_contextLabel, T("Connection Hub"));
            ObjC.Send(_batteryLabel, "setHidden:", 1);
            UpdateStatusItem(T("Disconnected"));
            if (_connectionError is { } error)
            {
                _connectionError = null;
                Evaluate(_webView, $"window.showHostConnectionError?.({JsonSerializer.Serialize(error)});");
            }
            // Looking for headphones earlier would ask for the Bluetooth permission over an empty window.
            _bluetoothReady = true;
        }
        LayoutHeader();
        if (smokeTest)
        {
            Evaluate(_webView, """
                setTimeout(async () => {
                  let route = false;
                  try { route = (await fetch('/MainControl_twos')).ok; } catch { }
                  window.chrome.webview.postMessage({
                    type: 'smokeCheck', route, bridge: !!window.earDesktop, serial: 'serial' in navigator,
                    button: !!document.querySelector('#scan_button-c'), devices: document.querySelectorAll('[data-device-card]').length
                  });
                }, 300);
                """);
        }
    }

    private void SetState(FlyoutState state)
    {
        state = _caseBattery.Update(state, _activeAddress ?? _settings.LastDeviceAddress, DateTimeOffset.UtcNow);
        Evaluate(_webView, CaseBatteryMemory.PageScript(state));
        state = _shortDrop.Update(state, DateTimeOffset.UtcNow);
        _automation.UpdateState(state);
        if (_panelWebView != 0)
        {
            _companionPage.Load("panel");
        }
        if (_settings.LowBatteryAlertsEnabled)
        {
            foreach (var alert in _lowBattery.Evaluate(state, _settings.LowBatteryThreshold))
            {
                MacDesktop.Notify(
                    LocalizationService.Get("low_battery_title", _settings.Language, alert.DeviceName),
                    LocalizationService.Get("low_battery_body", _settings.Language, T(alert.Component), alert.Percent));
            }
        }
    }

    public async void OnWebMessage(string json)
    {
        try
        {
            // Called in the order the page sent them, which matters for commands and state reports.
            if (json.Length > 0 && !await _bridge.HandleWebMessageAsync(json))
            {
                using var message = JsonDocument.Parse(json);
                HandlePageMessage(message.RootElement);
            }
        }
        catch (Exception ex)
        {
            _log.Record("ERR", "web", ex.Message);
        }
    }

    private void HandlePageMessage(JsonElement m)
    {
        string Text(string name) => m.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
        switch (Text("type"))
        {
            case "companion":
                _companionPage.Handle(m);
                break;
            case "smokeCheck":
                Console.WriteLine($"[EarPC macOS] {m.GetRawText()}");
                bool ok = new[] { "route", "bridge", "serial", "button" }.All(n => m.GetProperty(n).GetBoolean()) && m.GetProperty("devices").GetInt32() > 0;
                Environment.Exit(ok ? 0 : 1);
                break;
            case "setTheme" or "themeChanged":
                ApplyTheme(Text("theme"), save: true);
                break;
            case "openBluetoothSettings":
                MacDesktop.OpenBluetoothSettings();
                break;
            case "openDiagnostics" or "openSettings":
                OpenCompanion("settings");
                break;
            case "openExternalUrl":
                OpenLink(Text("url"));
                break;
            case "showMainWindow":
                ShowMainWindow();
                break;
            case "webDiagnostic":
                _log.Record(Text("level") == "error" ? "WEB-ERR" : "WEB", Text("source"), Text("message"));
                break;
            case "deviceRecognized":
                RememberDevice(Text("bluetoothAddress"), Text("deviceName"), Text("sku"), Text("modelBase"), Text("modelJson"));
                break;
            case "contextChanged" when Text("label").Length > 0:
                SetText(_contextLabel, Text("label"));
                LayoutHeader();
                break;
            case "deviceStatus":
                string battery = Text("batterySummary"), model = Text("model");
                SetText(_batteryLabel, battery);
                ObjC.Send(_batteryLabel, "setHidden:", battery.Length == 0 ? 1 : 0);
                LayoutHeader();
                UpdateStatusItem(model.Length == 0 ? T("Connected") : battery.Length == 0 ? model : $"{model} · {battery}");
                break;
            case "flyoutState":
                if (m.GetProperty("state").Deserialize<FlyoutState>() is { } state)
                {
                    SetState(state);
                }
                break;
            case "personalSound":
                // macOS has no LDAC, which is what blocks this profile elsewhere.
                _automation.PersonalSoundReported(Text("source") == "user", m.GetProperty("enabled").GetBoolean(), ldac: false);
                break;
            case "connectRemembered":
                _ = ConnectRememberedAsync(Text("bluetoothAddress"));
                break;
        }
    }

    // ---- Headphones ----

    private void RememberDevice(string address, string name, string sku, string modelBase, string modelJson)
    {
        if (smokeTest || sku.Length == 0 || modelJson.Length == 0)
        {
            return;
        }
        _settings.UpsertRememberedDevice(
            address.Length > 0 ? address : _activeAddress ?? _settings.LastDeviceAddress ?? "",
            name.Length > 0 ? name : _settings.LastDeviceName ?? "", sku, modelBase, modelJson);
        SaveSettings();
        Evaluate(_webView, $"window.__earRememberedDevices = {LinuxDesktopBridgeHelpers.SerializeRememberedDevices(_settings.RememberedDevices)};");
    }

    private Task OpenRememberedAsync(BluetoothDeviceChoice choice, RememberedBluetoothDevice remembered) => MainThread.Invoke(() =>
    {
        if (!_quitting && _onHomePage && !_bridge.HasOpenPorts)
        {
            _bridge.AuthorizeDeviceChoice(choice);
            string info = JsonSerializer.Serialize(new
            {
                bluetoothAddress = choice.BluetoothAddress,
                deviceName = string.IsNullOrWhiteSpace(choice.DeviceName) ? remembered.DeviceName : choice.DeviceName,
                sku = remembered.Sku,
                modelJson = remembered.ModelJson
            });
            Evaluate(_webView, $"window.earDesktopAutoConnect?.({info});");
        }
        return 0;
    });

    private async Task ConnectRememberedAsync(string address)
    {
        try
        {
            if (_settings.FindRememberedDevice(address) is { } remembered &&
                await _bridge.FindConnectedDeviceChoiceAsync(remembered.BluetoothAddress) is { } choice)
            {
                await OpenRememberedAsync(choice, remembered);
            }
        }
        catch (Exception ex)
        {
            _log.Record("ERR", "connect", ex.Message);
        }
    }

    public Task SendCommandAsync(object command)
    {
        Evaluate(_webView, $"window.earDesktop?.executeFlyoutCommand({JsonSerializer.Serialize(command)});");
        return Task.CompletedTask;
    }

    public void PostJson(string json) => MainThread.Post(() => Evaluate(_webView, LinuxDesktopBridgeHelpers.BuildReceiveHostMessageScript(json)));

    public async Task<BluetoothDeviceChoice?> PickDeviceAsync(
        IReadOnlyList<BluetoothDeviceChoice> availableDevices,
        Func<Task<IReadOnlyList<BluetoothDeviceChoice>>> refreshAsync, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<BluetoothDeviceChoice> devices = availableDevices;
        while (!cancellationToken.IsCancellationRequested)
        {
            int answer = -1, selected = -1;
            await MainThread.Invoke(() =>
            {
                if (devices.Count == 0)
                {
                    answer = Ask(T("No paired Nothing or CMF audio devices exposing RFCOMM services were found.\nPair your earbuds in Bluetooth Settings, take them out of the case, and click Refresh."),
                        T("Refresh"), T("Bluetooth Settings"), T("Cancel")) + 1;
                    return 0;
                }
                nint list = ObjC.Send(ObjC.Alloc("NSPopUpButton"), "initWithFrame:pullsDown:", new Rect(0, 0, 300, 26), 0);
                foreach (var d in devices)
                {
                    // Through the menu, because addItemWithTitle: would merge two devices of the same name.
                    ObjC.Send(ObjC.Send(list, "menu"), "addItemWithTitle:action:keyEquivalent:",
                        ObjC.Str($"{d.DeviceName} ({T(d.IsConnected ? "Connected" : "Paired")})"), 0, ObjC.Str(""));
                }
                answer = Ask(T("Choose a paired Nothing or CMF audio device to connect."), list, T("Connect"), T("Refresh"), T("Bluetooth Settings"), T("Cancel"));
                selected = (int)ObjC.Send(list, "indexOfSelectedItem");
                ObjC.Release(list);
                return 0;
            }).ConfigureAwait(false);

            switch (answer)
            {
                case 0 when selected >= 0 && selected < devices.Count:
                    return devices[selected];
                case 1:
                    devices = await refreshAsync().ConfigureAwait(false);
                    break;
                case 2:
                    MacDesktop.OpenBluetoothSettings();
                    return null;
                default:
                    return null;
            }
        }
        return null;
    }

    // ---- Dialogs ----

    /// <summary>Shows a message and returns the position of the chosen button.</summary>
    public int Ask(string text, params string[] buttons) => Ask(text, 0, buttons);

    private int Ask(string text, nint accessory, params string[] buttons)
    {
        nint alert = ObjC.New("NSAlert");
        ObjC.Send(alert, "setMessageText:", "Nothing Ear (PC)");
        ObjC.Send(alert, "setInformativeText:", text);
        foreach (string button in buttons)
        {
            ObjC.Send(alert, "addButtonWithTitle:", button);
        }
        if (accessory != 0)
        {
            ObjC.Send(alert, "setAccessoryView:", accessory);
        }
        ObjC.Send(_application, "activateIgnoringOtherApps:", 1);
        int answer = (int)ObjC.Send(alert, "runModal") - 1000;
        ObjC.Release(alert);
        return answer;
    }

    private async Task CheckForUpdatesAsync(bool askedByUser)
    {
        if (askedByUser)
        {
            ObjC.Send(_versionButton, "setTitle:", LocalizationService.Get("update_checking", _settings.Language));
            LayoutHeader();
        }
        var result = await UpdateChecker.CheckForUpdateAsync(_version);
        ObjC.Send(_versionButton, "setTitle:", $"v{_version}");
        LayoutHeader();
        if (result is { Success: true, UpdateAvailable: true, LatestVersion: { } latest })
        {
            _updateOffered = true;
            if (Ask(T("A newer version (v{0}) is available. Open the GitHub release page?", latest), T("Yes"), T("No")) == 0)
            {
                OpenLink(result.ReleaseUrl);
            }
        }
        else if (askedByUser)
        {
            Ask(result.Success
                ? LocalizationService.Get("update_up_to_date", _settings.Language, result.CurrentVersion)
                : LocalizationService.Get("update_failed", _settings.Language, result.Error ?? "error"), "OK");
        }
    }

    // ---- Shortcuts and command line ----

    private void ApplyShortcuts()
    {
        var refused = MacHotkeys.Set(_settings.GlobalHotkeysEnabled, _settings.Hotkeys);
        if (refused.Count > 0)
        {
            string text = T("Another program already uses: {0}", string.Join(", ", refused));
            _log.Record("SYS", "hotkeys", text);
            MacDesktop.Notify("Nothing Ear (PC)", text);
        }
    }

    private async Task RunShortcutAsync(string action)
    {
        if (!await _automation.RunActionAsync(action) && action == HotkeyActions.ToggleFlyout)
        {
            TogglePanel();
        }
    }

    public Task<IpcResponse> HandleRequestAsync(IpcRequest request) => MainThread.Invoke(() =>
    {
        FlyoutState state = _automation.State;
        switch (request.Command.ToUpperInvariant())
        {
            case IpcCommandProtocol.CmdActivate:
                ShowMainWindow();
                return IpcResponse.Success("Restored main window.", state, _version);
            case IpcCommandProtocol.CmdStatus:
                return IpcResponse.Success(null, state, _version);
            case IpcCommandProtocol.CmdFlyout:
            case IpcCommandProtocol.CmdRun when request.Value == HotkeyActions.ToggleFlyout:
                TogglePanel();
                return IpcResponse.Success("Toggled the panel.", state, _version);
            case IpcCommandProtocol.CmdOpen:
                OpenCompanion(request.Value ?? "settings");
                return IpcResponse.Success($"Opened {request.Value}.", state, _version);
            case IpcCommandProtocol.CmdQuit:
                // Answer before the process ends.
                _ = Task.Delay(200).ContinueWith(_ => MainThread.Post(Quit), TaskScheduler.Default);
                return IpcResponse.Success("Quitting.", version: _version);
        }
        if (!state.IsConnected)
        {
            return IpcResponse.Fail("No device is currently connected.");
        }
        if (request.Command.Equals(IpcCommandProtocol.CmdRun, StringComparison.OrdinalIgnoreCase))
        {
            _ = RunShortcutAsync(request.Value ?? "");
        }
        else if (IpcCommandProtocol.ToFlyoutCommand(request, state) is { } command)
        {
            _ = SendCommandAsync(command);
        }
        return IpcResponse.Success($"Executed {request.Command}.", state, _version);
    });

    // ---- What the shared pages need ----

    public string Platform => "macos";
    public bool ActiveWindowKnown => true;
    public bool ShortcutsSupported => true;
    public string Command => Environment.ProcessPath ?? "NothingEarPC";
    public IEnumerable<string> RunningPrograms() => MacDesktop.UserPrograms();
    public string? ChooseFile(bool save, string suggestedName) => MacDesktop.ChooseFile(save, suggestedName);
    public void SaveSettings() => AppSettingsStore.Save(environment, _settings);

    public void RunScript(string view, string script) =>
        Evaluate(view == "panel" ? _panelWebView : _companions.GetValueOrDefault(view).WebView, script);

    public void OnAction(string view, string action, JsonElement message)
    {
        switch (action)
        {
            case "close" when view == "panel":
                ObjC.Send(_popover, "performClose:", 0);
                break;
            case "close" or "profilesSaved":
                // The page is still inside its own message, so let it finish first.
                MainThread.Post(() => CloseCompanion(view));
                break;
            case "settingsSaved":
                try { MacDesktop.SetStartAtLogin(_settings.StartWithWindows); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Record("ERR", "login-item", ex.Message); }
                MainThread.Post(() => CloseCompanion(view));
                break;
            case "previewTheme":
                ApplyTheme(message.GetProperty("theme").GetString() ?? "system", save: false);
                break;
            case "toggleTheme":
                ToggleTheme();
                ObjC.Send(_popover, "setAppearance:", Appearance());
                break;
            case "volume":
                _volume.SetPercent(message.GetProperty("percent").GetInt32());
                break;
            case "mute":
                _volume.SetMuted(message.GetProperty("muted").GetBoolean());
                break;
            case "openApp":
                ObjC.Send(_popover, "performClose:", 0);
                ShowMainWindow();
                break;
            case "connect":
                ObjC.Send(_popover, "performClose:", 0);
                ShowMainWindow();
                Evaluate(_webView, "document.getElementById('scan_button')?.click();");
                break;
            case "openSettings":
                ObjC.Send(_popover, "performClose:", 0);
                OpenCompanion("settings");
                break;
            case "openProject":
                OpenProject();
                break;
            case "checkUpdates":
                _ = CheckForUpdatesAsync(true);
                break;
            case "openDataFolder":
                MacDesktop.Open(environment.DataDirectory);
                break;
            case "copyLog":
                MacDesktop.Copy(_log.FormatAsText());
                break;
            case "forgetDevices":
                Evaluate(_webView, "window.__earRememberedDevices = [];");
                _monitor?.WakeNow();
                break;
            case "quit":
                Quit();
                break;
        }
    }
}
