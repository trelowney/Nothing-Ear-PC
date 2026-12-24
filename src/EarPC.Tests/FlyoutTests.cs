using System.Text.Json;
using System.Windows;
using EarPC.App.Dialogs;
using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class FlyoutTests
{
    [Fact]
    public void FlyoutState_DeserializesFromJsPayload()
    {
        const string json = """
        {
          "isConnected": true,
          "deviceName": "CMF Buds 2",
          "modelBase": "B179",
          "firmware": "1.0.1.52",
          "battery": { "isStereo": false, "left": 75, "right": null, "caseLevel": 60, "stereo": null },
          "anc": { "supported": true, "hasTransparency": true, "hasStrength": true, "hasMid": true, "hasAdaptive": true, "mode": "on", "strength": "high" },
          "bass": { "supported": true, "enabled": true, "threeStage": false, "level": 5, "minLevel": 1, "maxLevel": 5 },
          "quickSettings": {
            "inEarSupported": true, "inEarEnabled": false,
            "lowLatencySupported": true, "lowLatencyEnabled": false,
            "spatialAudioSupported": true, "spatialAudioIndex": 0, "spatialAudioName": "Off",
            "spatialAudioOptions": [{ "index": 0, "name": "Off" }, { "index": 1, "name": "Fixed" }],
            "dualConnectSupported": true, "dualConnectEnabled": true,
            "dualConnectDevices": [
              { "mac": "11:22:33:44:55:66", "name": "This PC", "isConnected": true, "isSelf": true },
              { "mac": "AA:BB:CC:DD:EE:FF", "name": "Nothing Phone (2)", "isConnected": true, "isSelf": false }
            ],
            "findBudsSupported": true, "isRinging": false
          },
          "equalizer": {
            "supported": true,
            "modes": [
              { "index": 0, "name": "Balanced", "isActive": true },
              { "index": 1, "name": "More Bass", "isActive": false }
            ]
          }
        }
        """;

        FlyoutState? state = JsonSerializer.Deserialize<FlyoutState>(json);

        Assert.NotNull(state);
        Assert.True(state.IsConnected);
        Assert.Equal("CMF Buds 2", state.DeviceName);
        Assert.Equal(75, state.Battery.Left);
        Assert.Null(state.Battery.Right);
        Assert.Equal("on", state.Anc.Mode);
        Assert.Equal("high", state.Anc.Strength);
        Assert.Equal(5, state.Bass.Level);
        Assert.Equal(2, state.QuickSettings.DualConnectDevices.Count);
        Assert.Equal(2, state.Equalizer.Modes.Count);
        Assert.True(state.Equalizer.Modes[0].IsActive);
    }

    [Fact]
    public void TrayFlyoutPositioner_ClampsWithinBottomRightWorkArea()
    {
        (double left, double top) = TrayFlyoutPositioner.ComputePosition(
            anchorX: 1850,
            anchorY: 1055,
            flyoutWidth: 352,
            flyoutHeight: 480,
            workLeft: 0,
            workTop: 0,
            workRight: 1920,
            workBottom: 1032);

        Assert.Equal(1920 - 352 - 12, left);
        Assert.Equal(1032 - 480 - 12, top);
    }

    [Fact]
    public void TrayFlyoutPositioner_HandlesTopTaskbarAndLeftEdge()
    {
        (double left, double top) = TrayFlyoutPositioner.ComputePosition(
            anchorX: 10,
            anchorY: 15,
            flyoutWidth: 352,
            flyoutHeight: 480,
            workLeft: 0,
            workTop: 48,
            workRight: 1920,
            workBottom: 1080);

        Assert.Equal(12, left);
        Assert.Equal(48 + 12, top);
    }

    [Fact]
    public void TrayFlyoutWindow_RendersAllThreeViewsAndAppliesState()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new TrayFlyoutWindow();
                try
                {
                    Assert.Equal(Visibility.Visible, window.MainPanelView.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.QuickSettingsPanelView.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.EqualizerPanelView.Visibility);

                    var state = new FlyoutState(
                        IsConnected: true,
                        DeviceName: "Nothing Ear",
                        ModelBase: "B171",
                        Firmware: "1.0.1.54",
                        Battery: new FlyoutBatteryState(false, 85, 90, 75, null),
                        Anc: new FlyoutAncState(true, true, true, true, true, "on", "high"),
                        Bass: new FlyoutBassState(true, true, false, 3, 1, 5),
                        QuickSettings: new FlyoutQuickSettingsState(
                            true, true,
                            true, false,
                            true, 1, "Fixed", [new FlyoutOption(0, "Off"), new FlyoutOption(1, "Fixed")],
                            true, true,
                            [
                                new FlyoutDualDevice("11:22:33:44:55:66", "This PC", true, true),
                                new FlyoutDualDevice("AA:BB:CC:DD:EE:FF", "Nothing Phone (2)", false, false)
                            ],
                            true, false),
                        Equalizer: new FlyoutEqualizerState(true,
                        [
                            new FlyoutEqMode(0, "Balanced", false),
                            new FlyoutEqMode(1, "More Bass", true),
                            new FlyoutEqMode(2, "More Treble", false),
                            new FlyoutEqMode(3, "Voice", false)
                        ]));

                    window.UpdateState(state);

                    Assert.Equal("Nothing Ear", window.HeaderDeviceName.Text);
                    Assert.Equal("Connected", window.HeaderStatusText.Text);
                    Assert.Equal("85%", window.LeftBatText.Text);
                    Assert.Equal("90%", window.RightBatText.Text);
                    Assert.Equal("75%", window.CaseBatText.Text);
                    Assert.Equal("Level 3", window.BassLevelLabel.Text);
                    Assert.Equal("1.0.1.54", window.QsFirmwareText.Text);
                    Assert.Equal(4, window.EqModesItemsControl.Items.Count);
                    Assert.Equal(2, window.DualDevicesItemsControl.Items.Count);

                    window.UpdateState(FlyoutState.Disconnected with { DeviceName = "Nothing Ear", Battery = state.Battery, IsReconnecting = true });
                    Assert.Equal(("Nothing Ear", "Reconnecting..."), (window.HeaderDeviceName.Text, window.HeaderStatusText.Text));
                    Assert.Equal(("85%", "90%", 0.5), (window.LeftBatText.Text, window.RightBatText.Text, window.EarbudsBatteryGrid.Opacity));
                    Assert.Equal((Visibility.Visible, Visibility.Collapsed), (window.EarbudsBatteryGrid.Visibility, window.DisconnectedBatteryPanel.Visibility));
                    Assert.False(window.AncOnBtn.IsEnabled);
                    window.UpdateState(FlyoutState.Disconnected);
                    Assert.Equal(("Disconnected", Visibility.Visible), (window.HeaderStatusText.Text, window.DisconnectedBatteryPanel.Visibility));
                    window.UpdateState(state);
                    Assert.Equal(1.0, window.EarbudsBatteryGrid.Opacity);

                    window.ShowQuickSettingsView();
                    Assert.Equal(Visibility.Collapsed, window.MainPanelView.Visibility);
                    Assert.Equal(Visibility.Visible, window.QuickSettingsPanelView.Visibility);

                    Rect work = SystemParameters.WorkArea;
                    Assert.True(window.MaxHeight <= work.Height);
                    Assert.True(window.Top >= work.Top);
                    double effectiveHeight = Math.Min(window.MaxHeight, window.DesiredSize.Height > 0 ? window.DesiredSize.Height : 440);
                    Assert.True(window.Top + effectiveHeight <= work.Bottom + 0.01);

                    window.ShowEqualizerView();
                    Assert.Equal(Visibility.Collapsed, window.QuickSettingsPanelView.Visibility);
                    Assert.Equal(Visibility.Visible, window.EqualizerPanelView.Visibility);

                    window.ShowMainView();
                    Assert.Equal(Visibility.Visible, window.MainPanelView.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.EqualizerPanelView.Visibility);

                    window.ApplyTheme(isLight: true, animate: false);
                    Assert.Equal(0.0, window.FlyoutDarkLogoImg.Opacity);
                    Assert.Equal(1.0, window.FlyoutLightLogoImg.Opacity);
                    Assert.Equal("\uE708", window.FlyoutThemeToggleIcon.Text);
                    var headerFg = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.HeaderDeviceName.Foreground);
                    var authorFg = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.FlyoutCreditAuthorText.Foreground);
                    Assert.True(headerFg.Color.R < 80, $"Expected dark header text in Light mode, got {headerFg.Color} (IsFrozen={headerFg.IsFrozen})");
                    Assert.True(authorFg.Color.R < 80, $"Expected dark author text in Light mode, got {authorFg.Color} (IsFrozen={authorFg.IsFrozen})");

                    window.ApplyTheme(isLight: false, animate: false);
                    Assert.Equal(1.0, window.FlyoutDarkLogoImg.Opacity);
                    Assert.Equal(0.0, window.FlyoutLightLogoImg.Opacity);
                    Assert.Equal("\uE706", window.FlyoutThemeToggleIcon.Text);
                    var darkHeaderFg = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.HeaderDeviceName.Foreground);
                    Assert.True(darkHeaderFg.Color.R > 200, $"Expected light header text in Dark mode, got {darkHeaderFg.Color}");
                }
                finally
                {
                    window.Close();
                }
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(threadEx);
    }

    [Fact]
    public void TrayFlyoutWindow_AnimatedThemeSwitchBackToDarkUpdatesAllResourceBrushesCleanly()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var window = new TrayFlyoutWindow();
                try
                {
                    // Case A: App starts in Light Mode while flyout is hidden, then user shows flyout and switches back to Dark Mode!
                    window.ApplyTheme(isLight: true, animate: false);
                    window.Show();
                    window.UpdateLayout();
                    AssertLightBrushes(window);
                    window.ApplyTheme(isLight: false, animate: true);
                    PumpDispatcher(400);

                    AssertDarkBrushes(window);

                    // Case B: Mid-animation reversal (Light started -> immediately reversed to Dark -> shown)
                    window.ApplyTheme(isLight: true, animate: true);
                    window.ApplyTheme(isLight: false, animate: true);
                    PumpDispatcher(400);

                    AssertDarkBrushes(window);

                    // Case C: Toggled to Light then Dark WHILE HIDDEN (e.g. from MainWindow/SettingsDialog)
                    window.Hide();
                    window.ApplyTheme(isLight: true, animate: true);
                    window.ApplyTheme(isLight: false, animate: true);
                    window.Show();
                    PumpDispatcher(400);

                    AssertDarkBrushes(window);

                    // Case D: Back to Light animated while shown and verify version footer text
                    window.ApplyTheme(isLight: true, animate: true);
                    PumpDispatcher(400);
                    AssertLightBrushes(window);
                    Assert.Contains("v2.4.0", window.FlyoutVersionText.Text, StringComparison.Ordinal);
                }
                finally
                {
                    window.Close();
                }
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(threadEx);
    }

    private static void AssertLightBrushes(TrayFlyoutWindow window)
    {
        var primary = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.HeaderDeviceName.Foreground);
        var bat = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.LeftBatText.Foreground);
        var author = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.FlyoutCreditAuthorText.Foreground);
        var eqIcon = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.EqualizerNavBtn.Foreground);
        var secondary = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.Resources["FlyoutTextSecondaryBrush"]);
        var btnBg = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.Resources["FlyoutBtnBgBrush"]);
        var bg = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.Resources["FlyoutBgBrush"]);

        Assert.True(bg.Color.R > 220, $"FlyoutBgBrush stayed dark: {bg.Color}");
        Assert.True(primary.Color.R < 60, $"HeaderDeviceName.Foreground stayed light: {primary.Color}");
        Assert.True(bat.Color.R < 60, $"LeftBatText.Foreground stayed light: {bat.Color}");
        Assert.True(author.Color.R < 60, $"FlyoutCreditAuthorText.Foreground stayed light: {author.Color}");
        Assert.True(eqIcon.Color.R < 110, $"EqualizerNavBtn.Foreground stayed light: {eqIcon.Color}");
        Assert.True(secondary.Color.R < 90, $"FlyoutTextSecondaryBrush stayed light: {secondary.Color}");
        Assert.True(btnBg.Color.R > 210, $"FlyoutBtnBgBrush stayed dark: {btnBg.Color}");
    }

    private static void AssertDarkBrushes(TrayFlyoutWindow window)
    {
        var primary = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.HeaderDeviceName.Foreground);
        var bat = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.LeftBatText.Foreground);
        var author = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.FlyoutCreditAuthorText.Foreground);
        var eqIcon = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.EqualizerNavBtn.Foreground);
        var secondary = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.Resources["FlyoutTextSecondaryBrush"]);
        var btnBg = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.Resources["FlyoutBtnBgBrush"]);
        var bg = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.Resources["FlyoutBgBrush"]);

        Assert.True(bg.Color.R < 40, $"FlyoutBgBrush unexpected: {bg.Color}");
        Assert.True(primary.Color.R > 200, $"HeaderDeviceName.Foreground stayed dark: {primary.Color}");
        Assert.True(bat.Color.R > 200, $"LeftBatText.Foreground stayed dark: {bat.Color}");
        Assert.True(author.Color.R > 200, $"FlyoutCreditAuthorText.Foreground stayed dark: {author.Color}");
        Assert.True(eqIcon.Color.R > 130, $"EqualizerNavBtn.Foreground stayed dark: {eqIcon.Color}");
        Assert.True(secondary.Color.R > 180, $"FlyoutTextSecondaryBrush stayed dark: {secondary.Color}");
        Assert.True(btnBg.Color.R < 50, $"FlyoutBtnBgBrush stayed light: {btnBg.Color}");
    }

    private static void PumpDispatcher(int ms)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(ms)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
}

