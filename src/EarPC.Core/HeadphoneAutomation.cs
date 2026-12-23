namespace EarPC.Bluetooth;

/// <summary>
/// The parts of the app that act on their own and are the same on every system: program profiles, the personal sound
/// guard and shortcut actions. The host reports what it sees and must always call this from its UI thread.
/// </summary>
public sealed class HeadphoneAutomation(
    AppSettings settings,
    Func<object, Task> send,
    Action<string, bool> notify,
    Action save,
    Action<string, string> record,
    Func<DateTime>? utcNow = null)
{
    private readonly AppProfileController _profiles = new();
    private readonly Func<DateTime> _utcNow = utcNow ?? (() => DateTime.UtcNow);
    private PersonalSoundGuard? _guard;
    private DateTime? _connectedSince;
    private DateTime _nextPersonalSoundRead;
    private string? _candidateProgram;
    private string? _activeProgram;

    public FlyoutState State { get; private set; } = FlyoutState.Disconnected;

    /// <summary>A connection that had worked is gone, so the host should reconnect without waiting.</summary>
    public event Action? WorkingConnectionLost;

    public void UpdateState(FlyoutState state)
    {
        State = state;
        if (!state.IsConnected)
        {
            bool worked = _connectedSince is { } since && _utcNow() - since > TimeSpan.FromSeconds(10);
            _connectedSince = null;
            if (worked)
            {
                WorkingConnectionLost?.Invoke();
            }
        }
        else if (_connectedSince is null)
        {
            _connectedSince = _utcNow();
            _profiles.Invalidate();
            _guard?.Reset();
            _nextPersonalSoundRead = _utcNow().AddSeconds(4);
        }
    }

    /// <summary>Applies the current program profile again, for example after profiles were edited.</summary>
    public void ProfilesChanged() => _profiles.Invalidate();

    /// <summary>
    /// Call once a second. <paramref name="activeProgram"/> is null while unknown or while this app itself is active.
    /// Where the system does not reveal the active window, pass <paramref name="activeProgramKnown"/> as false:
    /// profiles for an active window then apply while the program is running.
    /// </summary>
    public async Task FollowProgramsAsync(
        string? activeProgram, Func<IReadOnlySet<string>> runningPrograms, bool activeProgramKnown = true)
    {
        // Follow the active window even while disconnected, so the right profile applies on connect.
        // A window must stay active for two checks, which ignores quick Alt+Tab passes.
        if (activeProgram is not null)
        {
            if (string.Equals(activeProgram, _candidateProgram, StringComparison.OrdinalIgnoreCase))
            {
                _activeProgram = activeProgram;
            }
            _candidateProgram = activeProgram;
        }
        else if (activeProgramKnown && _activeProgram is { } last && _profiles.HasPendingRestore && !runningPrograms().Contains(last))
        {
            // The program was closed and nothing else took its place, only this app or an empty desktop.
            _activeProgram = _candidateProgram = null;
        }

        // Right after connecting the page still shows defaults; wait until real values were read.
        if (_connectedSince is not { } since || (_utcNow() - since).TotalSeconds < 3)
        {
            return;
        }

        AppProfile? match = null;
        if (settings.AppProfilesEnabled && settings.AppProfiles.Count > 0)
        {
            bool needsRunning = settings.AppProfiles.Any(p =>
                p.Enabled && (p.Trigger == AppProfile.TriggerRunning || !activeProgramKnown));
            match = AppProfile.FindMatch(
                settings.AppProfiles, _activeProgram, needsRunning ? runningPrograms() : new HashSet<string>(), activeProgramKnown);
        }
        await ApplyProfileAsync(match);
    }

    /// <summary>Hands back settings changed by a program profile. Returns whether anything had to be sent.</summary>
    public async Task<bool> RestoreBeforeExitAsync()
    {
        if (!State.IsConnected || !_profiles.HasPendingRestore)
        {
            return false;
        }
        await ApplyProfileAsync(null);
        return true;
    }

    private async Task ApplyProfileAsync(AppProfile? profile)
    {
        string? previousId = _profiles.ActiveProfileId;
        HeadphoneSettings wanted = profile is null
            ? HeadphoneSettings.Nothing
            : HeadphoneSettings.FromProfile(profile, settings.EqProfiles, State);
        HeadphoneSettings change = _profiles.Evaluate(
            profile?.Id, wanted, HeadphoneSettings.FromState(State), $"{State.ModelBase}|{State.DeviceName}");
        if (previousId != profile?.Id)
        {
            record("profile", profile is null ? "No program profile active." : $"Program profile: {profile.Name}");
        }
        foreach (object command in change.ToCommands())
        {
            await send(command);
        }
    }

    /// <summary>Call once a second; asks the headphones for the personal sound state every ten seconds.</summary>
    public async Task WatchPersonalSoundAsync()
    {
        if (_connectedSince is null || _utcNow() < _nextPersonalSoundRead)
        {
            return;
        }
        _nextPersonalSoundRead = _utcNow().AddSeconds(10);
        await send(new { action = "readPersonalSound" });
    }

    public void PersonalSoundReported(bool changedByUser, bool enabled, bool ldac)
    {
        if (!State.IsConnected)
        {
            return;
        }
        _guard ??= new PersonalSoundGuard(settings.PersonalSoundExpected);
        string device = $"{State.ModelBase}|{State.DeviceName}";
        bool? before = settings.PersonalSoundExpected.TryGetValue(device, out bool old) ? old : null;
        var action = PersonalSoundAction.None;
        if (changedByUser)
        {
            _guard.UserChanged(device, enabled, _utcNow());
        }
        else
        {
            action = _guard.DeviceReported(device, enabled, settings.PersonalSoundGuardEnabled, _utcNow(), ldac);
        }

        bool? after = settings.PersonalSoundExpected.TryGetValue(device, out bool now) ? now : null;
        if (before != after)
        {
            save();
        }
        if (action == PersonalSoundAction.None)
        {
            return;
        }

        record("personal-sound", action.ToString());
        if (action == PersonalSoundAction.Restore)
        {
            _ = send(new { action = "setPersonalSound", enabled = true });
            return;
        }
        if (ldac)
        {
            // It switches off often with LDAC, so a message each time would only disturb.
            return;
        }
        bool restored = action == PersonalSoundAction.Restored;
        notify(
            UiText.T(restored
                ? "The personal sound profile switched off by itself. It is on again."
                : "The personal sound profile keeps switching off. LDAC may be blocking it."),
            !restored);
    }

    /// <summary>Runs a shortcut action. Opening the panel is up to the host, so it returns false for that one.</summary>
    public async Task<bool> RunActionAsync(string action)
    {
        switch (action)
        {
            case HotkeyActions.CycleAnc:
                if (State.IsConnected && State.Anc.Supported)
                {
                    string next = State.Anc.Mode?.ToLowerInvariant() switch
                    {
                        "on" => State.Anc.HasTransparency ? "transparency" : "off",
                        "transparency" => "off",
                        _ => "on"
                    };
                    await send(new { action = "setAncMode", mode = next });
                }
                return true;
            case HotkeyActions.AncOn:
                await send(new { action = "setAncMode", mode = "on" });
                return true;
            case HotkeyActions.Transparency:
                await send(new { action = "setAncMode", mode = "transparency" });
                return true;
            case HotkeyActions.AncOff:
                await send(new { action = "setAncMode", mode = "off" });
                return true;
            case HotkeyActions.ToggleBass:
                await send(new { action = "toggleBassEnhance" });
                return true;
            case HotkeyActions.ToggleLowLatency:
                await send(new { action = "toggleLowLatency" });
                return true;
            case HotkeyActions.NextEqProfile:
                await SelectNextEqProfileAsync();
                return true;
            default:
                return false;
        }
    }

    private async Task SelectNextEqProfileAsync()
    {
        FlyoutEqualizerState eq = State.Equalizer;
        if (settings.EqProfiles.Count == 0 || eq.AdvancedIndex is not int advanced)
        {
            return;
        }
        bool advancedActive = eq.Modes.Any(m => m.Index == advanced && m.IsActive);
        int current = advancedActive
            ? settings.EqProfiles.FindIndex(p => EqProfileFormat.BandsEqual(p.Bands, eq.AdvancedBands))
            : -1;
        EqProfile next = settings.EqProfiles[(current + 1) % settings.EqProfiles.Count];
        if (EqProfileFormat.Normalize(next.Bands) is { } bands)
        {
            await send(new { action = "applyEq", preset = advanced, bands });
            notify($"EQ: {next.Name}", false);
        }
    }
}
