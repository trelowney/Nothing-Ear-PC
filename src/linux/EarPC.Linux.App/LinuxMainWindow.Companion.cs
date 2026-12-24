using System.Text;
using System.Text.Json;
using EarPC.Bluetooth;
using EarPC.Linux.App.Dialogs;
using EarPC.Linux.App.Interop;
using EarPC.Linux.Core;
using static EarPC.Bluetooth.UiText;

namespace EarPC.Linux.App;

/// <summary>Program profiles, shortcuts, personal sound guard, update checks and the page that edits them.</summary>
internal sealed partial class LinuxMainWindow : ICompanionHost
{
    private void InitializeAutomation()
    {
        _automation = new HeadphoneAutomation(
            _settings,
            SendCommandAsync,
            (message, warning) => TrySendDesktopNotification("Nothing Ear (PC)", message, warning),
            SaveSettings,
            (source, message) => _diagnostics.Record("SYS", source, message));
        _automation.WorkingConnectionLost += () => _connectionMonitor?.RetryAtOnce();
        _companionPage = new CompanionPage(
            _appEnv, _settings, _diagnostics, _automation, LinuxDesktopBridgeHelpers.GetAppVersion(), this);
    }

    private void OnEverySecond()
    {
        if (_automation is null || _isShuttingDown || _forceExit)
        {
            return;
        }
        string? active = _x11?.GetActiveProcess() is { } pid && pid != Environment.ProcessId
            ? LinuxProgramMonitor.GetProgramName(pid)
            : null;
        _ = _automation.FollowProgramsAsync(active, () => LinuxProgramMonitor.GetRunningPrograms(), ActiveWindowKnown);
        _ = _automation.WatchPersonalSoundAsync();
        if (_shortDrop.HasExpired(DateTimeOffset.UtcNow))
        {
            ShowFlyoutState(FlyoutState.Disconnected);
        }
        if (_flyoutWindow is { IsVisible: true })
        {
            _volume?.Refresh();
            _flyoutWindow.RefreshCaseAge();
        }

        if (_settings.CheckForUpdates && !_updateOffered && DateTime.UtcNow >= _nextUpdateCheckUtc)
        {
            _nextUpdateCheckUtc = DateTime.UtcNow.AddHours(24);
            _ = CheckForUpdatesAsync(askedByUser: false);
        }
    }

    private async Task RunShortcutActionAsync(string action)
    {
        if (_automation is not null && !await _automation.RunActionAsync(action) && action == HotkeyActions.ToggleFlyout)
        {
            _flyoutWindow?.ToggleNearCursor(_settings.IsLightTheme);
        }
    }

    private void ApplyShortcuts()
    {
        var refused = _x11?.SetShortcuts(_settings.GlobalHotkeysEnabled, _settings.Hotkeys) ?? [];
        if (refused.Count > 0)
        {
            string message = T("Another program already uses: {0}", string.Join(", ", refused));
            _diagnostics.Record("SYS", "hotkeys", message);
            TrySendDesktopNotification("Nothing Ear (PC)", message, urgent: true);
        }
    }

    private async Task ReportPersonalSoundAsync(bool changedByUser, bool enabled)
    {
        string? address = Volatile.Read(ref _activeBluetoothAddress) ?? _settings.LastDeviceAddress;
        bool ldac = _blueZTransport is not null && await _blueZTransport.UsesLdacAsync(address).ConfigureAwait(false);
        MarshalToGtk(() => _automation?.PersonalSoundReported(changedByUser, enabled, ldac));
    }

    private void SavePlacement()
    {
        _placement?.Track();
        if (_placement?.Current is { } bounds && bounds != _settings.MainWindowBounds)
        {
            _settings.MainWindowBounds = bounds;
            SaveSettings();
        }
    }

    // ---- Updates: packages are installed by the user, so the app offers the release page. ----

    private Task CheckForUpdatesNowAsync()
    {
        LinuxGtkInterop.gtk_button_set_label(_versionButton, LocalizationService.Get("update_checking", _settings.Language));
        LinuxGtkInterop.gtk_widget_set_sensitive(_versionButton, false);
        return CheckForUpdatesAsync(askedByUser: true);
    }

    private async Task CheckForUpdatesAsync(bool askedByUser)
    {
        string current = LinuxDesktopBridgeHelpers.GetAppVersion();
        var result = await UpdateChecker.CheckForUpdateAsync(current).ConfigureAwait(false);
        MarshalToGtk(() =>
        {
            LinuxGtkInterop.gtk_button_set_label(_versionButton, $"v{current}");
            LinuxGtkInterop.gtk_widget_set_sensitive(_versionButton, true);
            if (result is { Success: true, UpdateAvailable: true, LatestVersion: { } latest })
            {
                _diagnostics.Record("UPD", "github", LocalizationService.Get("update_available", _settings.Language, latest));
                _updateOffered = true;
                if (ShowMessage(T("A newer version (v{0}) is available. Open the GitHub release page?", latest), question: true))
                {
                    OpenExternalUrl(result.ReleaseUrl);
                }
            }
            else if (askedByUser)
            {
                ShowMessage(result.Success
                    ? LocalizationService.Get("update_up_to_date", _settings.Language, result.CurrentVersion)
                    : LocalizationService.Get("update_failed", _settings.Language, result.Error ?? "error"), question: false);
            }
        });
    }

    private bool ShowMessage(string text, bool question)
    {
        bool visible = _window != IntPtr.Zero && LinuxGtkInterop.gtk_widget_get_visible(_window);
        var dialog = LinuxGtkInterop.gtk_message_dialog_new(
            visible ? _window : IntPtr.Zero,
            LinuxGtkInterop.GtkDialogModal,
            LinuxGtkInterop.GtkMessageInfo,
            question ? LinuxGtkInterop.GtkButtonsYesNo : LinuxGtkInterop.GtkButtonsOk,
            "%s",
            text);
        LinuxGtkInterop.gtk_window_set_title(dialog, "Nothing Ear (PC)");
        AddCssClass(dialog, _settings.IsLightTheme ? "ear-light" : "ear-dark");
        AddCssClass(dialog, "ear-picker-window");
        int response = LinuxGtkInterop.gtk_dialog_run(dialog);
        LinuxGtkInterop.gtk_widget_destroy(dialog);
        return response == LinuxGtkInterop.GtkResponseYes;
    }

    // ---- Companion page ----

    private void OpenCompanion(string view)
    {
        if (_companionWindow is not null)
        {
            _companionWindow.Present();
            return;
        }
        string shim = _assetRouter.TryGetEmbeddedResource("desktop-ui/linux-bridge-shim.js", out var bytes) ? Encoding.UTF8.GetString(bytes) : "";
        // Release the shortcuts so they can be typed into the editor.
        _x11?.SetShortcuts(false, _settings.Hotkeys);
        _companionWindow = new LinuxCompanionWindow(
            _window, _webContext, view, T("Profiles & Shortcuts"),
            CompanionPage.BuildBootstrapScript(shim, _settings.IsLightTheme), _settings.IsLightTheme,
            Program.ShouldUseSoftwareWebKitCompositing(),
            OnCompanionMessage,
            () =>
            {
                _companionWindow = null;
                ApplyShortcuts();
            });
    }

    private void OnCompanionMessage(string json)
    {
        try
        {
            using var message = JsonDocument.Parse(json);
            if (message.RootElement.TryGetProperty("type", out var type) && type.GetString() == "companion")
            {
                _companionPage?.Handle(message.RootElement);
            }
        }
        catch (Exception ex)
        {
            _diagnostics.Record("ERR", "companion", ex.Message);
        }
    }

    public string Platform => "linux";
    public bool ActiveWindowKnown => _x11 is not null;
    public bool ShortcutsSupported => _x11 is not null;
    public string Command => _appEnv.IsPortable ? Environment.ProcessPath ?? "./NothingEarPC" : "nothing-ear-pc";
    public IEnumerable<string> RunningPrograms() => LinuxProgramMonitor.GetUserPrograms();
    public void SaveSettings() => AppSettingsStore.Save(_appEnv, _settings);
    public void RunScript(string view, string script) => _companionWindow?.RunScript(script);

    public Task SendCommandAsync(object command)
    {
        EvaluateJavaScript($"window.earDesktop?.executeFlyoutCommand({JsonSerializer.Serialize(command)});");
        return Task.CompletedTask;
    }

    public string? ChooseFile(bool save, string suggestedName)
    {
        var dialog = LinuxGtkInterop.gtk_file_chooser_native_new(
            "Nothing Ear (PC)", _companionWindow?.Handle ?? _window, save ? 1 : 0, IntPtr.Zero, IntPtr.Zero);
        try
        {
            if (save)
            {
                LinuxGtkInterop.gtk_file_chooser_set_current_name(dialog, suggestedName);
                LinuxGtkInterop.gtk_file_chooser_set_do_overwrite_confirmation(dialog, 1);
            }
            if (LinuxGtkInterop.gtk_native_dialog_run(dialog) != LinuxGtkInterop.GtkResponseAccept)
            {
                return null;
            }
            var name = LinuxGtkInterop.gtk_file_chooser_get_filename(dialog);
            string? path = System.Runtime.InteropServices.Marshal.PtrToStringUTF8(name);
            LinuxGtkInterop.g_free(name);
            return path;
        }
        finally
        {
            LinuxGtkInterop.g_object_unref(dialog);
        }
    }

    public void OnAction(string view, string action, JsonElement message)
    {
        if (action is "close" or "profilesSaved")
        {
            // The page is still inside its own message, so let it finish first.
            MarshalToGtk(() => _companionWindow?.Close());
        }
    }
}
