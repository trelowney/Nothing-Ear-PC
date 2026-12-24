using System.Runtime.InteropServices;
using EarPC.Bluetooth;
using EarPC.Linux.App.Interop;
using EarPC.Linux.Core;
using static EarPC.Bluetooth.UiText;

namespace EarPC.Linux.App.Dialogs;

/// <summary>
/// Native GTK3 interactive tray flyout panel matching Windows <c>TrayFlyoutWindow</c>:
/// displays live Left/Case/Right batteries, Noise Control &amp; Intensity, Ultra Bass,
/// Quick Settings (In-Ear, Low Latency, Spatial Audio, Dual Connection switcher, Find Buds),
/// Equalizer preset selector, Light/Dark theme switcher, and attribution footer.
/// </summary>
internal sealed class LinuxTrayFlyoutWindow
{
    private const int FlyoutWidth = 368;
    private const int FlyoutApproxHeight = 510;

    private enum ActivePanel { Main, Quick, Eq }

    private readonly IntPtr _darkLogoPixbuf;
    private readonly IntPtr _lightLogoPixbuf;
    private readonly List<Delegate> _pinnedDelegates = [];
    private readonly List<Delegate> _eqDelegates = [];
    private readonly List<Delegate> _dualDeviceDelegates = [];
    private readonly List<IntPtr> _eqButtons = [];
    private readonly List<IntPtr> _dualDeviceButtons = [];

    private FlyoutState _state = FlyoutState.Disconnected;
    private ActivePanel _activePanel = ActivePanel.Main;
    private bool _isLightTheme;
    private bool _isVisible;
    private DateTime _lastFocusOutUtc = DateTime.MinValue;

    private IntPtr _window;
    private IntPtr _logoImage;
    private IntPtr _statusSubtitle;
    private IntPtr _disconnectedCard;
    private IntPtr _mainPanel;
    private IntPtr _quickPanel;
    private IntPtr _eqPanel;

    private IntPtr _leftBar;
    private IntPtr _leftPctLabel;
    private IntPtr _caseBox;
    private IntPtr _caseBar;
    private IntPtr _casePctLabel;
    private IntPtr _caseTitle;
    private IntPtr _rightBar;
    private IntPtr _rightPctLabel;

    private const int VolumeQuietMs = 700;
    private IntPtr _volumeCard;
    private IntPtr _volumeScale;
    private IntPtr _volumeLabel;
    private IntPtr _volumeMuteBtn;
    private VolumeState? _volume;
    private bool _syncingVolume;
    private long _volumeTouchedAt = -VolumeQuietMs;

    private IntPtr _ancCard;
    private IntPtr _ancOnBtn;
    private IntPtr _ancTransBtn;
    private IntPtr _ancOffBtn;
    private IntPtr _intensityRow;
    private IntPtr _intLowBtn;
    private IntPtr _intMidBtn;
    private IntPtr _intHighBtn;
    private IntPtr _intAutoBtn;

    private IntPtr _bassCard;
    private IntPtr _bassToggleBtn;
    private IntPtr _bassLevelLabel;

    private IntPtr _firmwareLabel;
    private IntPtr _inEarBtn;
    private IntPtr _lowLatencyBtn;
    private IntPtr _spatialBtn;
    private IntPtr _dualToggleBtn;
    private IntPtr _dualListBox;
    private IntPtr _findBudsBtn;
    private IntPtr _eqButtonsBox;
    private IntPtr _themeBtn;

    public event Action<object>? CommandRequested;
    /// <summary>Raised when the panel opens; the owner also refreshes every second while it is visible.</summary>
    public event Action? VolumeRefreshRequested;
    public event Action<int>? VolumeChangeRequested;
    public event Action<bool>? MuteChangeRequested;
    public event Action? OpenMainWindowRequested;
    public event Action? ConnectRequested;
    public event Action? OpenSettingsRequested;
    public event Action? ThemeToggleRequested;
    public event Action? QuitRequested;
    public event Action? ProjectPageRequested;

    public bool IsVisible => _isVisible;
    public FlyoutState CurrentState => _state;

    public LinuxTrayFlyoutWindow(IntPtr darkLogoPixbuf, IntPtr lightLogoPixbuf)
    {
        _darkLogoPixbuf = darkLogoPixbuf;
        _lightLogoPixbuf = lightLogoPixbuf;
    }

    public void EnsureCreated(bool isLightTheme)
    {
        if (_window != IntPtr.Zero)
        {
            ApplyTheme(isLightTheme);
            return;
        }

        BuildWindow();
        ApplyTheme(isLightTheme);
        ApplyState(_state);
        ShowVolume(_volume);
    }

    public void ToggleNearCursor(bool isLightTheme)
    {
        EnsureCreated(isLightTheme);
        if (_isVisible)
        {
            Hide();
            return;
        }

        if ((DateTime.UtcNow - _lastFocusOutUtc).TotalMilliseconds < 250)
        {
            return;
        }

        ShowMainPanel();
        PositionNearCursorOrWorkArea();
        _isVisible = true;
        VolumeRefreshRequested?.Invoke();
        RefreshCaseAge();
        LinuxGtkInterop.gtk_window_present(_window);
        LinuxGtkInterop.gtk_widget_show(_window);
    }

    public void Hide()
    {
        if (_window != IntPtr.Zero && _isVisible)
        {
            _isVisible = false;
            LinuxGtkInterop.gtk_widget_hide(_window);
        }
    }

    /// <summary>Null hides the slider: the headphones are not a sound output of this computer.</summary>
    public void UpdateVolume(VolumeState? volume)
    {
        // The slider is ahead of the system while the user moves it.
        if (volume is null || Environment.TickCount64 - _volumeTouchedAt >= VolumeQuietMs)
        {
            ShowVolume(volume);
        }
    }

    /// <summary>The time since the last report of the case grows while the panel is open.</summary>
    public void RefreshCaseAge()
    {
        if (_window != IntPtr.Zero)
        {
            LinuxGtkInterop.gtk_label_set_text(_caseTitle, CaseBatteryMemory.Title(_state.Battery, DateTimeOffset.UtcNow));
        }
    }

    private void ShowVolume(VolumeState? volume)
    {
        _volume = volume;
        if (_window == IntPtr.Zero)
        {
            return;
        }
        if (volume is null)
        {
            LinuxGtkInterop.gtk_widget_hide(_volumeCard);
            return;
        }
        _syncingVolume = true;
        if ((int)Math.Round(LinuxGtkInterop.gtk_range_get_value(_volumeScale)) != volume.Percent)
        {
            LinuxGtkInterop.gtk_range_set_value(_volumeScale, volume.Percent);
        }
        _syncingVolume = false;
        LinuxGtkInterop.gtk_label_set_text(_volumeLabel, volume.Muted ? T("Muted") : $"{volume.Percent}%");
        SetActiveClass(_volumeMuteBtn, volume.Muted);
        LinuxGtkInterop.gtk_widget_show(_volumeCard);
    }

    public void UpdateState(FlyoutState state)
    {
        _state = state ?? FlyoutState.Disconnected;
        if (_window != IntPtr.Zero)
        {
            ApplyState(_state);
        }
    }

    public void ApplyTheme(bool isLight)
    {
        _isLightTheme = isLight;
        if (_window == IntPtr.Zero)
        {
            return;
        }

        var ctx = LinuxGtkInterop.gtk_widget_get_style_context(_window);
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

        var logo = isLight ? _lightLogoPixbuf : _darkLogoPixbuf;
        if (_logoImage != IntPtr.Zero && logo != IntPtr.Zero)
        {
            LinuxGtkInterop.gtk_image_set_from_pixbuf(_logoImage, logo);
        }

        if (_themeBtn != IntPtr.Zero)
        {
            LinuxGtkInterop.gtk_button_set_label(_themeBtn, T(isLight ? "Dark" : "Light"));
        }
    }

    public void Destroy()
    {
        if (_window != IntPtr.Zero)
        {
            var win = _window;
            _window = IntPtr.Zero;
            _isVisible = false;
            LinuxGtkInterop.gtk_widget_destroy(win);
        }
    }

    private void BuildWindow()
    {
        _window = LinuxGtkInterop.gtk_window_new(LinuxGtkInterop.GtkWindowToplevel);
        LinuxGtkInterop.gtk_window_set_title(_window, "Nothing Ear (PC) — Quick Control");
        LinuxGtkInterop.gtk_window_set_default_size(_window, FlyoutWidth, -1);
        LinuxGtkInterop.gtk_widget_set_size_request(_window, FlyoutWidth, -1);
        LinuxGtkInterop.gtk_window_set_decorated(_window, false);
        LinuxGtkInterop.gtk_window_set_resizable(_window, false);
        LinuxGtkInterop.gtk_window_set_skip_taskbar_hint(_window, true);
        LinuxGtkInterop.gtk_window_set_skip_pager_hint(_window, true);
        LinuxGtkInterop.gtk_window_set_keep_above(_window, true);
        AddCssClass(_window, "ear-flyout-window");

        var deleteCb = PinDelegate<LinuxGtkInterop.DeleteEventCallback>((_, _, _) =>
        {
            Hide();
            return true;
        });
        LinuxGtkInterop.g_signal_connect_data(_window, "delete-event", Marshal.GetFunctionPointerForDelegate(deleteCb), IntPtr.Zero, IntPtr.Zero, 0);

        var focusOutCb = PinDelegate<LinuxGtkInterop.FocusOutEventCallback>((_, _, _) =>
        {
            _lastFocusOutUtc = DateTime.UtcNow;
            Hide();
            return false;
        });
        LinuxGtkInterop.g_signal_connect_data(_window, "focus-out-event", Marshal.GetFunctionPointerForDelegate(focusOutCb), IntPtr.Zero, IntPtr.Zero, 0);

        var root = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 10);
        LinuxGtkInterop.gtk_widget_set_margin_start(root, 14);
        LinuxGtkInterop.gtk_widget_set_margin_end(root, 14);
        LinuxGtkInterop.gtk_widget_set_margin_top(root, 14);
        LinuxGtkInterop.gtk_widget_set_margin_bottom(root, 12);

        // Header row
        var header = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        _logoImage = LinuxGtkInterop.gtk_image_new_from_pixbuf(_darkLogoPixbuf);
        LinuxGtkInterop.gtk_widget_set_valign(_logoImage, LinuxGtkInterop.GtkAlignCenter);
        LinuxGtkInterop.gtk_box_pack_start(header, _logoImage, false, false, 0);

        var headerTextBox = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 1);
        var appTitle = LinuxGtkInterop.gtk_label_new("Nothing Ear (PC)");
        LinuxGtkInterop.gtk_label_set_xalign(appTitle, 0f);
        AddCssClass(appTitle, "ear-flyout-title");
        _statusSubtitle = LinuxGtkInterop.gtk_label_new(T("Disconnected"));
        LinuxGtkInterop.gtk_label_set_xalign(_statusSubtitle, 0f);
        AddCssClass(_statusSubtitle, "ear-flyout-subtitle");
        LinuxGtkInterop.gtk_box_pack_start(headerTextBox, appTitle, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(headerTextBox, _statusSubtitle, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(header, headerTextBox, true, true, 0);

        var openAppBtn = CreateButton(T("Open App"), "ear-header-btn", () =>
        {
            Hide();
            OpenMainWindowRequested?.Invoke();
        });
        LinuxGtkInterop.gtk_box_pack_start(header, openAppBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(root, header, false, false, 0);

        // Disconnected Card
        _disconnectedCard = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 8);
        AddCssClass(_disconnectedCard, "ear-flyout-card");
        var disconnLabel = LinuxGtkInterop.gtk_label_new(T("No Nothing or CMF device active"));
        AddCssClass(disconnLabel, "ear-flyout-subtitle");
        var connectBtn = CreateButton(T("Connect Device"), "ear-flyout-accent-btn", () =>
        {
            Hide();
            ConnectRequested?.Invoke();
        });
        LinuxGtkInterop.gtk_box_pack_start(_disconnectedCard, disconnLabel, false, false, 2);
        LinuxGtkInterop.gtk_box_pack_start(_disconnectedCard, connectBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(root, _disconnectedCard, false, false, 0);

        // Main Connected Panel
        _mainPanel = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 10);
        BuildBatteryCard(_mainPanel);
        BuildVolumeCard(_mainPanel);
        BuildNoiseCard(_mainPanel);
        BuildBassCard(_mainPanel);
        LinuxGtkInterop.gtk_box_pack_start(root, _mainPanel, false, false, 0);

        // Quick Settings Panel
        _quickPanel = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 8);
        BuildQuickPanel(_quickPanel);
        LinuxGtkInterop.gtk_box_pack_start(root, _quickPanel, false, false, 0);

        // Equalizer Panel
        _eqPanel = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 8);
        BuildEqPanel(_eqPanel);
        LinuxGtkInterop.gtk_box_pack_start(root, _eqPanel, false, false, 0);

        // Footer Separator + Credit + Actions
        var sep = LinuxGtkInterop.gtk_separator_new(LinuxGtkInterop.GtkOrientationHorizontal);
        LinuxGtkInterop.gtk_box_pack_start(root, sep, false, false, 0);

        var footer = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 4);
        var credit = CreateButton($"trelowney · v{LinuxDesktopBridgeHelpers.GetAppVersion()}", "ear-flyout-mini-btn", () => ProjectPageRequested?.Invoke());
        LinuxGtkInterop.gtk_widget_set_tooltip_text(credit, T("Open the trelowney edition on GitHub"));
        LinuxGtkInterop.gtk_widget_set_valign(credit, LinuxGtkInterop.GtkAlignCenter);
        LinuxGtkInterop.gtk_box_pack_start(footer, credit, true, true, 0);

        _themeBtn = CreateButton(T("Light"), "ear-flyout-mini-btn", () => ThemeToggleRequested?.Invoke());
        var qsBtn = CreateButton(T("QS"), "ear-flyout-mini-btn", ShowQuickPanel);
        var eqBtn = CreateButton("EQ", "ear-flyout-mini-btn", ShowEqPanel);
        var settingsBtn = CreateButton(T("Settings"), "ear-flyout-mini-btn", () =>
        {
            Hide();
            OpenSettingsRequested?.Invoke();
        });
        var quitBtn = CreateButton(T("Quit"), "ear-flyout-mini-btn", () =>
        {
            Hide();
            QuitRequested?.Invoke();
        });

        LinuxGtkInterop.gtk_box_pack_start(footer, _themeBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(footer, qsBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(footer, eqBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(footer, settingsBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(footer, quitBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(root, footer, false, false, 0);

        LinuxGtkInterop.gtk_container_add(_window, root);
        LinuxGtkInterop.gtk_widget_show_all(_window);
        ShowMainPanel();
    }

    private void BuildBatteryCard(IntPtr parent)
    {
        var card = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 10);
        AddCssClass(card, "ear-flyout-card");

        (_leftPctLabel, _leftBar, _, _) = CreateBatteryColumn(card, T("Left"));
        (_casePctLabel, _caseBar, _caseBox, _caseTitle) = CreateBatteryColumn(card, T("Case"));
        (_rightPctLabel, _rightBar, _, _) = CreateBatteryColumn(card, T("Right"));

        LinuxGtkInterop.gtk_box_pack_start(parent, card, false, false, 0);
    }

    private static (IntPtr PctLabel, IntPtr Bar, IntPtr Box, IntPtr Title) CreateBatteryColumn(IntPtr parent, string title)
    {
        var col = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 3);
        var hdr = LinuxGtkInterop.gtk_label_new(title);
        AddCssClass(hdr, "ear-flyout-subtitle");
        var pct = LinuxGtkInterop.gtk_label_new("--%");
        AddCssClass(pct, "ear-flyout-title");
        var bar = LinuxGtkInterop.gtk_progress_bar_new();
        LinuxGtkInterop.gtk_progress_bar_set_fraction(bar, 0);

        LinuxGtkInterop.gtk_box_pack_start(col, hdr, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(col, pct, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(col, bar, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(parent, col, true, true, 0);
        return (pct, bar, col, hdr);
    }

    private void BuildVolumeCard(IntPtr parent)
    {
        _volumeCard = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 6);
        AddCssClass(_volumeCard, "ear-flyout-card");

        var titleRow = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        var title = LinuxGtkInterop.gtk_label_new(T("Volume"));
        LinuxGtkInterop.gtk_label_set_xalign(title, 0f);
        AddCssClass(title, "ear-flyout-section");
        _volumeLabel = LinuxGtkInterop.gtk_label_new("");
        AddCssClass(_volumeLabel, "ear-flyout-subtitle");
        LinuxGtkInterop.gtk_box_pack_start(titleRow, title, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(titleRow, _volumeLabel, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(_volumeCard, titleRow, false, false, 0);

        var row = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        _volumeScale = LinuxGtkInterop.gtk_scale_new_with_range(LinuxGtkInterop.GtkOrientationHorizontal, 0, 100, 2);
        LinuxGtkInterop.gtk_scale_set_draw_value(_volumeScale, false);
        // The mouse wheel moves by the second value, which is 20 % by default.
        LinuxGtkInterop.gtk_range_set_increments(_volumeScale, 2, 2);
        LinuxGtkInterop.gtk_widget_set_tooltip_text(_volumeScale, T("Volume"));
        var changed = PinDelegate<LinuxGtkInterop.ButtonClickedCallback>((_, _) =>
        {
            int percent = (int)Math.Round(LinuxGtkInterop.gtk_range_get_value(_volumeScale));
            if (_syncingVolume || _volume is null || percent == _volume.Percent)
            {
                return;
            }
            _volumeTouchedAt = Environment.TickCount64;
            ShowVolume(new VolumeState(percent, _volume.Muted && percent == 0));
            VolumeChangeRequested?.Invoke(percent);
        });
        LinuxGtkInterop.g_signal_connect_data(_volumeScale, "value-changed", Marshal.GetFunctionPointerForDelegate(changed), IntPtr.Zero, IntPtr.Zero, 0);
        _volumeMuteBtn = CreateButton(T("Mute"), "ear-flyout-seg", () =>
        {
            if (_volume is null)
            {
                return;
            }
            _volumeTouchedAt = Environment.TickCount64;
            ShowVolume(_volume with { Muted = !_volume.Muted });
            MuteChangeRequested?.Invoke(_volume.Muted);
        });
        LinuxGtkInterop.gtk_box_pack_start(row, _volumeScale, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(row, _volumeMuteBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(_volumeCard, row, false, false, 0);

        LinuxGtkInterop.gtk_box_pack_start(parent, _volumeCard, false, false, 0);
    }

    private void BuildNoiseCard(IntPtr parent)
    {
        _ancCard = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 6);
        AddCssClass(_ancCard, "ear-flyout-card");

        var lbl = LinuxGtkInterop.gtk_label_new(T("Noise Control"));
        LinuxGtkInterop.gtk_label_set_xalign(lbl, 0f);
        AddCssClass(lbl, "ear-flyout-section");
        LinuxGtkInterop.gtk_box_pack_start(_ancCard, lbl, false, false, 0);

        var modeRow = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 6);
        _ancOnBtn = CreateButton(T("On"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "setAncMode", mode = "on" }));
        _ancTransBtn = CreateButton(T("Transparency"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "setAncMode", mode = "transparency" }));
        _ancOffBtn = CreateButton(T("Off"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "setAncMode", mode = "off" }));

        LinuxGtkInterop.gtk_box_pack_start(modeRow, _ancOnBtn, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(modeRow, _ancTransBtn, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(modeRow, _ancOffBtn, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(_ancCard, modeRow, false, false, 0);

        _intensityRow = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 6);
        _intLowBtn = CreateButton(T("Low"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "setAncStrength", strength = "low" }));
        _intMidBtn = CreateButton(T("Mid"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "setAncStrength", strength = "mid" }));
        _intHighBtn = CreateButton(T("High"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "setAncStrength", strength = "high" }));
        _intAutoBtn = CreateButton(T("Auto"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "setAncStrength", strength = "adaptive" }));

        LinuxGtkInterop.gtk_box_pack_start(_intensityRow, _intLowBtn, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(_intensityRow, _intMidBtn, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(_intensityRow, _intHighBtn, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(_intensityRow, _intAutoBtn, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(_ancCard, _intensityRow, false, false, 0);

        LinuxGtkInterop.gtk_box_pack_start(parent, _ancCard, false, false, 0);
    }

    private void BuildBassCard(IntPtr parent)
    {
        _bassCard = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        AddCssClass(_bassCard, "ear-flyout-card");

        var bassTitle = LinuxGtkInterop.gtk_label_new(T("Bass Enhance"));
        LinuxGtkInterop.gtk_label_set_xalign(bassTitle, 0f);
        AddCssClass(bassTitle, "ear-flyout-section");
        LinuxGtkInterop.gtk_box_pack_start(_bassCard, bassTitle, true, true, 0);

        _bassToggleBtn = CreateButton(T("Off"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "toggleBassEnhance" }));
        var minusBtn = CreateButton("-", "ear-flyout-mini-btn", () =>
        {
            if (!_state.Bass.Enabled) return;
            var min = Math.Min(_state.Bass.MinLevel, _state.Bass.MaxLevel);
            var next = Math.Max(min, _state.Bass.Level - 1);
            CommandRequested?.Invoke(new { action = "setBassLevel", level = next });
        });
        _bassLevelLabel = LinuxGtkInterop.gtk_label_new("1");
        AddCssClass(_bassLevelLabel, "ear-flyout-subtitle");
        var plusBtn = CreateButton("+", "ear-flyout-mini-btn", () =>
        {
            if (!_state.Bass.Enabled) return;
            var max = Math.Max(_state.Bass.MinLevel, _state.Bass.MaxLevel);
            var next = Math.Min(max, _state.Bass.Level + 1);
            CommandRequested?.Invoke(new { action = "setBassLevel", level = next });
        });

        LinuxGtkInterop.gtk_box_pack_start(_bassCard, minusBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(_bassCard, _bassLevelLabel, false, false, 2);
        LinuxGtkInterop.gtk_box_pack_start(_bassCard, plusBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(_bassCard, _bassToggleBtn, false, false, 0);

        LinuxGtkInterop.gtk_box_pack_start(parent, _bassCard, false, false, 0);
    }

    private void BuildQuickPanel(IntPtr parent)
    {
        var navRow = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationHorizontal, 8);
        var backBtn = CreateButton("← " + T("Quick Settings"), "ear-header-btn", ShowMainPanel);
        _firmwareLabel = LinuxGtkInterop.gtk_label_new($"v{LinuxDesktopBridgeHelpers.GetAppVersion()}");
        AddCssClass(_firmwareLabel, "ear-flyout-subtitle");
        LinuxGtkInterop.gtk_box_pack_start(navRow, backBtn, true, true, 0);
        LinuxGtkInterop.gtk_box_pack_start(navRow, _firmwareLabel, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(parent, navRow, false, false, 0);

        _inEarBtn = CreateButton(T("In-Ear Detection"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "toggleInEar" }));
        _lowLatencyBtn = CreateButton(T("Low Latency Mode"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "toggleLowLatency" }));
        _spatialBtn = CreateButton(T("Spatial Audio"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "cycleSpatialAudio" }));
        _dualToggleBtn = CreateButton(T("Dual Connection"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "toggleDualConnect" }));
        _findBudsBtn = CreateButton(T("Find Buds"), "ear-flyout-seg", () => CommandRequested?.Invoke(new { action = "toggleFindBuds" }));

        LinuxGtkInterop.gtk_box_pack_start(parent, _inEarBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(parent, _lowLatencyBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(parent, _spatialBtn, false, false, 0);
        LinuxGtkInterop.gtk_box_pack_start(parent, _dualToggleBtn, false, false, 0);

        _dualListBox = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 4);
        LinuxGtkInterop.gtk_box_pack_start(parent, _dualListBox, false, false, 0);

        LinuxGtkInterop.gtk_box_pack_start(parent, _findBudsBtn, false, false, 0);
    }

    private void BuildEqPanel(IntPtr parent)
    {
        var backBtn = CreateButton("← " + T("Equalizer"), "ear-header-btn", ShowMainPanel);
        LinuxGtkInterop.gtk_box_pack_start(parent, backBtn, false, false, 0);

        _eqButtonsBox = LinuxGtkInterop.gtk_box_new(LinuxGtkInterop.GtkOrientationVertical, 6);
        LinuxGtkInterop.gtk_box_pack_start(parent, _eqButtonsBox, false, false, 0);
    }

    private void ShowMainPanel()
    {
        _activePanel = ActivePanel.Main;
        if (_state.IsConnected)
        {
            LinuxGtkInterop.gtk_widget_hide(_disconnectedCard);
            LinuxGtkInterop.gtk_widget_show(_mainPanel);
        }
        else
        {
            LinuxGtkInterop.gtk_widget_show(_disconnectedCard);
            LinuxGtkInterop.gtk_widget_hide(_mainPanel);
        }

        LinuxGtkInterop.gtk_widget_hide(_quickPanel);
        LinuxGtkInterop.gtk_widget_hide(_eqPanel);
    }

    private void ShowQuickPanel()
    {
        _activePanel = ActivePanel.Quick;
        LinuxGtkInterop.gtk_widget_hide(_disconnectedCard);
        LinuxGtkInterop.gtk_widget_hide(_mainPanel);
        LinuxGtkInterop.gtk_widget_hide(_eqPanel);
        LinuxGtkInterop.gtk_widget_show(_quickPanel);
        if (_state.IsConnected && _state.QuickSettings.DualConnectSupported)
        {
            CommandRequested?.Invoke(new { action = "refreshDualDevices" });
        }
    }

    private void ShowEqPanel()
    {
        _activePanel = ActivePanel.Eq;
        LinuxGtkInterop.gtk_widget_hide(_disconnectedCard);
        LinuxGtkInterop.gtk_widget_hide(_mainPanel);
        LinuxGtkInterop.gtk_widget_hide(_quickPanel);
        LinuxGtkInterop.gtk_widget_show(_eqPanel);
    }

    private void ApplyState(FlyoutState state)
    {
        ShowBattery(state.Battery, state.IsReconnecting);
        if (!state.IsConnected)
        {
            LinuxGtkInterop.gtk_label_set_text(_statusSubtitle,
                state.IsReconnecting ? $"{state.DeviceName} · {T("Reconnecting...")}" : T("Disconnected"));
            ShowMainPanel();
            return;
        }

        var deviceName = string.IsNullOrWhiteSpace(state.DeviceName) ? T("Connected") : state.DeviceName;
        var summaryParts = new List<string> { deviceName };
        var leftPct = state.Battery.IsStereo ? state.Battery.Stereo : state.Battery.Left;
        var rightPct = state.Battery.IsStereo ? state.Battery.Stereo : state.Battery.Right;
        if (leftPct.HasValue) summaryParts.Add(state.Battery.IsStereo ? $"{leftPct}%" : $"{leftPct}% L");
        if (!state.Battery.IsStereo && rightPct.HasValue) summaryParts.Add($"{rightPct}% R");
        LinuxGtkInterop.gtk_label_set_text(_statusSubtitle, string.Join(" · ", summaryParts));

        if (state.Anc.Supported)
        {
            LinuxGtkInterop.gtk_widget_show(_ancCard);
            if (state.Anc.HasTransparency) LinuxGtkInterop.gtk_widget_show(_ancTransBtn); else LinuxGtkInterop.gtk_widget_hide(_ancTransBtn);
            SetActiveClass(_ancOnBtn, state.Anc.Mode == "on");
            SetActiveClass(_ancTransBtn, state.Anc.Mode == "transparency");
            SetActiveClass(_ancOffBtn, state.Anc.Mode == "off");

            if (state.Anc.Mode == "on" && state.Anc.HasStrength)
            {
                LinuxGtkInterop.gtk_widget_show(_intensityRow);
                if (state.Anc.HasMid) LinuxGtkInterop.gtk_widget_show(_intMidBtn); else LinuxGtkInterop.gtk_widget_hide(_intMidBtn);
                if (state.Anc.HasAdaptive) LinuxGtkInterop.gtk_widget_show(_intAutoBtn); else LinuxGtkInterop.gtk_widget_hide(_intAutoBtn);
                SetActiveClass(_intLowBtn, state.Anc.Strength == "low");
                SetActiveClass(_intMidBtn, state.Anc.Strength == "mid");
                SetActiveClass(_intHighBtn, state.Anc.Strength == "high");
                SetActiveClass(_intAutoBtn, state.Anc.Strength == "adaptive");
            }
            else
            {
                LinuxGtkInterop.gtk_widget_hide(_intensityRow);
            }
        }
        else
        {
            LinuxGtkInterop.gtk_widget_hide(_ancCard);
        }

        if (state.Bass.Supported)
        {
            LinuxGtkInterop.gtk_widget_show(_bassCard);
            LinuxGtkInterop.gtk_button_set_label(_bassToggleBtn, T(state.Bass.Enabled ? "On" : "Off"));
            SetActiveClass(_bassToggleBtn, state.Bass.Enabled);
            LinuxGtkInterop.gtk_label_set_text(_bassLevelLabel, state.Bass.Level.ToString());
        }
        else
        {
            LinuxGtkInterop.gtk_widget_hide(_bassCard);
        }

        var appVersion = LinuxDesktopBridgeHelpers.GetAppVersion();
        var fwText = string.IsNullOrWhiteSpace(state.Firmware)
            ? $"v{appVersion}"
            : $"FW {state.Firmware} · v{appVersion}";
        LinuxGtkInterop.gtk_label_set_text(_firmwareLabel, fwText);

        LinuxGtkInterop.gtk_button_set_label(_inEarBtn, $"{T("In-Ear Detection")}: {T(state.QuickSettings.InEarEnabled ? "On" : "Off")}");
        SetActiveClass(_inEarBtn, state.QuickSettings.InEarEnabled);
        if (state.QuickSettings.InEarSupported) LinuxGtkInterop.gtk_widget_show(_inEarBtn); else LinuxGtkInterop.gtk_widget_hide(_inEarBtn);

        LinuxGtkInterop.gtk_button_set_label(_lowLatencyBtn, $"{T("Low Latency Mode")}: {T(state.QuickSettings.LowLatencyEnabled ? "On" : "Off")}");
        SetActiveClass(_lowLatencyBtn, state.QuickSettings.LowLatencyEnabled);
        if (state.QuickSettings.LowLatencySupported) LinuxGtkInterop.gtk_widget_show(_lowLatencyBtn); else LinuxGtkInterop.gtk_widget_hide(_lowLatencyBtn);

        var spatialName = string.IsNullOrWhiteSpace(state.QuickSettings.SpatialAudioName) ? "Off" : state.QuickSettings.SpatialAudioName;
        LinuxGtkInterop.gtk_button_set_label(_spatialBtn, $"{T("Spatial Audio")}: {T(spatialName)}");
        SetActiveClass(_spatialBtn, !string.Equals(spatialName, "Off", StringComparison.OrdinalIgnoreCase));
        if (state.QuickSettings.SpatialAudioSupported) LinuxGtkInterop.gtk_widget_show(_spatialBtn); else LinuxGtkInterop.gtk_widget_hide(_spatialBtn);

        LinuxGtkInterop.gtk_button_set_label(_dualToggleBtn, $"{T("Dual Connection")}: {T(state.QuickSettings.DualConnectEnabled ? "On" : "Off")}");
        SetActiveClass(_dualToggleBtn, state.QuickSettings.DualConnectEnabled);
        if (state.QuickSettings.DualConnectSupported) LinuxGtkInterop.gtk_widget_show(_dualToggleBtn); else LinuxGtkInterop.gtk_widget_hide(_dualToggleBtn);

        LinuxGtkInterop.gtk_button_set_label(_findBudsBtn, state.QuickSettings.IsRinging ? T("Stop sound") : T("Find Buds"));
        SetActiveClass(_findBudsBtn, state.QuickSettings.IsRinging);
        if (state.QuickSettings.FindBudsSupported) LinuxGtkInterop.gtk_widget_show(_findBudsBtn); else LinuxGtkInterop.gtk_widget_hide(_findBudsBtn);

        if (state.QuickSettings.DualConnectSupported && state.QuickSettings.DualConnectEnabled)
        {
            LinuxGtkInterop.gtk_widget_show(_dualListBox);
            RebuildDualDevices(state.QuickSettings.DualConnectDevices);
        }
        else
        {
            LinuxGtkInterop.gtk_widget_hide(_dualListBox);
            RebuildDualDevices([]);
        }
        RebuildEqModes(state.Equalizer);

        switch (_activePanel)
        {
            case ActivePanel.Quick:
                LinuxGtkInterop.gtk_widget_hide(_disconnectedCard);
                LinuxGtkInterop.gtk_widget_hide(_mainPanel);
                LinuxGtkInterop.gtk_widget_hide(_eqPanel);
                LinuxGtkInterop.gtk_widget_show(_quickPanel);
                break;
            case ActivePanel.Eq:
                LinuxGtkInterop.gtk_widget_hide(_disconnectedCard);
                LinuxGtkInterop.gtk_widget_hide(_mainPanel);
                LinuxGtkInterop.gtk_widget_hide(_quickPanel);
                LinuxGtkInterop.gtk_widget_show(_eqPanel);
                break;
            default:
                LinuxGtkInterop.gtk_widget_hide(_disconnectedCard);
                LinuxGtkInterop.gtk_widget_hide(_quickPanel);
                LinuxGtkInterop.gtk_widget_hide(_eqPanel);
                LinuxGtkInterop.gtk_widget_show(_mainPanel);
                break;
        }
    }

    /// <summary>Levels that are only the last known ones are dimmed.</summary>
    private void ShowBattery(FlyoutBatteryState battery, bool reconnecting)
    {
        UpdateBatteryCol(_leftPctLabel, _leftBar, battery.IsStereo ? battery.Stereo : battery.Left, reconnecting);
        UpdateBatteryCol(_rightPctLabel, _rightBar, battery.IsStereo ? battery.Stereo : battery.Right, reconnecting);
        if ((battery.CaseLevel ?? battery.LastCaseLevel) is { } caseLevel)
        {
            UpdateBatteryCol(_casePctLabel, _caseBar, caseLevel, reconnecting || battery.LastCaseLevel.HasValue);
            RefreshCaseAge();
            LinuxGtkInterop.gtk_widget_show(_caseBox);
        }
        else
        {
            LinuxGtkInterop.gtk_widget_hide(_caseBox);
        }
    }

    private static void UpdateBatteryCol(IntPtr pctLabel, IntPtr bar, int? pct, bool dimmed)
    {
        LinuxGtkInterop.gtk_widget_set_opacity(pctLabel, dimmed ? 0.5 : 1);
        LinuxGtkInterop.gtk_widget_set_opacity(bar, dimmed ? 0.5 : 1);
        if (pct is { } value)
        {
            var clamped = Math.Clamp(value, 0, 100);
            LinuxGtkInterop.gtk_label_set_text(pctLabel, $"{clamped}%");
            LinuxGtkInterop.gtk_progress_bar_set_fraction(bar, clamped / 100.0);
        }
        else
        {
            LinuxGtkInterop.gtk_label_set_text(pctLabel, "--%");
            LinuxGtkInterop.gtk_progress_bar_set_fraction(bar, 0);
        }
    }

    private void RebuildDualDevices(IReadOnlyList<FlyoutDualDevice> devices)
    {
        foreach (var btn in _dualDeviceButtons)
        {
            LinuxGtkInterop.gtk_container_remove(_dualListBox, btn);
        }
        _dualDeviceButtons.Clear();
        _dualDeviceDelegates.Clear();

        var connectedCount = devices.Count(d => d.IsConnected);
        foreach (var dev in devices)
        {
            var mac = dev.Mac;
            var connected = dev.IsConnected;
            var atCap = !connected && connectedCount >= 2;
            var label = atCap ? $"{dev.Name} · Limit (2/2)" : $"{dev.Name} · {T(connected ? "Connected" : "Paired")}";
            var btn = CreateButton(label, connected ? "ear-flyout-seg ear-seg-active" : "ear-flyout-seg", () =>
            {
                CommandRequested?.Invoke(new { action = "toggleDualDevice", mac, connect = !connected });
            }, _dualDeviceDelegates);
            if (atCap)
            {
                LinuxGtkInterop.gtk_widget_set_sensitive(btn, false);
            }
            LinuxGtkInterop.gtk_box_pack_start(_dualListBox, btn, false, false, 0);
            LinuxGtkInterop.gtk_widget_show(btn);
            _dualDeviceButtons.Add(btn);
        }
    }

    private void RebuildEqModes(FlyoutEqualizerState eq)
    {
        foreach (var btn in _eqButtons)
        {
            LinuxGtkInterop.gtk_container_remove(_eqButtonsBox, btn);
        }
        _eqButtons.Clear();
        _eqDelegates.Clear();

        foreach (var mode in eq.Modes)
        {
            var index = mode.Index;
            var active = mode.IsActive;
            var btn = CreateButton(T(mode.Name), active ? "ear-flyout-seg ear-seg-active" : "ear-flyout-seg", () =>
            {
                CommandRequested?.Invoke(new { action = "selectEqMode", index });
            }, _eqDelegates);
            LinuxGtkInterop.gtk_box_pack_start(_eqButtonsBox, btn, false, false, 0);
            LinuxGtkInterop.gtk_widget_show(btn);
            _eqButtons.Add(btn);
        }
    }

    private void PositionNearCursorOrWorkArea()
    {
        var display = LinuxGtkInterop.gdk_display_get_default();
        if (display == IntPtr.Zero)
        {
            return;
        }

        var cursorX = 0;
        var cursorY = 0;
        var seat = LinuxGtkInterop.gdk_display_get_default_seat(display);
        if (seat != IntPtr.Zero)
        {
            var ptr = LinuxGtkInterop.gdk_seat_get_pointer(seat);
            if (ptr != IntPtr.Zero)
            {
                LinuxGtkInterop.gdk_device_get_position(ptr, out _, out cursorX, out cursorY);
            }
        }

        var monitor = LinuxGtkInterop.gdk_display_get_monitor_at_point(display, cursorX, cursorY);
        if (monitor == IntPtr.Zero)
        {
            monitor = LinuxGtkInterop.gdk_display_get_primary_monitor(display);
        }

        if (monitor == IntPtr.Zero)
        {
            return;
        }

        LinuxGtkInterop.gdk_monitor_get_workarea(monitor, out var workArea);
        var isWayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        if (isWayland && cursorX == 0 && cursorY == 0)
        {
            // On Wayland compositors pointer coordinates are often hidden from clients; anchor cleanly top-right.
            cursorX = workArea.X + workArea.Width - 24;
            cursorY = workArea.Y + 48;
        }

        var (left, top) = TrayFlyoutPositioner.ComputePosition(
            cursorX,
            cursorY,
            FlyoutWidth,
            FlyoutApproxHeight,
            workArea.X,
            workArea.Y,
            workArea.X + workArea.Width,
            workArea.Y + workArea.Height);

        LinuxGtkInterop.gtk_window_move(_window, (int)Math.Round(left), (int)Math.Round(top));
    }

    private IntPtr CreateButton(string text, string cssClasses, Action onClick, List<Delegate>? delegateOwner = null)
    {
        var btn = LinuxGtkInterop.gtk_button_new_with_label(text);
        LinuxGtkInterop.gtk_widget_set_valign(btn, LinuxGtkInterop.GtkAlignCenter);
        foreach (var cls in cssClasses.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            AddCssClass(btn, cls);
        }

        LinuxGtkInterop.ButtonClickedCallback cb = (_, _) => onClick();
        if (delegateOwner is not null)
        {
            delegateOwner.Add(cb);
        }
        else
        {
            _pinnedDelegates.Add(cb);
        }
        LinuxGtkInterop.g_signal_connect_data(btn, "clicked", Marshal.GetFunctionPointerForDelegate(cb), IntPtr.Zero, IntPtr.Zero, 0);
        return btn;
    }

    private static void SetActiveClass(IntPtr widget, bool active)
    {
        var ctx = LinuxGtkInterop.gtk_widget_get_style_context(widget);
        if (ctx == IntPtr.Zero)
        {
            return;
        }

        if (active)
        {
            LinuxGtkInterop.gtk_style_context_add_class(ctx, "ear-seg-active");
        }
        else
        {
            LinuxGtkInterop.gtk_style_context_remove_class(ctx, "ear-seg-active");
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
