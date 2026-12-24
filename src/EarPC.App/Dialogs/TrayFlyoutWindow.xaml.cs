using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using EarPC.App.Services;
using EarPC.Bluetooth;
using static EarPC.Bluetooth.UiText;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace EarPC.App.Dialogs;

public partial class TrayFlyoutWindow : Window
{
    private readonly SolidColorBrush _tileIdleBg = new(Color.FromRgb(0x1C, 0x1C, 0x21));
    private readonly SolidColorBrush _tileIdleBorder = new(Color.FromRgb(0x2B, 0x2B, 0x32));
    private readonly SolidColorBrush _tileActiveBg = new(Color.FromRgb(0xF4, 0xF4, 0xF5));
    private readonly SolidColorBrush _tileActiveBorder = new(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private readonly SolidColorBrush _textLight = new(Color.FromRgb(0xF4, 0xF4, 0xF5));
    private readonly SolidColorBrush _textMuted = new(Color.FromRgb(0xA1, 0xA1, 0xAA));
    private readonly SolidColorBrush _textDark = new(Color.FromRgb(0x09, 0x09, 0x0B));
    private readonly SolidColorBrush _textDarkMuted = new(Color.FromRgb(0x52, 0x52, 0x5B));
    private readonly SolidColorBrush _iconBoxIdle = new(Color.FromRgb(0x27, 0x27, 0x2E));
    private readonly SolidColorBrush _iconBoxActive = new(Color.FromRgb(0xE4, 0xE4, 0xE7));
    private readonly SolidColorBrush _statusConnectedFg = new(Color.FromRgb(0x4A, 0xDE, 0x80));
    private readonly SolidColorBrush _ringActiveBg = new(Color.FromRgb(0x7F, 0x1D, 0x1D));
    private readonly SolidColorBrush _ringActiveBorder = new(Color.FromRgb(0xD7, 0x19, 0x21));
    private readonly SolidColorBrush _segmentActiveBg = new(Color.FromRgb(0x2C, 0x2C, 0x34));
    private readonly SolidColorBrush _dualConnectedBg = new(Color.FromArgb(45, 74, 222, 128));

    private FlyoutState _state = FlyoutState.Disconnected;
    private bool _isSyncingUi;
    private bool _isLightTheme;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private bool _hasAnchor;
    private System.Drawing.Point _lastCursorPx;
    private double _lastAnchorX;
    private double _lastAnchorY;
    private bool _isRepositioning;
    private DispatcherTimer? _bassDebounceTimer;
    private int _pendingBassLevel;
    private readonly DispatcherTimer _volumeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private VolumeState? _volume;
    private long _volumeTouchedAt = -VolumeQuietMs;
    private const int VolumeQuietMs = 700;

    public event Action<object>? CommandRequested;
    /// <summary>Raised when the panel opens and every second while it is visible.</summary>
    public event Action? VolumeRefreshRequested;
    public event Action<int>? VolumeChangeRequested;
    public event Action<bool>? MuteChangeRequested;
    public event Action? OpenMainWindowRequested;
    public event Action? ProjectPageRequested;
    public event Action? QuitRequested;
    public event Action? ThemeToggleRequested;

    public TrayFlyoutWindow()
    {
        InitializeComponent();
        FlyoutDarkLogoImg.Source = AppThemeService.LoadEmbeddedPngBitmap("dark_mode.png");
        FlyoutLightLogoImg.Source = AppThemeService.LoadEmbeddedPngBitmap("light_mode.png");

        Deactivated += (_, _) =>
        {
            _lastDeactivatedUtc = DateTime.UtcNow;
            Hide();
        };
        SizeChanged += (_, _) =>
        {
            if (IsVisible && !_isRepositioning)
            {
                RepositionWithinWorkArea();
            }
        };

        _volumeTimer.Tick += (_, _) =>
        {
            VolumeRefreshRequested?.Invoke();
            CaseBatTitle.Text = CaseBatteryMemory.Title(_state.Battery, DateTimeOffset.UtcNow);
        };
        IsVisibleChanged += (_, _) =>
        {
            _volumeTimer.IsEnabled = IsVisible;
            if (IsVisible)
            {
                CaseBatTitle.Text = CaseBatteryMemory.Title(_state.Battery, DateTimeOffset.UtcNow);
                VolumeRefreshRequested?.Invoke();
            }
        };

        FlyoutVersionText.Text = $" · v{AppThemeService.GetAppVersion()}";
        ApplyTheme(isLight: false, animate: false);
        ApplyState(_state);
    }

    private A2dpStatus? _audio;

    private string HeaderStatus(FlyoutState state) =>
        state.IsReconnecting ? T("Reconnecting...") : !state.IsConnected ? T("Disconnected") : _audio is null ? T("Connected") : _audio.Summary;

    /// <summary>Shows the live codec and bitrate in place of "Connected" while audio is streaming.</summary>
    public void UpdateAudio(A2dpStatus? audio)
    {
        _audio = audio;
        HeaderStatusText.Text = HeaderStatus(_state);
        HeaderStatusText.ToolTip = audio?.Details;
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

    private void ShowVolume(VolumeState? volume)
    {
        _volume = volume;
        VolumeSection.Visibility = volume is null ? Visibility.Collapsed : Visibility.Visible;
        if (volume is null)
        {
            return;
        }
        bool wasSyncing = _isSyncingUi;
        _isSyncingUi = true;
        // Only a real difference, so that a drag is not rounded under the user's hand.
        if ((int)Math.Round(VolumeSlider.Value) != volume.Percent)
        {
            VolumeSlider.Value = volume.Percent;
        }
        _isSyncingUi = wasSyncing;
        VolumeLabel.Text = volume.Muted ? T("Muted") : $"{volume.Percent}%";
        VolumeMuteBtn.Background = volume.Muted ? _tileActiveBg : _tileIdleBg;
        VolumeMuteBtn.BorderBrush = volume.Muted ? _tileActiveBorder : _tileIdleBorder;
        VolumeMuteIcon.Foreground = volume.Muted ? _textDark : _textLight;
        VolumeMuteIcon.Text = volume.Muted ? "\uE74F" : volume.Percent switch { 0 => "\uE992", < 34 => "\uE993", < 67 => "\uE994", _ => "\uE995" };
        string action = T(volume.Muted ? "Unmute" : "Mute");
        VolumeMuteBtn.ToolTip = action;
        System.Windows.Automation.AutomationProperties.SetName(VolumeMuteBtn, action);
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int percent = (int)Math.Round(e.NewValue);
        if (_isSyncingUi || _volume is null || percent == _volume.Percent)
        {
            return;
        }
        _volumeTouchedAt = Environment.TickCount64;
        ShowVolume(new VolumeState(percent, _volume.Muted && percent == 0));
        VolumeChangeRequested?.Invoke(percent);
    }

    private void VolumeSlider_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        VolumeSlider.Value = Math.Round(VolumeSlider.Value) + Math.Sign(e.Delta) * VolumeSlider.SmallChange;
        e.Handled = true;
    }

    private void VolumeMute_Click(object sender, RoutedEventArgs e)
    {
        if (_volume is null)
        {
            return;
        }
        _volumeTouchedAt = Environment.TickCount64;
        ShowVolume(_volume with { Muted = !_volume.Muted });
        MuteChangeRequested?.Invoke(_volume.Muted);
    }

    public void UpdateState(FlyoutState state)
    {
        _state = state ?? FlyoutState.Disconnected;
        ApplyState(_state);
    }

    public void ApplyTheme(bool isLight, bool animate = true)
    {
        _isLightTheme = isLight;
        bool effectiveAnimate = animate && IsVisible;

        var resourceMap = new Dictionary<string, (Color Dark, Color Light)>
        {
            ["FlyoutBgBrush"] = (Color.FromRgb(0x10, 0x10, 0x14), Color.FromRgb(0xF8, 0xF9, 0xFB)),
            ["FlyoutBorderBrush"] = (Color.FromRgb(0x2E, 0x2E, 0x38), Color.FromRgb(0xDA, 0xDC, 0xE5)),
            ["FlyoutCardBgBrush"] = (Color.FromRgb(0x18, 0x18, 0x1E), Color.FromRgb(0xFF, 0xFF, 0xFF)),
            ["FlyoutCardBorderBrush"] = (Color.FromRgb(0x29, 0x29, 0x33), Color.FromRgb(0xE4, 0xE6, 0xEE)),
            ["FlyoutBtnBgBrush"] = (Color.FromRgb(0x1E, 0x1E, 0x25), Color.FromRgb(0xEC, 0xEE, 0xF3)),
            ["FlyoutBtnHoverBgBrush"] = (Color.FromRgb(0x2A, 0x2A, 0x33), Color.FromRgb(0xE0, 0xE2, 0xEA)),
            ["FlyoutBtnBorderBrush"] = (Color.FromRgb(0x34, 0x34, 0x40), Color.FromRgb(0xD2, 0xD5, 0xDF)),
            ["FlyoutSeparatorBrush"] = (Color.FromRgb(0x26, 0x26, 0x2F), Color.FromRgb(0xE4, 0xE6, 0xEE)),
            ["FlyoutTextPrimaryBrush"] = (Color.FromRgb(0xF4, 0xF4, 0xF5), Color.FromRgb(0x11, 0x11, 0x14)),
            ["FlyoutTextSecondaryBrush"] = (Color.FromRgb(0xD4, 0xD4, 0xD8), Color.FromRgb(0x3F, 0x3F, 0x46)),
            ["FlyoutTextMutedBrush"] = (Color.FromRgb(0xA1, 0xA1, 0xAA), Color.FromRgb(0x52, 0x52, 0x5B)),
            ["FlyoutTileIdleBgBrush"] = (Color.FromRgb(0x1A, 0x1A, 0x20), Color.FromRgb(0xEF, 0xF0, 0xF5)),
            ["FlyoutTileIdleBorderBrush"] = (Color.FromRgb(0x2B, 0x2B, 0x34), Color.FromRgb(0xDD, 0xDF, 0xE7)),
            ["FlyoutTileHoverBorderBrush"] = (Color.FromRgb(0x4A, 0x4A, 0x58), Color.FromRgb(0x9E, 0xA2, 0xB0)),
            ["FlyoutIconIdleFgBrush"] = (Color.FromRgb(0xA1, 0xA1, 0xAA), Color.FromRgb(0x52, 0x52, 0x5B)),
            ["FlyoutIconHoverBgBrush"] = (Color.FromRgb(0x25, 0x25, 0x2D), Color.FromRgb(0xE3, 0xE5, 0xEC)),
            ["FlyoutIconHoverFgBrush"] = (Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0x11, 0x11, 0x14)),
            ["FlyoutAccentBgBrush"] = (Color.FromRgb(0xF4, 0xF4, 0xF5), Color.FromRgb(0x11, 0x11, 0x14)),
            ["FlyoutAccentFgBrush"] = (Color.FromRgb(0x09, 0x09, 0x0B), Color.FromRgb(0xFF, 0xFF, 0xFF)),
            ["FlyoutBarTrackBrush"] = (Color.FromRgb(0x2E, 0x2E, 0x38), Color.FromRgb(0xD5, 0xD7, 0xE0)),
            ["FlyoutStatusFgBrush"] = (Color.FromRgb(0x4A, 0xDE, 0x80), Color.FromRgb(0x15, 0x80, 0x3D))
        };

        AppThemeService.AnimateResourceBrushes(Resources, resourceMap, isLight, effectiveAnimate);

        AppThemeService.AnimateBrush(_tileIdleBg, isLight ? Color.FromRgb(0xEF, 0xEF, 0xF4) : Color.FromRgb(0x1C, 0x1C, 0x21), effectiveAnimate);
        AppThemeService.AnimateBrush(_tileIdleBorder, isLight ? Color.FromRgb(0xDD, 0xDD, 0xE4) : Color.FromRgb(0x2B, 0x2B, 0x32), effectiveAnimate);
        AppThemeService.AnimateBrush(_tileActiveBg, isLight ? Color.FromRgb(0x18, 0x18, 0x1B) : Color.FromRgb(0xF4, 0xF4, 0xF5), effectiveAnimate);
        AppThemeService.AnimateBrush(_tileActiveBorder, isLight ? Color.FromRgb(0x18, 0x18, 0x1B) : Color.FromRgb(0xFF, 0xFF, 0xFF), effectiveAnimate);
        AppThemeService.AnimateBrush(_textLight, isLight ? Color.FromRgb(0x18, 0x18, 0x1B) : Color.FromRgb(0xF4, 0xF4, 0xF5), effectiveAnimate);
        AppThemeService.AnimateBrush(_textMuted, isLight ? Color.FromRgb(0x52, 0x52, 0x5B) : Color.FromRgb(0xA1, 0xA1, 0xAA), effectiveAnimate);
        AppThemeService.AnimateBrush(_textDark, isLight ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x09, 0x09, 0x0B), effectiveAnimate);
        AppThemeService.AnimateBrush(_textDarkMuted, isLight ? Color.FromRgb(0xD4, 0xD4, 0xD8) : Color.FromRgb(0x52, 0x52, 0x5B), effectiveAnimate);
        AppThemeService.AnimateBrush(_iconBoxIdle, isLight ? Color.FromRgb(0xE2, 0xE2, 0xEA) : Color.FromRgb(0x27, 0x27, 0x2E), effectiveAnimate);
        AppThemeService.AnimateBrush(_iconBoxActive, isLight ? Color.FromRgb(0x2E, 0x2E, 0x36) : Color.FromRgb(0xE4, 0xE4, 0xE7), effectiveAnimate);
        AppThemeService.AnimateBrush(_statusConnectedFg, isLight ? Color.FromRgb(0x15, 0x80, 0x3D) : Color.FromRgb(0x4A, 0xDE, 0x80), effectiveAnimate);
        AppThemeService.AnimateBrush(_ringActiveBg, isLight ? Color.FromRgb(0xDC, 0x26, 0x26) : Color.FromRgb(0x7F, 0x1D, 0x1D), effectiveAnimate);
        AppThemeService.AnimateBrush(_ringActiveBorder, Color.FromRgb(0xD7, 0x19, 0x21), effectiveAnimate);
        AppThemeService.AnimateBrush(_segmentActiveBg, isLight ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x2C, 0x2C, 0x34), effectiveAnimate);
        AppThemeService.AnimateBrush(_dualConnectedBg, isLight ? Color.FromArgb(40, 22, 163, 74) : Color.FromArgb(45, 74, 222, 128), effectiveAnimate);

        AppThemeService.CrossFadeIconPair(FlyoutDarkLogoImg, FlyoutLightLogoImg, isLight, effectiveAnimate);
        FlyoutThemeToggleIcon.Text = isLight ? "\uE708" : "\uE706";
        FlyoutThemeToggleBtn.ToolTip = T(isLight ? "Switch to Dark Mode" : "Switch to Light Mode");
        ApplyState(_state);
    }

    public void ToggleNearCursor()
    {
        if (IsVisible)
        {
            Hide();
            return;
        }

        // Ignore click that immediately caused Deactivated -> Hide within the last 250ms
        if ((DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 250)
        {
            return;
        }

        ShowMainView();
        ShowAtWorkAreaAnchor();
    }

    private void ShowAtWorkAreaAnchor()
    {
        System.Drawing.Point cursor = System.Windows.Forms.Control.MousePosition;
        _lastCursorPx = cursor;
        var dpi = VisualTreeHelper.GetDpi(this);
        double dpiScaleX = dpi.DpiScaleX > 0 ? 1.0 / dpi.DpiScaleX : 1.0;
        double dpiScaleY = dpi.DpiScaleY > 0 ? 1.0 / dpi.DpiScaleY : 1.0;

        _lastAnchorX = cursor.X * dpiScaleX;
        _lastAnchorY = cursor.Y * dpiScaleY;
        _hasAnchor = true;

        RepositionWithinWorkArea();
        AnimateShellEnter();
        Show();
        Activate();

        // First Show() or cross-monitor move may change DPI; re-anchor with target monitor DPI.
        var createdSource = PresentationSource.FromVisual(this);
        if (createdSource?.CompositionTarget is { } target)
        {
            double newX = cursor.X * target.TransformFromDevice.M11;
            double newY = cursor.Y * target.TransformFromDevice.M22;
            if (Math.Abs(newX - _lastAnchorX) > 1.0 || Math.Abs(newY - _lastAnchorY) > 1.0)
            {
                _lastAnchorX = newX;
                _lastAnchorY = newY;
                RepositionWithinWorkArea();
            }
        }
    }

    internal void RepositionWithinWorkArea()
    {
        if (_isRepositioning)
        {
            return;
        }

        _isRepositioning = true;
        try
        {
            var source = PresentationSource.FromVisual(this);
            double pxToDipX = source?.CompositionTarget?.TransformFromDevice.M11 ?? (1.0 / Math.Max(0.5, VisualTreeHelper.GetDpi(this).DpiScaleX));
            double pxToDipY = source?.CompositionTarget?.TransformFromDevice.M22 ?? (1.0 / Math.Max(0.5, VisualTreeHelper.GetDpi(this).DpiScaleY));

            Rect work;
            if (_hasAnchor)
            {
                var wa = System.Windows.Forms.Screen.FromPoint(_lastCursorPx).WorkingArea;
                work = new Rect(wa.Left * pxToDipX, wa.Top * pxToDipY, wa.Width * pxToDipX, wa.Height * pxToDipY);
            }
            else
            {
                work = SystemParameters.WorkArea;
            }

            MaxHeight = Math.Max(320, work.Height - 24);
            UpdateLayout();

            double width = ActualWidth > 0 ? ActualWidth : Width;
            double measuredHeight = ActualHeight > 0
                ? ActualHeight
                : (DesiredSize.Height > 0 ? Math.Min(MaxHeight, DesiredSize.Height) : 440);
            double height = Math.Min(MaxHeight, measuredHeight);

            double anchorX = _hasAnchor ? _lastAnchorX : work.Right - 12;
            double anchorY = _hasAnchor ? _lastAnchorY : work.Bottom - 12;

            (double left, double top) = TrayFlyoutPositioner.ComputePosition(
                anchorX, anchorY,
                width, height,
                work.Left, work.Top, work.Right, work.Bottom);

            Left = left;
            Top = top;
        }
        finally
        {
            _isRepositioning = false;
        }
    }

    private void ApplyState(FlyoutState s)
    {
        _isSyncingUi = true;
        try
        {
            HeaderDeviceName.Text = string.IsNullOrWhiteSpace(s.DeviceName) ? "Nothing Ear (PC)" : s.DeviceName;
            HeaderStatusText.Text = HeaderStatus(s);
            HeaderStatusText.Foreground = s.IsConnected ? _statusConnectedFg : _textMuted;

            // Battery card; after a short drop it keeps the last known levels.
            EarbudsBatteryGrid.Opacity = StereoBatteryPanel.Opacity = s.IsReconnecting ? 0.5 : 1;
            if (!s.IsConnected && !s.IsReconnecting)
            {
                DisconnectedBatteryPanel.Visibility = Visibility.Visible;
                EarbudsBatteryGrid.Visibility = Visibility.Collapsed;
                StereoBatteryPanel.Visibility = Visibility.Collapsed;
            }
            else if (s.Battery.IsStereo)
            {
                DisconnectedBatteryPanel.Visibility = Visibility.Collapsed;
                EarbudsBatteryGrid.Visibility = Visibility.Collapsed;
                StereoBatteryPanel.Visibility = Visibility.Visible;
                StereoBatText.Text = s.Battery.Stereo.HasValue ? $"{s.Battery.Stereo}%" : "—";
                StereoBatBar.Value = s.Battery.Stereo ?? 0;
            }
            else
            {
                DisconnectedBatteryPanel.Visibility = Visibility.Collapsed;
                StereoBatteryPanel.Visibility = Visibility.Collapsed;
                EarbudsBatteryGrid.Visibility = Visibility.Visible;

                LeftBatText.Text = s.Battery.Left.HasValue ? $"{s.Battery.Left}%" : "—";
                LeftBatBar.Value = s.Battery.Left ?? 0;
                RightBatText.Text = s.Battery.Right.HasValue ? $"{s.Battery.Right}%" : "—";
                RightBatBar.Value = s.Battery.Right ?? 0;
                int? caseLevel = s.Battery.CaseLevel ?? s.Battery.LastCaseLevel;
                CaseBatText.Text = caseLevel.HasValue ? $"{caseLevel}%" : "—";
                CaseBatBar.Value = caseLevel ?? 0;
                CaseBatText.Opacity = CaseBatBar.Opacity = s.Battery.LastCaseLevel.HasValue ? 0.5 : 1;
                CaseBatTitle.Text = CaseBatteryMemory.Title(s.Battery, DateTimeOffset.UtcNow);
            }

            // Noise Control
            bool showAnc = !s.IsConnected || s.Anc.Supported;
            AncSection.Visibility = showAnc ? Visibility.Visible : Visibility.Collapsed;
            AncOnBtn.IsEnabled = s.IsConnected && s.Anc.Supported;
            AncTransBtn.IsEnabled = s.IsConnected && s.Anc.Supported && s.Anc.HasTransparency;
            AncOffBtn.IsEnabled = s.IsConnected && s.Anc.Supported;

            ApplyTileSelection(AncOnBtn, AncOnIcon, AncOnLabel, s.IsConnected && s.Anc.Mode == "on");
            ApplyTileSelection(AncTransBtn, AncTransIcon, AncTransLabel, s.IsConnected && s.Anc.Mode == "transparency");
            ApplyTileSelection(AncOffBtn, AncOffIcon, AncOffLabel, s.IsConnected && s.Anc.Mode == "off");

            // Intensity
            bool showIntensity = s.IsConnected && s.Anc.Supported && s.Anc.HasStrength && s.Anc.Mode == "on";
            IntensitySection.Visibility = showIntensity ? Visibility.Visible : Visibility.Collapsed;
            if (showIntensity)
            {
                IntLowBtn.IsEnabled = true;
                IntMidBtn.IsEnabled = s.Anc.HasMid;
                IntHighBtn.IsEnabled = true;
                IntAutoBtn.IsEnabled = s.Anc.HasAdaptive;

                ApplySegmentSelection(IntLowBtn, IntLowText, s.Anc.Strength == "low");
                ApplySegmentSelection(IntMidBtn, IntMidText, s.Anc.Strength == "mid");
                ApplySegmentSelection(IntHighBtn, IntHighText, s.Anc.Strength == "high");
                ApplySegmentSelection(IntAutoBtn, IntAutoText, s.Anc.Strength == "adaptive");
            }

            // Bass Enhance
            bool showBass = s.IsConnected && s.Bass.Supported;
            BassSection.Visibility = showBass ? Visibility.Visible : Visibility.Collapsed;
            if (showBass)
            {
                BassToggleBtn.IsEnabled = true;
                BassToggleBtn.Background = s.Bass.Enabled ? _tileActiveBg : _tileIdleBg;
                BassToggleBtn.BorderBrush = s.Bass.Enabled ? _tileActiveBorder : _tileIdleBorder;
                BassToggleIcon.Foreground = s.Bass.Enabled ? _textDark : _textLight;

                BassSlider.Minimum = s.Bass.MinLevel;
                BassSlider.Maximum = s.Bass.MaxLevel;
                BassSlider.Value = Math.Clamp(s.Bass.Level, s.Bass.MinLevel, s.Bass.MaxLevel);
                BassSlider.IsEnabled = s.Bass.Enabled || s.Bass.ThreeStage;
                BassLevelLabel.Text = s.Bass.Enabled ? T("Level {0}", s.Bass.Level) : T("Off");
            }

            // Quick Settings View
            FlyoutQuickSettingsState qs = s.QuickSettings;
            ApplyQuickTile(QsInEarBtn, QsInEarIconBox, QsInEarIcon, QsInEarTitle, QsInEarSub,
                enabled: s.IsConnected && qs.InEarSupported,
                active: qs.InEarEnabled,
                subText: qs.InEarEnabled ? T("On") : T("Off"));

            ApplyQuickTile(QsLowLatencyBtn, QsLowLatencyIconBox, QsLowLatencyIcon, QsLowLatencyTitle, QsLowLatencySub,
                enabled: s.IsConnected && qs.LowLatencySupported,
                active: qs.LowLatencyEnabled,
                subText: qs.LowLatencyEnabled ? T("On") : T("Off"));

            ApplyQuickTile(QsSpatialBtn, QsSpatialIconBox, QsSpatialIcon, QsSpatialTitle, QsSpatialSub,
                enabled: s.IsConnected && qs.SpatialAudioSupported,
                active: qs.SpatialAudioIndex > 0,
                subText: qs.SpatialAudioSupported ? T(qs.SpatialAudioName) : T("Off"));

            int connectedDualCount = qs.DualConnectDevices.Count(d => d.IsConnected);
            string dualSub = !qs.DualConnectEnabled
                ? T("Off")
                : qs.DualConnectDevices.Count > 0 ? T("{0} of 2 connected", connectedDualCount) : T("On");

            ApplyQuickTile(QsDualBtn, QsDualIconBox, QsDualIcon, QsDualTitle, QsDualSub,
                enabled: s.IsConnected && qs.DualConnectSupported,
                active: qs.DualConnectEnabled,
                subText: dualSub);

            QsFindBtn.IsEnabled = s.IsConnected && qs.FindBudsSupported;
            QsFindBtn.Background = qs.IsRinging ? _ringActiveBg : _tileIdleBg;
            QsFindBtn.BorderBrush = qs.IsRinging ? _ringActiveBorder : _tileIdleBorder;
            QsFindIconBox.Background = qs.IsRinging ? _ringActiveBorder : _iconBoxIdle;
            QsFindIcon.Foreground = qs.IsRinging && _isLightTheme ? _textDark : _textLight;
            QsFindTitle.Foreground = qs.IsRinging && _isLightTheme ? _textDark : _textLight;
            QsFindSub.Foreground = qs.IsRinging && _isLightTheme ? _textDarkMuted : _textMuted;
            QsFindSub.Text = T(qs.IsRinging ? "Stop sound" : "Play sound");

            DualDevicesSection.Visibility = s.IsConnected && qs.DualConnectSupported && qs.DualConnectEnabled
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (DualDevicesSection.Visibility == Visibility.Visible)
            {
                DualCountText.Text = T("{0} of 2 connected", connectedDualCount);
                bool atCap = connectedDualCount >= 2;
                var items = qs.DualConnectDevices
                    .Select(d => new DualDeviceItemVm(d, atCap, _dualConnectedBg, _iconBoxIdle, _statusConnectedFg, _textMuted))
                    .ToList();
                DualDevicesItemsControl.ItemsSource = items;
                DualEmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                DualCapHint.Visibility = atCap ? Visibility.Visible : Visibility.Collapsed;
            }

            QsFirmwareText.Text = string.IsNullOrWhiteSpace(s.Firmware) ? "—" : s.Firmware;
            QsAppVersionText.Text = T("App version {0}", AppThemeService.GetAppVersion());

            // Equalizer View
            var eqItems = s.Equalizer.Modes
                .Select(m => new EqModeItemVm(m, _tileActiveBg, _tileIdleBg, _tileActiveBorder, _tileIdleBorder, _textDark, _textLight))
                .ToList();
            EqModesItemsControl.ItemsSource = eqItems;
            bool hasEq = s.IsConnected && eqItems.Count > 0;
            EqModesItemsControl.Visibility = hasEq ? Visibility.Visible : Visibility.Collapsed;
            EqEmptyText.Visibility = hasEq ? Visibility.Collapsed : Visibility.Visible;
            EqSubtitleText.Text = hasEq
                ? $"{s.DeviceName} · {T("Select an equalizer preset")}"
                : T("Connect a supported device to switch equalizer modes.");
        }
        finally
        {
            _isSyncingUi = false;
        }
    }

    private void ApplyTileSelection(System.Windows.Controls.Button btn, System.Windows.Controls.TextBlock icon, System.Windows.Controls.TextBlock label, bool active)
    {
        btn.Background = active ? _tileActiveBg : _tileIdleBg;
        btn.BorderBrush = active ? _tileActiveBorder : _tileIdleBorder;
        icon.Foreground = active ? _textDark : _textLight;
        label.Foreground = active ? _textDark : _textLight;
    }

    private void ApplySegmentSelection(System.Windows.Controls.Button btn, System.Windows.Controls.TextBlock label, bool active)
    {
        btn.Background = active ? _segmentActiveBg : System.Windows.Media.Brushes.Transparent;
        label.Foreground = active ? _statusConnectedFg : _textMuted;
        label.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void ApplyQuickTile(
        System.Windows.Controls.Button btn,
        System.Windows.Controls.Border iconBox,
        System.Windows.Controls.TextBlock icon,
        System.Windows.Controls.TextBlock title,
        System.Windows.Controls.TextBlock sub,
        bool enabled,
        bool active,
        string subText)
    {
        btn.IsEnabled = enabled;
        btn.Background = active ? _tileActiveBg : _tileIdleBg;
        btn.BorderBrush = active ? _tileActiveBorder : _tileIdleBorder;
        iconBox.Background = active ? _iconBoxActive : _iconBoxIdle;
        icon.Foreground = active ? _textDark : _textLight;
        title.Foreground = active ? _textDark : _textLight;
        sub.Foreground = active ? _textDarkMuted : _textMuted;
        sub.Text = subText;
    }

    private void AnimateShellEnter()
    {
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        FlyoutShellBorder.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease });
        FlyoutShellTranslate.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(10.0, 0.0, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease });
    }

    private static void AnimatePanelIn(UIElement panel, double offsetX)
    {
        if (panel.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            panel.RenderTransform = tt;
        }
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        panel.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        tt.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(offsetX, 0.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
    }

    internal void ShowMainView()
    {
        MainPanelView.Visibility = Visibility.Visible;
        QuickSettingsPanelView.Visibility = Visibility.Collapsed;
        EqualizerPanelView.Visibility = Visibility.Collapsed;
        AnimatePanelIn(MainPanelView, -12.0);
        FlyoutScrollViewer.ScrollToHome();
        RepositionWithinWorkArea();
    }

    internal void ShowQuickSettingsView()
    {
        MainPanelView.Visibility = Visibility.Collapsed;
        EqualizerPanelView.Visibility = Visibility.Collapsed;
        QuickSettingsPanelView.Visibility = Visibility.Visible;
        AnimatePanelIn(QuickSettingsPanelView, 14.0);
        FlyoutScrollViewer.ScrollToHome();
        RepositionWithinWorkArea();
        if (_state.IsConnected && _state.QuickSettings.DualConnectSupported && _state.QuickSettings.DualConnectEnabled)
        {
            CommandRequested?.Invoke(new { action = "refreshDualDevices" });
        }
    }

    internal void ShowEqualizerView()
    {
        MainPanelView.Visibility = Visibility.Collapsed;
        QuickSettingsPanelView.Visibility = Visibility.Collapsed;
        EqualizerPanelView.Visibility = Visibility.Visible;
        AnimatePanelIn(EqualizerPanelView, 14.0);
        FlyoutScrollViewer.ScrollToHome();
        RepositionWithinWorkArea();
    }

    private void OpenQuickSettingsView_Click(object sender, RoutedEventArgs e) => ShowQuickSettingsView();

    private void OpenEqualizerView_Click(object sender, RoutedEventArgs e) => ShowEqualizerView();

    private void BackToMainView_Click(object sender, RoutedEventArgs e) => ShowMainView();

    private void FlyoutThemeToggle_Click(object sender, RoutedEventArgs e) => ThemeToggleRequested?.Invoke();

    private void OpenMainApp_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenMainWindowRequested?.Invoke();
    }

    private void ProjectPage_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        ProjectPageRequested?.Invoke();
    }

    private void QuitApp_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        QuitRequested?.Invoke();
    }

    private void AncOn_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "setAncMode", mode = "on" });
    private void AncTransparency_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "setAncMode", mode = "transparency" });
    private void AncOff_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "setAncMode", mode = "off" });

    private void IntLow_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "setAncStrength", strength = "low" });
    private void IntMid_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "setAncStrength", strength = "mid" });
    private void IntHigh_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "setAncStrength", strength = "high" });
    private void IntAuto_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "setAncStrength", strength = "adaptive" });

    private void BassToggle_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "toggleBassEnhance" });

    private void BassSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isSyncingUi || !_state.IsConnected)
        {
            return;
        }
        int level = (int)Math.Round(e.NewValue);
        BassLevelLabel.Text = T("Level {0}", level);
        _pendingBassLevel = level;
        if (_bassDebounceTimer is null)
        {
            _bassDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _bassDebounceTimer.Tick += (_, _) =>
            {
                _bassDebounceTimer.Stop();
                if (_state.IsConnected)
                {
                    CommandRequested?.Invoke(new { action = "setBassLevel", level = _pendingBassLevel });
                }
            };
        }
        _bassDebounceTimer.Stop();
        _bassDebounceTimer.Start();
    }

    private void QsInEar_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "toggleInEar" });
    private void QsLowLatency_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "toggleLowLatency" });
    private void QsSpatial_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "cycleSpatialAudio" });
    private void QsDual_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "toggleDualConnect" });
    private void QsFind_Click(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(new { action = "toggleFindBuds" });

    private void DualDeviceRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DualDeviceItemVm vm })
        {
            CommandRequested?.Invoke(new { action = "toggleDualDevice", mac = vm.Mac, connect = !vm.IsConnected });
        }
    }

    private void EqModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: EqModeItemVm vm })
        {
            CommandRequested?.Invoke(new { action = "selectEqMode", index = vm.Index });
        }
    }

    private sealed class DualDeviceItemVm
    {
        public DualDeviceItemVm(FlyoutDualDevice device, bool atCap, Brush connectedBg, Brush idleBg, Brush connectedFg, Brush mutedFg)
        {
            Mac = device.Mac;
            Name = T(device.Name);
            IsConnected = device.IsConnected;
            CanToggle = device.IsConnected || !atCap;
            StatusText = device.IsConnected
                ? T(device.IsSelf ? "This PC · Connected" : "Connected")
                : T("Not connected");
            IconGlyph = device.IsSelf ? "\uE7F8" : "\uE702";
            IconBg = device.IsConnected ? connectedBg : idleBg;
            IconFg = device.IsConnected ? connectedFg : mutedFg;
        }

        public string Mac { get; }
        public string Name { get; }
        public bool IsConnected { get; }
        public bool CanToggle { get; }
        public string StatusText { get; }
        public string IconGlyph { get; }
        public Brush IconBg { get; }
        public Brush IconFg { get; }
    }

    private sealed class EqModeItemVm
    {
        public EqModeItemVm(FlyoutEqMode mode, Brush activeBg, Brush idleBg, Brush activeBorder, Brush idleBorder, Brush textActive, Brush textIdle)
        {
            Index = mode.Index;
            Name = mode.Name;
            IsActive = mode.IsActive;
            CardBg = mode.IsActive ? activeBg : idleBg;
            CardBorder = mode.IsActive ? activeBorder : idleBorder;
            LabelFg = mode.IsActive ? textActive : textIdle;
            LabelWeight = mode.IsActive ? FontWeights.Bold : FontWeights.Normal;
            DotVisibility = mode.IsActive ? Visibility.Visible : Visibility.Collapsed;
        }

        public int Index { get; }
        public string Name { get; }
        public bool IsActive { get; }
        public Brush CardBg { get; }
        public Brush CardBorder { get; }
        public Brush LabelFg { get; }
        public FontWeight LabelWeight { get; }
        public Visibility DotVisibility { get; }
    }
}
