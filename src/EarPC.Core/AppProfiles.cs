namespace EarPC.Bluetooth;

/// <summary>Headphone settings applied automatically while a given program is in use. Null means "leave alone".</summary>
public sealed class AppProfile
{
    public const string TriggerForeground = "foreground";
    public const string TriggerRunning = "running";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;

    /// <summary>Executable names separated by commas or semicolons, with or without ".exe".</summary>
    public string Programs { get; set; } = "";
    public string Trigger { get; set; } = TriggerForeground;

    /// <summary>off, transparency, low, mid, high or adaptive.</summary>
    public string? Anc { get; set; }
    /// <summary>0 turns bass enhancement off, 1-5 turns it on at that level.</summary>
    public int? Bass { get; set; }
    public bool? LowLatency { get; set; }
    public int? EqPreset { get; set; }
    public string? EqProfileId { get; set; }

    public override string ToString() => Name;

    public IEnumerable<string> ProgramNames() =>
        (Programs ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(NormalizeProgram)
            .Where(p => p.Length > 0);

    public static string NormalizeProgram(string program)
    {
        string name = program.Trim().Trim('"');
        int slash = name.LastIndexOfAny(['\\', '/']);
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    /// <summary>First enabled profile in list order wins, so the list doubles as the priority.</summary>
    public static AppProfile? FindMatch(
        IEnumerable<AppProfile> profiles,
        string? foregroundProgram,
        IReadOnlySet<string> runningPrograms,
        bool foregroundKnown = true)
    {
        foreach (AppProfile p in profiles)
        {
            if (!p.Enabled)
            {
                continue;
            }
            bool match = p.Trigger == TriggerRunning || !foregroundKnown
                ? p.ProgramNames().Any(runningPrograms.Contains)
                : foregroundProgram is not null &&
                  p.ProgramNames().Contains(foregroundProgram, StringComparer.OrdinalIgnoreCase);
            if (match)
            {
                return p;
            }
        }
        return null;
    }
}

/// <summary>Preset is the button position in the equalizer; Bands are the 8-band values to store, if any.</summary>
public sealed record EqTarget(int? Preset, IReadOnlyList<EqBand>? Bands)
{
    public bool Matches(EqTarget? other) =>
        other is not null && Preset == other.Preset &&
        (Bands is null || EqProfileFormat.BandsEqual(Bands, other.Bands));
}

public sealed record HeadphoneSettings(string? Anc, int? Bass, bool? LowLatency, EqTarget? Eq)
{
    public static readonly HeadphoneSettings Nothing = new(null, null, null, null);

    public bool IsEmpty => Anc is null && Bass is null && LowLatency is null && Eq is null;

    public static HeadphoneSettings FromState(FlyoutState s)
    {
        FlyoutEqMode? activeEq = s.Equalizer.Modes.FirstOrDefault(m => m.IsActive);
        return new HeadphoneSettings(
            s.Anc.Supported ? (s.Anc.Mode == "on" ? s.Anc.Strength : s.Anc.Mode) : null,
            s.Bass.Supported ? (s.Bass.Enabled ? s.Bass.Level : 0) : null,
            s.QuickSettings.LowLatencySupported ? s.QuickSettings.LowLatencyEnabled : null,
            activeEq is null ? null : new EqTarget(activeEq.Index, s.Equalizer.AdvancedBands));
    }

    public static HeadphoneSettings FromProfile(AppProfile p, IEnumerable<EqProfile> eqProfiles, FlyoutState state)
    {
        EqTarget? eq = null;
        if (!string.IsNullOrEmpty(p.EqProfileId))
        {
            // Saved profiles need the advanced equalizer; skip them on models without one.
            EqProfile? saved = eqProfiles.FirstOrDefault(e => e.Id == p.EqProfileId);
            if (state.Equalizer.AdvancedIndex is int advanced && EqProfileFormat.Normalize(saved?.Bands) is { } bands)
            {
                eq = new EqTarget(advanced, bands);
            }
        }
        else if (p.EqPreset is int preset && state.Equalizer.Modes.Any(m => m.Index == preset))
        {
            eq = new EqTarget(preset, null);
        }

        return new HeadphoneSettings(
            state.Anc.Supported ? p.Anc : null,
            state.Bass.Supported && p.Bass is int b ? Math.Clamp(b, 0, state.Bass.MaxLevel) : null,
            state.QuickSettings.LowLatencySupported ? p.LowLatency : null,
            eq);
    }

    /// <summary>Commands understood by desktop-shell.js executeFlyoutCommand.</summary>
    public IEnumerable<object> ToCommands()
    {
        if (LowLatency is bool ll) yield return new { action = "setLowLatency", enabled = ll };
        if (Anc is not null) yield return new { action = "setAnc", value = Anc };
        if (Bass is int bass) yield return new { action = "setBass", level = bass };
        if (Eq is not null) yield return new { action = "applyEq", preset = Eq.Preset, bands = Eq.Bands };
    }
}

/// <summary>
/// Decides what to change when the active program profile changes. Remembers the value each setting had
/// before a profile touched it and hands exactly those settings back once no profile needs them.
/// </summary>
public sealed class AppProfileController
{
    private string? _activeId;
    private string? _device;
    private bool _needsApply = true;
    private HeadphoneSettings _baseline = HeadphoneSettings.Nothing;

    public string? ActiveProfileId => _activeId;
    public bool HasPendingRestore => !_baseline.IsEmpty;

    /// <summary>Forces the current profile to be applied again, e.g. after it was edited or the earbuds reconnected.</summary>
    public void Invalidate() => _needsApply = true;

    public HeadphoneSettings Evaluate(string? profileId, HeadphoneSettings wanted, HeadphoneSettings current, string device)
    {
        if (_device is not null && _device != device)
        {
            // Another pair of headphones: its settings have nothing to do with the remembered ones.
            _baseline = HeadphoneSettings.Nothing;
            _needsApply = true;
        }
        _device = device;

        if (!_needsApply && profileId == _activeId)
        {
            return HeadphoneSettings.Nothing;
        }
        _needsApply = false;
        _activeId = profileId;

        var (anc, ancBase) = Step(wanted.Anc, current.Anc, _baseline.Anc);
        var (bass, bassBase) = Step(wanted.Bass, current.Bass, _baseline.Bass);
        var (latency, latencyBase) = Step(wanted.LowLatency, current.LowLatency, _baseline.LowLatency);
        var (eq, eqBase) = Step(wanted.Eq, current.Eq, _baseline.Eq);
        _baseline = new HeadphoneSettings(ancBase, bassBase, latencyBase, eqBase);

        return new HeadphoneSettings(
            anc == current.Anc ? null : anc,
            bass == current.Bass ? null : bass,
            latency == current.LowLatency ? null : latency,
            eq is null || eq.Matches(current.Eq) ? null : eq);
    }

    // Returns (value the device should have, value to remember for later).
    private static (T? Target, T? Baseline) Step<T>(T? wanted, T? current, T? baseline) =>
        wanted is null ? (baseline, default) : (wanted, baseline is null ? current : baseline);
}
