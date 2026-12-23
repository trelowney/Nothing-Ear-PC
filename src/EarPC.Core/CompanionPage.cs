using System.Text.Json;

namespace EarPC.Bluetooth;

/// <summary>What the Linux and macOS apps provide to the shared profiles, settings and panel pages.</summary>
public interface ICompanionHost
{
    /// <summary>"linux" or "macos".</summary>
    string Platform { get; }
    bool ActiveWindowKnown { get; }
    bool ShortcutsSupported { get; }
    string Command { get; }
    IEnumerable<string> RunningPrograms();
    /// <summary>Lets the user choose a file; null when they cancel.</summary>
    string? ChooseFile(bool save, string suggestedName);
    Task SendCommandAsync(object command);
    void RunScript(string view, string script);
    void SaveSettings();
    /// <summary>Handles "close", "profilesSaved", "settingsSaved" and the plain buttons of the pages.</summary>
    void OnAction(string view, string action, JsonElement message);
}

/// <summary>The logic behind companion.html. Call from the UI thread.</summary>
public sealed class CompanionPage(
    AppEnvironment environment, AppSettings settings, ProtocolDiagnosticsLog log,
    HeadphoneAutomation automation, string version, ICompanionHost host)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class ProfilesData
    {
        public bool AppProfilesEnabled { get; set; }
        public bool GlobalHotkeysEnabled { get; set; }
        public List<AppProfile>? AppProfiles { get; set; }
        public List<EqProfile>? EqProfiles { get; set; }
        public Dictionary<string, string>? Hotkeys { get; set; }
    }

    private sealed class SettingsData
    {
        public string? Theme { get; set; }
        public string? Language { get; set; }
        public bool StartWithWindows { get; set; }
        public bool AutoConnectRemembered { get; set; }
        public bool CloseToTray { get; set; }
        public bool PersonalSoundGuardEnabled { get; set; }
        public bool LowBatteryAlertsEnabled { get; set; }
        public bool CheckForUpdates { get; set; }
    }

    public static string BuildBootstrapScript(string shim, bool lightTheme) =>
        $"{shim}\nwindow.__earInitialTheme = \"{(lightTheme ? "light" : "dark")}\";\nwindow.__earStrings = {JsonSerializer.Serialize(UiText.Strings)};";

    public void Load(string view) => Call(view, "load", view switch
    {
        "profiles" => ProfilesState(),
        "settings" => SettingsState(),
        _ => new { version, state = automation.State }
    });

    /// <summary>Null hides the slider: the headphones are not a sound output of this computer.</summary>
    public void ShowVolume(VolumeState? volume) =>
        Call("panel", "volume", new { available = volume is not null, percent = volume?.Percent ?? 0, muted = volume?.Muted ?? false });

    public void ShowStatus(string view, string text) => Call(view, "status", text);

    public void Handle(JsonElement message)
    {
        string view = message.GetProperty("view").GetString() ?? "";
        string action = message.GetProperty("action").GetString() ?? "";
        switch (action)
        {
            case "ready":
                Load(view);
                break;
            case "saveProfiles":
                SaveProfiles(message.GetProperty("data"));
                host.OnAction(view, "profilesSaved", message);
                break;
            case "saveSettings":
                SaveSettings(message.GetProperty("data"));
                host.OnAction(view, "settingsSaved", message);
                break;
            case "command":
                _ = host.SendCommandAsync(message.GetProperty("command").Clone());
                break;
            case "tryEq":
                TryEq(view, message.GetProperty("bands").Deserialize<List<EqBand>>(Json));
                break;
            case "readEq":
                if (automation.State.IsConnected && EqProfileFormat.Normalize(automation.State.Equalizer.AdvancedBands) is { } bands)
                {
                    Call(view, "bands", bands, UiText.T("Loaded the equalizer stored in the headphones."));
                }
                else
                {
                    ShowStatus(view, UiText.T("Headphones with the advanced equalizer are not connected."));
                }
                break;
            case "importEq":
                ImportEq(view);
                break;
            case "exportEq":
                ExportEq(view, message.GetProperty("profiles").Deserialize<List<EqProfile>>(Json) ?? []);
                break;
            case "refreshLog":
                Call(view, "log", log.FormatAsText());
                break;
            case "clearLog":
                log.Clear();
                Call(view, "log", "");
                break;
            case "forgetDevices":
                settings.ClearRememberedDevices();
                host.SaveSettings();
                Load(view);
                host.OnAction(view, action, message);
                break;
            default:
                host.OnAction(view, action, message);
                break;
        }
    }

    private object ProfilesState()
    {
        FlyoutEqualizerState eq = automation.State.Equalizer;
        return new
        {
            platform = host.Platform,
            activeWindowKnown = host.ActiveWindowKnown,
            shortcutsSupported = host.ShortcutsSupported,
            command = host.Command,
            appProfilesEnabled = settings.AppProfilesEnabled,
            globalHotkeysEnabled = settings.GlobalHotkeysEnabled,
            profiles = settings.AppProfiles,
            eqProfiles = settings.EqProfiles.Select(q => new
            {
                q.Id, q.Name, bands = EqProfileFormat.Normalize(q.Bands) ?? EqProfileFormat.FlatBands()
            }),
            hotkeys = HotkeyActions.All.ToDictionary(a => a.Id, a => HotkeyActions.Resolve(settings.Hotkeys, a.Id)),
            actions = HotkeyActions.All.Select(a => new { id = a.Id, label = a.Label, @default = a.Default }),
            presets = eq.Modes.Count > 0
                ? eq.Modes.Where(m => m.Index != eq.AdvancedIndex).ToList()
                : new[] { "Balanced", "More Bass", "More Treble", "Voice", "Custom" }.Select((n, i) => new FlyoutEqMode(i, n, false)).ToList(),
            programs = host.RunningPrograms().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)
        };
    }

    private object SettingsState() => new
    {
        theme = settings.FollowsSystemTheme ? "system" : settings.IsLightTheme ? "light" : "dark",
        language = LocalizationService.ResolveLanguage(settings.Language),
        languages = LocalizationService.LanguageNames.Select(l => new[] { l.Key, l.Value }),
        startWithWindows = settings.StartWithWindows,
        autoConnectRemembered = settings.AutoConnectRemembered,
        closeToTray = settings.CloseToTray,
        personalSoundGuardEnabled = settings.PersonalSoundGuardEnabled,
        lowBatteryAlertsEnabled = settings.LowBatteryAlertsEnabled,
        checkForUpdates = settings.CheckForUpdates,
        about = $"v{version} · {UiText.T(environment.IsPortable ? "Portable" : "Installed")} · " +
                (settings.LastDeviceName is { Length: > 0 } last ? UiText.T("Last: {0}", last) : UiText.T("Remembered devices: None")),
        hasDevices = settings.RememberedDevices.Count > 0 || settings.LastDeviceAddress is not null,
        log = log.FormatAsText()
    };

    private void SaveProfiles(JsonElement data)
    {
        ProfilesData saved = data.Deserialize<ProfilesData>(Json) ?? new ProfilesData();
        settings.AppProfilesEnabled = saved.AppProfilesEnabled;
        settings.GlobalHotkeysEnabled = saved.GlobalHotkeysEnabled;
        settings.AppProfiles = saved.AppProfiles ?? [];
        settings.EqProfiles = saved.EqProfiles ?? [];
        settings.Hotkeys = saved.Hotkeys ?? [];
        automation.ProfilesChanged();
        host.SaveSettings();
    }

    private void SaveSettings(JsonElement data)
    {
        SettingsData saved = data.Deserialize<SettingsData>(Json) ?? new SettingsData();
        settings.Theme = saved.Theme is "light" or "dark" ? saved.Theme : "system";
        settings.Language = LocalizationService.ResolveLanguage(saved.Language);
        settings.StartWithWindows = saved.StartWithWindows;
        settings.AutoConnectRemembered = saved.AutoConnectRemembered;
        settings.CloseToTray = saved.CloseToTray;
        settings.PersonalSoundGuardEnabled = saved.PersonalSoundGuardEnabled;
        settings.LowBatteryAlertsEnabled = saved.LowBatteryAlertsEnabled;
        settings.CheckForUpdates = saved.CheckForUpdates;
        host.SaveSettings();
    }

    private void TryEq(string view, List<EqBand>? wanted)
    {
        if (automation.State is not { IsConnected: true, Equalizer.AdvancedIndex: int advanced } || EqProfileFormat.Normalize(wanted) is not { } bands)
        {
            ShowStatus(view, UiText.T("Headphones with the advanced equalizer are not connected."));
            return;
        }
        foreach (object command in new HeadphoneSettings(null, null, null, new EqTarget(advanced, bands)).ToCommands())
        {
            _ = host.SendCommandAsync(command);
        }
        ShowStatus(view, UiText.T("Sent to the headphones."));
    }

    private void ImportEq(string view)
    {
        if (host.ChooseFile(false, "") is not { } path)
        {
            return;
        }
        try
        {
            if (EqProfileFormat.TryImport(File.ReadAllText(path), out List<EqProfile> imported))
            {
                Call(view, "imported", imported, UiText.T("Imported profiles: {0}", imported.Count));
            }
            else
            {
                ShowStatus(view, UiText.T("This file is not a valid EQ profile export."));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus(view, UiText.T("The file could not be opened or saved: {0}", ex.Message));
        }
    }

    private void ExportEq(string view, List<EqProfile> profiles)
    {
        if (host.ChooseFile(true, "nothing-ear-eq.json") is not { } path)
        {
            return;
        }
        try
        {
            File.WriteAllText(path, EqProfileFormat.Export(profiles));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus(view, UiText.T("The file could not be opened or saved: {0}", ex.Message));
        }
    }

    private void Call(string view, string function, params object[] args) =>
        host.RunScript(view, $"window.companion?.{function}({string.Join(", ", args.Select(a => JsonSerializer.Serialize(a, a.GetType(), Json)))});");
}
