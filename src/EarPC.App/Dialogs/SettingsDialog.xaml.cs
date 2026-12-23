using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using EarPC.App.Interop;
using EarPC.App.Services;
using EarPC.Bluetooth;
using static EarPC.Bluetooth.UiText;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace EarPC.App.Dialogs;

public partial class SettingsDialog : Window
{
    private readonly AppEnvironment _environment;
    private readonly AppSettings _settings;
    private readonly ProtocolDiagnosticsLog _diagnostics;
    private readonly Action<bool>? _onThemeChanged;
    private readonly bool _initialIsLight;
    private bool _initializing;

    public SettingsDialog(
        AppEnvironment environment,
        AppSettings settings,
        ProtocolDiagnosticsLog diagnostics,
        Action<bool>? onThemeChanged = null)
    {
        _environment = environment;
        _settings = settings;
        _diagnostics = diagnostics;
        _onThemeChanged = onThemeChanged;
        _initialIsLight = settings.IsLightTheme;

        _initializing = true;
        InitializeComponent();

        SourceInitialized += (_, _) => NativeWindowChrome.ApplyThemeFrame(this, _settings.IsLightTheme);
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed &&
                e.OriginalSource is FrameworkElement fe &&
                fe is not System.Windows.Controls.TextBox &&
                fe is not System.Windows.Controls.RichTextBox)
            {
                try { DragMove(); } catch { }
            }
        };

        StartWithWindowsCheck.IsChecked = _settings.StartWithWindows;
        AutoConnectCheck.IsChecked = _settings.AutoConnectRemembered;
        CloseToTrayCheck.IsChecked = _settings.CloseToTray;
        MinimizeToTrayCheck.IsChecked = _settings.MinimizeToTray;
        CheckForUpdatesCheck.IsChecked = _settings.CheckForUpdates;
        if (!_environment.IsPortable)
        {
            // Only portable copies can replace themselves; installed ones just announce the new version.
            CheckForUpdatesCheck.Content = T("Check GitHub for updates on startup");
        }
        LowBatteryAlertsCheck.IsChecked = _settings.LowBatteryAlertsEnabled;
        LowBatteryAlertsCheck.Content = T("Notify on low battery (≤ {0}%)", _settings.LowBatteryThreshold);
        GlobalHotkeysCheck.IsChecked = _settings.GlobalHotkeysEnabled;
        PersonalSoundGuardCheck.IsChecked = _settings.PersonalSoundGuardEnabled;
        LanguageComboBox.ItemsSource = LocalizationService.SupportedLanguages;
        LanguageComboBox.SelectedItem = LocalizationService.SupportedLanguages.Contains(_settings.Language, StringComparer.OrdinalIgnoreCase)
            ? _settings.Language.ToLowerInvariant()
            : "auto";
        DarkModeRadio.IsChecked = !_settings.IsLightTheme;
        LightModeRadio.IsChecked = _settings.IsLightTheme;
        LanguageComboBox.ToolTip = T("The new language is used after the app restarts.");
        _initializing = false;

        string appVersion = AppThemeService.GetAppVersion();
        SettingsVersionText.Text = $"v{appVersion}";
        FooterVersionText.Text = $" · v{appVersion}";
        string modeLabel = _environment.IsPortable ? T("Portable") : T("Installed");
        StorageSummaryText.Text = $"{modeLabel} · v{appVersion} · {_environment.DataDirectory}";
        RefreshRememberedDeviceText();
        ApplyConsoleWrap();
        RefreshDiagnosticsText();
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }
        bool isLight = LightModeRadio.IsChecked == true;
        NativeWindowChrome.ApplyThemeFrame(this, isLight);
        _onThemeChanged?.Invoke(isLight);
        RefreshDiagnosticsText();
    }

    private void LogFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_initializing)
        {
            RefreshDiagnosticsText();
        }
    }

    private void WrapLogCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initializing)
        {
            ApplyConsoleWrap();
        }
    }

    private void ApplyConsoleWrap()
    {
        if (DiagnosticsRichTextBox is null)
        {
            return;
        }
        bool wrap = WrapLogCheck.IsChecked == true;
        DiagnosticsRichTextBox.Document.PageWidth = wrap ? double.NaN : 2200;
        DiagnosticsRichTextBox.HorizontalScrollBarVisibility = wrap
            ? System.Windows.Controls.ScrollBarVisibility.Disabled
            : System.Windows.Controls.ScrollBarVisibility.Auto;
    }

    private void RefreshRememberedDeviceText()
    {
        int count = _settings.RememberedDevices.Count;
        if (string.IsNullOrWhiteSpace(_settings.LastDeviceAddress) && count == 0)
        {
            RememberedDeviceText.Text = T("Remembered devices: None");
            ForgetDeviceButton.IsEnabled = false;
        }
        else if (!string.IsNullOrWhiteSpace(_settings.LastDeviceAddress))
        {
            string extra = count > 1 ? $" (+{count - 1})" : "";
            RememberedDeviceText.Text = T("Last: {0}", $"{_settings.LastDeviceName} ({_settings.LastDeviceAddress}){extra}");
            ForgetDeviceButton.IsEnabled = true;
        }
        else
        {
            RememberedDeviceText.Text = T("Remembered devices: {0}", count);
            ForgetDeviceButton.IsEnabled = true;
        }
    }

    private string GetActiveFilter()
    {
        if (FilterBtRadio?.IsChecked == true) return "BT";
        if (FilterWebRadio?.IsChecked == true) return "WEB";
        if (FilterErrRadio?.IsChecked == true) return "ERR";
        return "ALL";
    }

    private void RefreshDiagnosticsText()
    {
        if (DiagnosticsRichTextBox is null)
        {
            return;
        }

        bool isLight = LightModeRadio?.IsChecked == true;
        string filter = GetActiveFilter();
        var entries = _diagnostics.Snapshot();
        var filtered = entries.Where(e => filter switch
        {
            "BT" => e.Direction is "AUTH" or "OPEN" or "CLOSE" or "TX" or "RX" or "ERR",
            "WEB" => e.Direction.StartsWith("WEB", StringComparison.OrdinalIgnoreCase),
            "ERR" => e.Direction.Contains("ERR", StringComparison.OrdinalIgnoreCase),
            _ => true
        }).ToList();

        LogCountText.Text = filtered.Count == entries.Count
            ? entries.Count.ToString()
            : $"{filtered.Count}/{entries.Count}";

        var doc = new FlowDocument();
        var timeBrush = new SolidColorBrush(isLight ? Color.FromRgb(0x6B, 0x72, 0x80) : Color.FromRgb(0x68, 0x68, 0x76));
        var msgBrush = new SolidColorBrush(isLight ? Color.FromRgb(0x18, 0x18, 0x1B) : Color.FromRgb(0xD4, 0xD4, 0xDC));
        var portBrush = new SolidColorBrush(isLight ? Color.FromRgb(0x52, 0x52, 0x5B) : Color.FromRgb(0x88, 0x88, 0x98));

        if (filtered.Count == 0)
        {
            doc.Blocks.Add(new Paragraph(new Run(T("(No matching Bluetooth activity recorded yet)")))
            {
                Foreground = timeBrush,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }
        else
        {
            foreach (var entry in filtered)
            {
                var p = new Paragraph { Margin = new Thickness(0, 1, 0, 1) };
                p.Inlines.Add(new Run($"{entry.Timestamp:HH:mm:ss.fff} ") { Foreground = timeBrush });
                p.Inlines.Add(new Run($"{entry.Direction,-8}")
                {
                    Foreground = GetDirectionBrush(entry.Direction, isLight),
                    FontWeight = FontWeights.SemiBold
                });
                p.Inlines.Add(new Run($"{entry.PortId}: ") { Foreground = portBrush });
                p.Inlines.Add(new Run(entry.Summary) { Foreground = msgBrush });
                doc.Blocks.Add(p);
            }
        }

        DiagnosticsRichTextBox.Document = doc;
        DiagnosticsRichTextBox.ScrollToEnd();
    }

    private static Brush GetDirectionBrush(string direction, bool isLight)
    {
        return direction.ToUpperInvariant() switch
        {
            "AUTH" => new SolidColorBrush(isLight ? Color.FromRgb(0x15, 0x80, 0x3D) : Color.FromRgb(0x4A, 0xDE, 0x80)),
            "OPEN" => new SolidColorBrush(isLight ? Color.FromRgb(0x1D, 0x4E, 0xD8) : Color.FromRgb(0x60, 0xA5, 0xFA)),
            "CLOSE" => new SolidColorBrush(isLight ? Color.FromRgb(0x52, 0x52, 0x5B) : Color.FromRgb(0xA1, 0xA1, 0xAA)),
            "TX" => new SolidColorBrush(isLight ? Color.FromRgb(0x7E, 0x22, 0xCE) : Color.FromRgb(0xC0, 0x84, 0xFC)),
            "RX" => new SolidColorBrush(isLight ? Color.FromRgb(0x0E, 0x74, 0x90) : Color.FromRgb(0x22, 0xD3, 0xEE)),
            "ERR" or "WEB-ERR" => new SolidColorBrush(isLight ? Color.FromRgb(0xB9, 0x1C, 0x1C) : Color.FromRgb(0xF8, 0x71, 0x71)),
            "WEB-WARN" or "BAT" => new SolidColorBrush(isLight ? Color.FromRgb(0xB4, 0x53, 0x09) : Color.FromRgb(0xFB, 0xBF, 0x24)),
            _ => new SolidColorBrush(isLight ? Color.FromRgb(0x3F, 0x3F, 0x46) : Color.FromRgb(0xA1, 0xA1, 0xAA))
        };
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        _environment.EnsureDirectoriesExist();
        Process.Start(new ProcessStartInfo(_environment.DataDirectory) { UseShellExecute = true });
    }

    private void ForgetDevice_Click(object sender, RoutedEventArgs e)
    {
        _settings.ClearRememberedDevices();
        AppSettingsStore.Save(_environment, _settings);
        RefreshRememberedDeviceText();
    }

    private void RefreshLog_Click(object sender, RoutedEventArgs e) => RefreshDiagnosticsText();

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(_diagnostics.FormatAsText());
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        _diagnostics.Clear();
        RefreshDiagnosticsText();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        string lang = LanguageComboBox.SelectedItem as string ?? _settings.Language;
        UpdateStatusText.Text = LocalizationService.Get("update_checking", lang);

        var result = await UpdateChecker.CheckForUpdateAsync(AppThemeService.GetAppVersion());
        if (!result.Success)
        {
            UpdateStatusText.Text = LocalizationService.Get("update_failed", lang, result.Error ?? "error");
        }
        else if (result.UpdateAvailable && result.LatestVersion is not null)
        {
            UpdateStatusText.Text = LocalizationService.Get("update_available", lang, result.LatestVersion);
            if (_environment.IsPortable && result.DownloadUrl is not null)
            {
                await InstallUpdateAsync(result);
            }
            else if (!string.IsNullOrWhiteSpace(result.ReleaseUrl) && Uri.TryCreate(result.ReleaseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            {
                var open = System.Windows.MessageBox.Show(
                    this,
                    T("A newer version (v{0}) is available. Open the GitHub release page?", result.LatestVersion),
                    "Nothing Ear (PC) — Update Available",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (open == MessageBoxResult.Yes)
                {
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                }
            }
        }
        else
        {
            UpdateStatusText.Text = LocalizationService.Get("update_up_to_date", lang, result.CurrentVersion);
        }

        CheckUpdatesButton.IsEnabled = true;
    }

    private async Task InstallUpdateAsync(UpdateCheckResult update)
    {
        var updater = new PortableUpdater(_environment.DataDirectory);
        try
        {
            UpdateStatusText.Text = T("Downloading version {0}...", update.LatestVersion!);
            await updater.DownloadAsync(update);
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = T("The update could not be downloaded: {0}", ex.Message);
            return;
        }

        UpdateStatusText.Text = T("Version {0} is downloaded. It will be installed the next time the app starts.", update.LatestVersion!);
        if (!IsVisible || Owner is not MainWindow main || updater.FindReady(update.CurrentVersion) is not { } ready)
        {
            return;
        }
        var restart = System.Windows.MessageBox.Show(
            this,
            T("Version {0} is ready. Restart the app and install it now?", update.LatestVersion!),
            "Nothing Ear (PC)",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (restart == MessageBoxResult.Yes)
        {
            Close();
            main.RestartToUpdate(ready);
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        _settings.AutoConnectRemembered = AutoConnectCheck.IsChecked == true;
        _settings.CloseToTray = CloseToTrayCheck.IsChecked == true;
        _settings.MinimizeToTray = MinimizeToTrayCheck.IsChecked == true;
        _settings.CheckForUpdates = CheckForUpdatesCheck.IsChecked == true;
        _settings.LowBatteryAlertsEnabled = LowBatteryAlertsCheck.IsChecked == true;
        _settings.GlobalHotkeysEnabled = GlobalHotkeysCheck.IsChecked == true;
        _settings.PersonalSoundGuardEnabled = PersonalSoundGuardCheck.IsChecked == true;
        _settings.Language = LanguageComboBox.SelectedItem as string ?? "auto";
        _settings.Theme = LightModeRadio.IsChecked == true ? "light" : "dark";
        AppSettingsStore.Save(_environment, _settings);
        WindowsStartupService.Sync(_settings.StartWithWindows, Environment.ProcessPath, _environment.IsPortable);
        DialogResult = true;
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (LightModeRadio.IsChecked == true != _initialIsLight)
        {
            _onThemeChanged?.Invoke(_initialIsLight);
        }
        DialogResult = false;
        Close();
    }
}
