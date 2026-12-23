using System.Runtime.InteropServices;
using EarPC.Bluetooth;
using EarPC.Linux.App.Interop;
using EarPC.Linux.Core;
using static EarPC.Bluetooth.UiText;

namespace EarPC.Linux.App.Dialogs;

/// <summary>
/// Spacious 2-column GTK3 Settings &amp; Bluetooth Terminal Console dialog matching Windows
/// <c>SettingsDialog</c>: pill <c>GtkSwitch</c> toggles, segmented Dark/Light theme switcher,
/// language <c>GtkComboBoxText</c>, XDG autostart, update checker, and color-coded filterable
/// RFCOMM diagnostics console.
/// </summary>
internal sealed class LinuxSettingsDialog
{
    private readonly IntPtr _parentWindow;
    private readonly AppEnvironment _env;
    private readonly AppSettings _settings;
    private readonly ProtocolDiagnosticsLog _diagnostics;
    private readonly Action<string> _onThemeChanged;
    private readonly Action<string> _openFolder;
    private readonly Action _onSaved;
    private readonly Action? _onClosed;
    private readonly bool _isTrayHostAvailable;
    private readonly List<Delegate> _pinnedDelegates = [];
    private readonly List<IntPtr> _logRows = [];
    private readonly string _initialTheme;

    private string _activeFilter = "ALL";
    private IntPtr _dialog;
    private IntPtr _autostartSwitch;
    private IntPtr _autoConnectSwitch;
    private IntPtr _closeToTraySwitch;
    private IntPtr _minimizeToTraySwitch;
    private IntPtr _checkUpdatesSwitch;
    private IntPtr _lowBatterySwitch;
    private IntPtr _languageCombo;
    private IntPtr _updateStatusLabel;
    private IntPtr _darkThemeBtn;
    private IntPtr _lightThemeBtn;
    private IntPtr _rememberedLabel;
    private IntPtr _forgetBtn;
    private IntPtr _logListBox;
    private IntPtr _logCountLabel;
    private IntPtr _filterAllBtn;
    private IntPtr _filterBtBtn;
    private IntPtr _filterWebBtn;
    private IntPtr _filterErrBtn;
    private IntPtr _systemThemeBtn;
    private IntPtr _soundGuardSwitch;
    private string _selectedTheme;

    public LinuxSettingsDialog(
        IntPtr parentWindow,
        AppEnvironment env,
        AppSettings settings,
        ProtocolDiagnosticsLog diagnostics,
        bool isTrayHostAvailable,
        Action<string> onThemeChanged,
        Action<string> openFolder,
        Action onSaved,
        Action? onClosed = null)
    {
        _parentWindow = parentWindow;
        _env = env;
        _settings = settings;
        _diagnostics = diagnostics;
        _isTrayHostAvailable = isTrayHostAvailable;
        _onThemeChanged = onThemeChanged;
        _openFolder = openFolder;
        _onSaved = onSaved;
        _onClosed = onClosed;
        _initialTheme = settings.Theme;
        _selectedTheme = settings.FollowsSystemTheme ? "system" : settings.IsLightTheme ? "light" : "dark";
    }

    public void Show()
    {
        var ver = LinuxDesktopBridgeHelpers.GetAppVersion();
        _dialog = LinuxGtkInterop.gtk_window_new(LinuxGtkInterop.GtkWindowToplevel);
        LinuxGtkInterop.gtk_window_set_title(_dialog, $"Nothing Ear (PC) v{ver} — {T("Settings")}");
        LinuxGtkInterop.gtk_window_set_default_size(_dialog, 920, 620);
        LinuxGtkInterop.gtk_window_set_resizable(_dialog, true);

        if (_parentWindow != IntPtr.Zero)
        {
            LinuxGtkInterop.gtk_window_set_transient_for(_dialog, _parentWindow);
            LinuxGtkInterop.gtk_window_set_position(_dialog, LinuxGtkInterop.GtkWindowPositionCenterOnParent);
        }
        else
        {
            LinuxGtkInterop.gtk_window_set_position(_dialog, LinuxGtkInterop.GtkWindowPositionCenter);
        }

        LinuxGtkInterop.gtk_window_set_modal(_dialog, true);
        AddCssClass(_dialog, _settings.IsLightTheme ? "ear-light" : "ear-dark");
        AddCssClass(_dialog, "ear-picker-window");

        var deleteCb = PinDelegate<LinuxGtkInterop.DeleteEventCallback>((_, _, _) =>
        {
            CancelAndClose();
            return true;
        });
        LinuxGtkInterop.g_signal_connect_data(_dialog, "delete-event", Marshal.GetFunctionPointerForDelegate(deleteCb), IntPtr.Zero, IntPtr.Zero, 0);

        const uint escape = 0xFF1B;
        var keyCb = PinDelegate<LinuxGtkInterop.DeleteEventCallback>((_, gdkEvent, _) =>
        {
            if (LinuxGtkInterop.gdk_event_get_keyval(gdkEvent, out uint key) == 0 || key != escape)
            {
                return false;
            }
            CancelAndClose();
            return true;
        });
        LinuxGtkInterop.g_signal_connect_data(_dialog, "key-press-event", Marshal.GetFunctionPointerForDelegate(keyCb), IntPtr.Zero, IntPtr.Zero, 0);

        var outer = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 12);
        LinuxGtkInterop.gtk_widget_set_margin_start(outer, 20);
        LinuxGtkInterop.gtk_widget_set_margin_end(outer, 20);
        LinuxGtkInterop.gtk_widget_set_margin_top(outer, 16);
        LinuxGtkInterop.gtk_widget_set_margin_bottom(outer, 16);

        // Header Row
        var headerRow = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 10);
        var heading = LinuxGtkInterop.gtk_label_new(T("SETTINGS & DIAGNOSTICS"));
        AddCssClass(heading, "ear-title");
        LinuxGtkInterop.gtk_box_pack_start(headerRow, heading, false, false, 0);
        var verBadge = LinuxGtkInterop.gtk_label_new($"v{ver}");
        AddCssClass(verBadge, "ear-badge");
        LinuxGtkInterop.gtk_box_pack_start(headerRow, verBadge, false, false, 0);
        var headerSpacer = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 0);
        LinuxGtkInterop.gtk_box_pack_start(headerRow, headerSpacer, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(headerRow, CreateButton(T("Close"), CancelAndClose), false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(outer, headerRow, false, false, 0);

        // 2-Column Studio Body
        var columns = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 16);

        // LEFT COLUMN: Settings cards
        var leftCol = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 12);
        LinuxGtkInterop.gtk_widget_set_size_request(leftCol, 390, -1);

        // Appearance Card (Segmented Theme Buttons)
        var appearanceCard = CreateCard();
        AddCardHeader(appearanceCard, T("APPEARANCE"));
        var themeRow = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        var themeSub = LinuxGtkInterop.gtk_label_new(T("App & tray theme mode"));
        LinuxGtkInterop.gtk_label_set_xalign(themeSub, 0f);
        AddCssClass(themeSub, "ear-picker-subtitle");
        LinuxGtkInterop.gtk_box_pack_start(themeRow, themeSub, true, true, 0);

        var segBox = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 4);
        _systemThemeBtn = CreateButton(T("System"), () => SetThemeSelection("system"));
        AddCssClass(_systemThemeBtn, "ear-flyout-seg");
        LinuxGtkInterop.gtk_box_pack_start(segBox, _systemThemeBtn, false, false, 0);
        _darkThemeBtn = CreateButton(T("Dark"), () => SetThemeSelection("dark"));
        _lightThemeBtn = CreateButton(T("Light"), () => SetThemeSelection("light"));
        AddCssClass(_darkThemeBtn, "ear-flyout-seg");
        AddCssClass(_lightThemeBtn, "ear-flyout-seg");
        LinuxGtkInterop.gtk_box_pack_start(segBox, _darkThemeBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(segBox, _lightThemeBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(themeRow, segBox, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(appearanceCard, themeRow, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(leftCol, appearanceCard, false, false, 0);

        // Startup & Tray Card (GtkSwitch toggles)
        var behaviorCard = CreateCard();
        AddCardHeader(behaviorCard, T("STARTUP & AUTO-CONNECT"));
        _autostartSwitch = AddSwitchRow(behaviorCard, T("Start automatically on login (XDG)"), _settings.StartWithWindows);
        _autoConnectSwitch = AddSwitchRow(behaviorCard, T("Auto-connect remembered earbuds"), _settings.AutoConnectRemembered);
        _closeToTraySwitch = AddSwitchRow(behaviorCard, T("Close button hides to system tray"), _settings.CloseToTray);
        _minimizeToTraySwitch = AddSwitchRow(behaviorCard, T("Minimize button hides to tray"), _settings.MinimizeToTray);

        var trayStatusText = _isTrayHostAvailable
            ? T("The system tray is available.")
            : T("No system tray found, which is common on GNOME. Closing the window quits the app.");
        var trayStatusLabel = LinuxGtkInterop.gtk_label_new(trayStatusText);
        LinuxGtkInterop.gtk_label_set_xalign(trayStatusLabel, 0f);
        LinuxGtkInterop.gtk_label_set_line_wrap(trayStatusLabel, true);
        AddCssClass(trayStatusLabel, "ear-picker-detail");
        LinuxGtkInterop.gtk_box_pack_start(behaviorCard, trayStatusLabel, false, false, 2);
        LinuxGtkInterop.gtk_box_pack_start(leftCol, behaviorCard, false, false, 0);

        // Updates, Alerts & Shortcuts Card
        var updatesCard = CreateCard();
        AddCardHeader(updatesCard, T("UPDATES, ALERTS & SHORTCUTS"));
        _checkUpdatesSwitch = AddSwitchRow(updatesCard, T("Check GitHub for updates on startup"), _settings.CheckForUpdates);
        _lowBatterySwitch = AddSwitchRow(updatesCard, T("Notify on low battery (≤ {0}%)", _settings.LowBatteryThreshold), _settings.LowBatteryAlertsEnabled);

        _soundGuardSwitch = AddSwitchRow(updatesCard, T("Keep personal sound profile on"), _settings.PersonalSoundGuardEnabled);

        var langRow = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        var langLbl = LinuxGtkInterop.gtk_label_new(T("Language"));
        AddCssClass(langLbl, "ear-picker-subtitle");
        LinuxGtkInterop.gtk_box_pack_start(langRow, langLbl, false, false, 0);
        _languageCombo = LinuxGtkInterop.gtk_combo_box_text_new();
        foreach (var lang in LocalizationService.SupportedLanguages)
        {
            LinuxGtkInterop.gtk_combo_box_text_append(_languageCombo, lang, LocalizationService.LanguageNames[lang]);
        }
        var activeLang = LocalizationService.SupportedLanguages.Contains(_settings.Language, StringComparer.OrdinalIgnoreCase)
            ? _settings.Language.ToLowerInvariant()
            : "en";
        LinuxGtkInterop.gtk_combo_box_set_active_id(_languageCombo, activeLang);
        LinuxGtkInterop.gtk_box_pack_start(langRow, _languageCombo, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(langRow, CreateButton(T("Check Updates"), () => _ = CheckUpdatesAsync()), false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(updatesCard, langRow, false, false, 2);

        _updateStatusLabel = LinuxGtkInterop.gtk_label_new(T("The new language is used after the app restarts."));
        LinuxGtkInterop.gtk_label_set_xalign(_updateStatusLabel, 0f);
        LinuxGtkInterop.gtk_label_set_line_wrap(_updateStatusLabel, true);
        AddCssClass(_updateStatusLabel, "ear-picker-detail");
        LinuxGtkInterop.gtk_box_pack_start(updatesCard, _updateStatusLabel, false, false, 2);
        LinuxGtkInterop.gtk_box_pack_start(leftCol, updatesCard, false, false, 0);

        // Storage & Device Card
        var storageCard = CreateCard();
        AddCardHeader(storageCard, T("ENVIRONMENT & DEVICE"));
        var modeLabel = T(_env.IsPortable ? "Portable" : "Installed");
        var storageLabel = LinuxGtkInterop.gtk_label_new($"{modeLabel} · v{ver} · {_env.DataDirectory}");
        LinuxGtkInterop.gtk_label_set_xalign(storageLabel, 0f);
        LinuxGtkInterop.gtk_label_set_line_wrap(storageLabel, true);
        AddCssClass(storageLabel, "ear-picker-detail");
        LinuxGtkInterop.gtk_box_pack_start(storageCard, storageLabel, false, false, 0);

        _rememberedLabel = LinuxGtkInterop.gtk_label_new(string.Empty);
        LinuxGtkInterop.gtk_label_set_xalign(_rememberedLabel, 0f);
        AddCssClass(_rememberedLabel, "ear-picker-subtitle");
        LinuxGtkInterop.gtk_box_pack_start(storageCard, _rememberedLabel, false, false, 2);

        var storageBtnRow = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        var openFolderBtn = CreateButton(T("Open Data Folder"), () =>
        {
            _env.EnsureDirectoriesExist();
            _openFolder(_env.DataDirectory);
        });
        _forgetBtn = CreateButton(T("Forget Device"), () =>
        {
            _settings.ClearRememberedDevices();
            AppSettingsStore.Save(_env, _settings);
            RefreshRememberedText();
        });
        LinuxGtkInterop.gtk_box_pack_start(storageBtnRow, openFolderBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(storageBtnRow, _forgetBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(storageCard, storageBtnRow, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(leftCol, storageCard, false, false, 0);

        LinuxGtkInterop.gtk_box_pack_start(columns, leftCol, false, false, 0);

        // RIGHT COLUMN: Full-height Bluetooth Terminal Console
        var consoleCard = CreateCard();
        AddCssClass(consoleCard, "ear-console-card");

        var consoleHeader = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        var consoleTitle = LinuxGtkInterop.gtk_label_new(T("BLUETOOTH CONSOLE"));
        AddCssClass(consoleTitle, "ear-title");
        LinuxGtkInterop.gtk_box_pack_start(consoleHeader, consoleTitle, false, false, 0);
        _logCountLabel = LinuxGtkInterop.gtk_label_new("0");
        AddCssClass(_logCountLabel, "ear-badge");
        LinuxGtkInterop.gtk_box_pack_start(consoleHeader, _logCountLabel, false, false, 0);
        var cSpacer = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 0);
        LinuxGtkInterop.gtk_box_pack_start(consoleHeader, cSpacer, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(consoleHeader, CreateButton(T("Refresh"), RefreshDiagnostics), false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(consoleHeader, CreateButton(T("Copy"), CopyDiagnosticsToClipboard), false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(consoleHeader, CreateButton(T("Clear"), () =>
        {
            _diagnostics.Clear();
            RefreshDiagnostics();
        }), false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(consoleCard, consoleHeader, false, false, 0);

        var filterRow = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 6);
        _filterAllBtn = CreateFilterBtn("ALL");
        _filterBtBtn = CreateFilterBtn("BT");
        _filterWebBtn = CreateFilterBtn("WEB");
        _filterErrBtn = CreateFilterBtn("ERR");
        LinuxGtkInterop.gtk_box_pack_start(filterRow, _filterAllBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(filterRow, _filterBtBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(filterRow, _filterWebBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(filterRow, _filterErrBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(consoleCard, filterRow, false, false, 2);

        var diagScrolled = LinuxGtkInterop.gtk_scrolled_window_new(IntPtr.Zero, IntPtr.Zero);
        LinuxGtkInterop.gtk_scrolled_window_set_policy(diagScrolled, LinuxGtkInterop.GtkPolicyAutomatic, LinuxGtkInterop.GtkPolicyAutomatic);
        AddCssClass(diagScrolled, "ear-console-scroll");

        _logListBox = LinuxGtkInterop.gtk_list_box_new();
        LinuxGtkInterop.gtk_list_box_set_selection_mode(_logListBox, 0);
        AddCssClass(_logListBox, "ear-console-list");
        LinuxGtkInterop.gtk_container_add(diagScrolled, _logListBox);
        LinuxGtkInterop.gtk_box_pack_start(consoleCard, diagScrolled, true, true, 0);

        LinuxGtkInterop.gtk_box_pack_start(columns, consoleCard, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(outer, columns, true, true, 0);

        // Footer Save / Cancel
        var footer = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        var credit = LinuxGtkInterop.gtk_label_new($"trelowney edition · {T("based on the app by MR-1124")} · v{ver}");
        AddCssClass(credit, "ear-picker-detail");
        LinuxGtkInterop.gtk_box_pack_start(footer, credit, false, false, 0);
        var spacer = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 0);
        LinuxGtkInterop.gtk_box_pack_start(footer, spacer, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(footer, CreateButton(T("Cancel"), CancelAndClose), false, false, 0);

        var saveBtn = CreateButton(T("Save & Close"), SaveAndClose);
        AddCssClass(saveBtn, "ear-primary-btn");
        LinuxGtkInterop.gtk_box_pack_start(footer, saveBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(outer, footer, false, false, 0);

        LinuxGtkInterop.gtk_container_add(_dialog, outer);
        UpdateThemeSegmentedButtons();
        UpdateFilterButtons();
        RefreshRememberedText();
        RefreshDiagnostics();
        LinuxGtkInterop.gtk_widget_show_all(_dialog);
    }

    private void SetThemeSelection(string theme)
    {
        _selectedTheme = theme;
        _onThemeChanged(theme);
        ApplyDialogThemeClass(_settings.IsLightTheme);
        UpdateThemeSegmentedButtons();
    }

    private void UpdateThemeSegmentedButtons()
    {
        SetClass(_darkThemeBtn, "ear-seg-active", _selectedTheme == "dark");
        SetClass(_lightThemeBtn, "ear-seg-active", _selectedTheme == "light");
        SetClass(_systemThemeBtn, "ear-seg-active", _selectedTheme == "system");
    }

    private IntPtr CreateFilterBtn(string name)
    {
        var btn = CreateButton(name, () =>
        {
            _activeFilter = name;
            UpdateFilterButtons();
            RefreshDiagnostics();
        });
        AddCssClass(btn, "ear-flyout-mini-btn");
        return btn;
    }

    private void UpdateFilterButtons()
    {
        SetClass(_filterAllBtn, "ear-seg-active", _activeFilter == "ALL");
        SetClass(_filterBtBtn, "ear-seg-active", _activeFilter == "BT");
        SetClass(_filterWebBtn, "ear-seg-active", _activeFilter == "WEB");
        SetClass(_filterErrBtn, "ear-seg-active", _activeFilter == "ERR");
    }

    private async Task CheckUpdatesAsync()
    {
        var ver = LinuxDesktopBridgeHelpers.GetAppVersion();
        LinuxGtkInterop.gtk_label_set_text(_updateStatusLabel, LocalizationService.Get("update_checking", _settings.Language));
        var result = await UpdateChecker.CheckForUpdateAsync(ver).ConfigureAwait(false);
        var text = !result.Success
            ? LocalizationService.Get("update_failed", _settings.Language, result.Error ?? "error")
            : result.UpdateAvailable && result.LatestVersion is not null
                ? LocalizationService.Get("update_available", _settings.Language, result.LatestVersion)
                : LocalizationService.Get("update_up_to_date", _settings.Language, result.CurrentVersion);

        var cb = PinDelegate<LinuxGtkInterop.SourceFunc>(_ =>
        {
            if (_dialog != IntPtr.Zero && _updateStatusLabel != IntPtr.Zero)
            {
                LinuxGtkInterop.gtk_label_set_text(_updateStatusLabel, text);
            }
            return 0;
        });
        LinuxGtkInterop.g_idle_add(cb, IntPtr.Zero);
    }

    private void SaveAndClose()
    {
        _settings.StartWithWindows = LinuxGtkInterop.gtk_switch_get_active(_autostartSwitch);
        _settings.AutoConnectRemembered = LinuxGtkInterop.gtk_switch_get_active(_autoConnectSwitch);
        _settings.CloseToTray = LinuxGtkInterop.gtk_switch_get_active(_closeToTraySwitch);
        _settings.MinimizeToTray = LinuxGtkInterop.gtk_switch_get_active(_minimizeToTraySwitch);
        _settings.CheckForUpdates = LinuxGtkInterop.gtk_switch_get_active(_checkUpdatesSwitch);
        _settings.LowBatteryAlertsEnabled = LinuxGtkInterop.gtk_switch_get_active(_lowBatterySwitch);
        _settings.Theme = _selectedTheme;
        _settings.PersonalSoundGuardEnabled = LinuxGtkInterop.gtk_switch_get_active(_soundGuardSwitch);

        var activeIdPtr = LinuxGtkInterop.gtk_combo_box_get_active_id(_languageCombo);
        if (activeIdPtr != IntPtr.Zero)
        {
            var lang = Marshal.PtrToStringUTF8(activeIdPtr);
            if (!string.IsNullOrWhiteSpace(lang))
            {
                _settings.Language = lang;
            }
        }

        AppSettingsStore.Save(_env, _settings);
        try
        {
            XdgAutostartService.SetEnabled(_settings.StartWithWindows, isPortable: _env.IsPortable);
        }
        catch
        {
            // Non-fatal in read-only or restricted environments.
        }

        _onThemeChanged(_selectedTheme);
        _onSaved();
        DestroyDialog();
    }

    private void CancelAndClose()
    {
        _onThemeChanged(_initialTheme);
        DestroyDialog();
    }

    private void DestroyDialog()
    {
        if (_dialog != IntPtr.Zero)
        {
            var dlg = _dialog;
            _dialog = IntPtr.Zero;
            _logRows.Clear();
            LinuxGtkInterop.gtk_widget_destroy(dlg);
            _onClosed?.Invoke();
        }
    }

    private void RefreshRememberedText()
    {
        var count = _settings.RememberedDevices.Count;
        string summary;
        if (string.IsNullOrWhiteSpace(_settings.LastDeviceAddress) && count == 0)
        {
            summary = T("Remembered devices: None");
            LinuxGtkInterop.gtk_widget_set_sensitive(_forgetBtn, false);
        }
        else if (!string.IsNullOrWhiteSpace(_settings.LastDeviceAddress))
        {
            var extra = count > 1 ? $" (+{count - 1})" : string.Empty;
            summary = T("Last: {0}", $"{_settings.LastDeviceName} ({_settings.LastDeviceAddress}){extra}");
            LinuxGtkInterop.gtk_widget_set_sensitive(_forgetBtn, true);
        }
        else
        {
            summary = T("Remembered devices: {0}", count);
            LinuxGtkInterop.gtk_widget_set_sensitive(_forgetBtn, true);
        }

        LinuxGtkInterop.gtk_label_set_text(_rememberedLabel, summary);
    }

    private void RefreshDiagnostics()
    {
        if (_logListBox == IntPtr.Zero)
        {
            return;
        }

        foreach (var oldRow in _logRows)
        {
            LinuxGtkInterop.gtk_widget_destroy(oldRow);
        }
        _logRows.Clear();

        var entries = _diagnostics.Snapshot();
        var filtered = entries.Where(e => _activeFilter switch
        {
            "BT" => e.Direction is "AUTH" or "OPEN" or "CLOSE" or "TX" or "RX" or "ERR",
            "WEB" => e.Direction.StartsWith("WEB", StringComparison.OrdinalIgnoreCase),
            "ERR" => e.Direction.Contains("ERR", StringComparison.OrdinalIgnoreCase),
            _ => true
        }).ToList();

        LinuxGtkInterop.gtk_label_set_text(
            _logCountLabel,
            filtered.Count == entries.Count ? entries.Count.ToString() : $"{filtered.Count}/{entries.Count}");

        if (filtered.Count == 0)
        {
            var empty = LinuxGtkInterop.gtk_label_new(T("(No matching Bluetooth activity recorded yet)"));
            LinuxGtkInterop.gtk_label_set_xalign(empty, 0f);
            AddCssClass(empty, "ear-log-time");
            LinuxGtkInterop.gtk_list_box_insert(_logListBox, empty, -1);
            _logRows.Add(empty);
        }
        else
        {
            foreach (var entry in filtered)
            {
                var row = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
                AddCssClass(row, "ear-log-row");

                var timeLbl = LinuxGtkInterop.gtk_label_new($"{entry.Timestamp:HH:mm:ss.fff}");
                AddCssClass(timeLbl, "ear-log-time");
                LinuxGtkInterop.gtk_box_pack_start(row, timeLbl, false, false, 0);

                var tagLbl = LinuxGtkInterop.gtk_label_new($"{entry.Direction,-7}");
                AddCssClass(tagLbl, GetDirectionCssClass(entry.Direction));
                LinuxGtkInterop.gtk_box_pack_start(row, tagLbl, false, false, 0);

                var msgLbl = LinuxGtkInterop.gtk_label_new($"{entry.PortId}: {entry.Summary}");
                LinuxGtkInterop.gtk_label_set_xalign(msgLbl, 0f);
                LinuxGtkInterop.gtk_label_set_line_wrap(msgLbl, true);
                AddCssClass(msgLbl, "ear-log-msg");
                LinuxGtkInterop.gtk_box_pack_start(row, msgLbl, true, true, 0);

                LinuxGtkInterop.gtk_list_box_insert(_logListBox, row, -1);
                _logRows.Add(row);
            }
        }

        LinuxGtkInterop.gtk_widget_show_all(_logListBox);
    }

    private static string GetDirectionCssClass(string direction) => direction.ToUpperInvariant() switch
    {
        "AUTH" => "ear-log-auth",
        "OPEN" => "ear-log-open",
        "TX" => "ear-log-tx",
        "RX" => "ear-log-rx",
        "ERR" or "WEB-ERR" => "ear-log-err",
        "WEB-WARN" or "BAT" => "ear-log-warn",
        _ => "ear-log-tag"
    };

    private void CopyDiagnosticsToClipboard()
    {
        var text = _diagnostics.FormatAsText();
        var atom = LinuxGtkInterop.gdk_atom_intern("CLIPBOARD", true);
        if (atom == IntPtr.Zero)
        {
            return;
        }

        var clipboard = LinuxGtkInterop.gtk_clipboard_get(atom);
        if (clipboard != IntPtr.Zero)
        {
            LinuxGtkInterop.gtk_clipboard_set_text(clipboard, text, -1);
        }
    }

    private void ApplyDialogThemeClass(bool isLight)
    {
        var ctx = LinuxGtkInterop.gtk_widget_get_style_context(_dialog);
        if (ctx == IntPtr.Zero)
        {
            return;
        }

        if (isLight)
        {
            LinuxGtkInterop.gtk_style_context_remove_class(ctx, "ear-dark");
            LinuxGtkInterop.gtk_style_context_add_class(ctx, "ear-light");
        }
        else
        {
            LinuxGtkInterop.gtk_style_context_remove_class(ctx, "ear-light");
            LinuxGtkInterop.gtk_style_context_add_class(ctx, "ear-dark");
        }
    }

    private static IntPtr CreateCard()
    {
        var box = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 8);
        AddCssClass(box, "ear-flyout-card");
        return box;
    }

    private static void AddCardHeader(IntPtr card, string title)
    {
        var label = LinuxGtkInterop.gtk_label_new(title);
        LinuxGtkInterop.gtk_label_set_xalign(label, 0f);
        AddCssClass(label, "ear-flyout-section");
        LinuxGtkInterop.gtk_box_pack_start(card, label, false, false, 0);
    }

    private static IntPtr AddSwitchRow(IntPtr container, string labelText, bool initialActive)
    {
        var row = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 10);
        var label = LinuxGtkInterop.gtk_label_new(labelText);
        LinuxGtkInterop.gtk_label_set_xalign(label, 0f);
        LinuxGtkInterop.gtk_box_pack_start(row, label, true, true, 0);

        var sw = LinuxGtkInterop.gtk_switch_new();
        LinuxGtkInterop.gtk_switch_set_active(sw, initialActive);
        LinuxGtkInterop.gtk_widget_set_valign(sw, LinuxGtkInterop.GtkAlignCenter);
        LinuxGtkInterop.gtk_box_pack_start(row, sw, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(container, row, false, false, 0);
        return sw;
    }

    private IntPtr CreateButton(string text, Action onClick)
    {
        var btn = LinuxGtkInterop.gtk_button_new_with_label(text);
        AddCssClass(btn, "ear-header-btn");
        var cb = PinDelegate<LinuxGtkInterop.ButtonClickedCallback>((_, _) => onClick());
        LinuxGtkInterop.g_signal_connect_data(btn, "clicked", Marshal.GetFunctionPointerForDelegate(cb), IntPtr.Zero, IntPtr.Zero, 0);
        return btn;
    }

    private static void SetClass(IntPtr widget, string className, bool active)
    {
        var ctx = LinuxGtkInterop.gtk_widget_get_style_context(widget);
        if (ctx == IntPtr.Zero)
        {
            return;
        }
        if (active)
        {
            LinuxGtkInterop.gtk_style_context_add_class(ctx, className);
        }
        else
        {
            LinuxGtkInterop.gtk_style_context_remove_class(ctx, className);
        }
    }

    private static void AddCssClass(IntPtr widget, string className)
    {
        var ctx = LinuxGtkInterop.gtk_widget_get_style_context(widget);
        if (ctx != IntPtr.Zero)
        {
            LinuxGtkInterop.gtk_style_context_add_class(ctx, className);
        }
    }

    private TDelegate PinDelegate<TDelegate>(TDelegate del) where TDelegate : Delegate
    {
        _pinnedDelegates.Add(del);
        return del;
    }
}
