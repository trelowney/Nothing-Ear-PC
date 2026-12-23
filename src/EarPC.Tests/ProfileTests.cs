using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class ProfileTests
{
    private const string Device = "B171|Nothing Ear";
    private static readonly IReadOnlySet<string> NoneRunning = new HashSet<string>();
    private static readonly List<EqBand> UserBands = Bands(1);

    private static List<EqBand> Bands(double gain) => EqProfileFormat.FlatBands().Select(b => b with { Gain = gain }).ToList();

    private static HeadphoneSettings Current(string anc = "transparency", int bass = 3, bool latency = false, int eq = 0, List<EqBand>? bands = null) =>
        new(anc, bass, latency, new EqTarget(eq, bands ?? UserBands));

    private static FlyoutState B171State() => FlyoutState.Disconnected with
    {
        IsConnected = true,
        Anc = new FlyoutAncState(true, true, true, true, true, "on", "mid"),
        Bass = new FlyoutBassState(true, false, false, 4, 1, 5),
        QuickSettings = FlyoutState.Disconnected.QuickSettings with { LowLatencySupported = true },
        Equalizer = new FlyoutEqualizerState(true, [new(0, "Balanced", true), new(1, "More Bass", false), new(5, "Advanced", false)], 5, UserBands)
    };

    [Fact]
    public void FindMatch_RespectsOrderTriggerAndEnabled()
    {
        var game = new AppProfile { Name = "Game", Programs = "Hra.exe; other" };
        var call = new AppProfile { Name = "Call", Programs = @"C:\Apps\Discord.exe", Trigger = AppProfile.TriggerRunning };
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "discord", "hra" };

        Assert.Same(game, AppProfile.FindMatch([game, call], "hra", running));
        Assert.Same(call, AppProfile.FindMatch([call, game], "hra", running));
        Assert.Same(call, AppProfile.FindMatch([game, call], "explorer", running));
        Assert.Null(AppProfile.FindMatch([game], "explorer", running)); // running in background is not enough
        Assert.Null(AppProfile.FindMatch([game, call], null, NoneRunning));
        game.Enabled = false;
        Assert.Null(AppProfile.FindMatch([game], "hra", running));
    }

    [Fact]
    public void Controller_AppliesOnceAndRestoresOnlyTouchedSettings()
    {
        var c = new AppProfileController();
        Assert.True(c.Evaluate(null, HeadphoneSettings.Nothing, Current(), Device).IsEmpty);

        var wanted = new HeadphoneSettings("high", null, true, null);
        Assert.Equal(wanted, c.Evaluate("game", wanted, Current(), Device));
        Assert.True(c.HasPendingRestore);

        // Manual change while the profile stays active is left alone.
        Assert.True(c.Evaluate("game", wanted, Current("off", 5, true), Device).IsEmpty);

        // Bass was never touched by the profile, so the manual value 5 survives.
        var restore = c.Evaluate(null, HeadphoneSettings.Nothing, Current("off", 5, true), Device);
        Assert.Equal(new HeadphoneSettings("transparency", null, false, null), restore);
        Assert.False(c.HasPendingRestore);
    }

    [Fact]
    public void Controller_SwitchingProfilesKeepsOriginalBaseline()
    {
        var c = new AppProfileController();
        c.Evaluate("a", new HeadphoneSettings("high", 0, null, null), Current(), Device);
        var second = c.Evaluate("b", new HeadphoneSettings("low", null, true, null), Current("high", 0), Device);
        Assert.Equal(new HeadphoneSettings("low", 3, true, null), second);
        var end = c.Evaluate(null, HeadphoneSettings.Nothing, Current("low", 3, true), Device);
        Assert.Equal(new HeadphoneSettings("transparency", null, false, null), end);
    }

    [Fact]
    public void Controller_RestoresUsersOwnEqCurveAndPreset()
    {
        var c = new AppProfileController();
        var saved = new EqTarget(5, Bands(4));
        Assert.Equal(saved, c.Evaluate("music", new HeadphoneSettings(null, null, null, saved), Current(), Device).Eq);
        var restored = c.Evaluate(null, HeadphoneSettings.Nothing, Current(eq: 5, bands: Bands(4)), Device).Eq;
        Assert.Equal(0, restored!.Preset);
        Assert.True(EqProfileFormat.BandsEqual(UserBands, restored.Bands));
    }

    [Fact]
    public void Controller_ReappliesAfterReconnectWithoutLosingBaseline()
    {
        var c = new AppProfileController();
        var wanted = new HeadphoneSettings(null, null, true, null);
        c.Evaluate("game", wanted, Current(), Device);
        c.Invalidate(); // reconnect: the earbuds turned low latency off by themselves
        Assert.True(c.Evaluate("game", wanted, Current(latency: false), Device).LowLatency);
        Assert.False(c.Evaluate(null, HeadphoneSettings.Nothing, Current(latency: true), Device).LowLatency);
    }

    [Fact]
    public void Controller_DoesNotRestoreOntoDifferentHeadphones()
    {
        var c = new AppProfileController();
        c.Evaluate("game", new HeadphoneSettings("high", null, null, null), Current(), Device);
        Assert.True(c.Evaluate(null, HeadphoneSettings.Nothing, Current("off"), "B162|Ear (a)").IsEmpty);
    }

    [Fact]
    public void Settings_AreReadFromStateAndLimitedToSupportedFeatures()
    {
        FlyoutState state = B171State();
        Assert.Equal(new HeadphoneSettings("mid", 0, false, new EqTarget(0, UserBands)), HeadphoneSettings.FromState(state));

        var eq = new EqProfile { Name = "Rock", Bands = Bands(2) };
        var profile = new AppProfile { Anc = "high", Bass = 5, LowLatency = true, EqProfileId = eq.Id };
        var wanted = HeadphoneSettings.FromProfile(profile, [eq], state);
        Assert.Equal(5, wanted.Eq!.Preset);
        Assert.Equal(5, wanted.Bass);

        Assert.True(HeadphoneSettings.FromProfile(profile, [eq], FlyoutState.Disconnected).IsEmpty);
        Assert.Null(HeadphoneSettings.FromProfile(profile, [], state).Eq); // deleted EQ profile
    }

    [Fact]
    public void EqFormat_RoundTripsAndRejectsUnsafeInput()
    {
        var profile = new EqProfile { Name = "Můj EQ", Bands = Bands(2.5) };
        Assert.True(EqProfileFormat.TryImport(EqProfileFormat.Export([profile]), out var imported));
        Assert.Equal("Můj EQ", imported.Single().Name);
        Assert.Equal(profile.Bands, imported.Single().Bands);

        string loud = EqProfileFormat.Export([new EqProfile { Name = "x", Bands = Bands(60) }]);
        Assert.True(EqProfileFormat.TryImport(loud, out imported));
        Assert.All(imported.Single().Bands, b => Assert.Equal(EqProfileFormat.MaxGain, b.Gain));

        foreach (string bad in new[]
        {
            "", "nope", "[]", "{}", "null",
            """{"format":"nothing-ear-pc-eq","profiles":[null]}""",
            """{"format":"nothing-ear-pc-eq","profiles":[{"name":"x","bands":[]}]}""",
            """{"format":"nothing-ear-pc-eq","profiles":[{"name":"x","bands":[null,null,null,null,null,null,null,null]}]}"""
        })
        {
            Assert.False(EqProfileFormat.TryImport(bad, out imported));
            Assert.Empty(imported);
        }
    }

    [Theory]
    [InlineData("Ctrl+Alt+A", 3u, 0x41u)]
    [InlineData("shift+win+f5", 12u, 0x74u)]
    [InlineData("F9", 0u, 0x78u)]
    public void Hotkey_Parses(string text, uint mods, uint key)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var g));
        Assert.Equal(new HotkeyGesture(mods, key), g);
        Assert.True(HotkeyGesture.TryParse(g!.ToString(), out var again));
        Assert.Equal(g, again);
    }

    [Theory]
    [InlineData("")]
    [InlineData("A")]
    [InlineData("Shift+A")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Nonsense")]
    public void Hotkey_RejectsUnusable(string text) => Assert.False(HotkeyGesture.TryParse(text, out _));

    [Fact]
    public void Hotkeys_DefaultsAreValidAndCanBeRemoved()
    {
        foreach (var (id, _, shortcut) in HotkeyActions.All.Where(a => a.Default.Length > 0))
        {
            Assert.True(HotkeyGesture.TryParse(shortcut, out _));
            Assert.Equal(shortcut, HotkeyActions.Resolve(null, id));
            Assert.Equal("", HotkeyActions.Resolve(new Dictionary<string, string> { [id] = "" }, id));
        }
    }

    [Fact]
    public void Settings_PersistNewDataAndPortableDoesNotAutostart()
    {
        string dir = Path.Combine(Path.GetTempPath(), "earpc-" + Guid.NewGuid().ToString("N"));
        try
        {
            var env = AppEnvironment.Resolve(["--portable"], baseDirectoryOverride: dir);
            Assert.False(AppSettingsStore.Load(env).StartWithWindows);
            AppSettingsStore.Save(env, new AppSettings
            {
                AppProfiles = [new AppProfile { Name = "Hra", Programs = "hra", LowLatency = true }],
                EqProfiles = [new EqProfile { Name = "Rock", Bands = Bands(3) }],
                Hotkeys = new() { [HotkeyActions.AncOff] = "F9" }
            });
            AppSettings loaded = AppSettingsStore.Load(env);
            Assert.True(loaded.AppProfiles.Single().LowLatency);
            Assert.Equal(Bands(3), loaded.EqProfiles.Single().Bands);
            Assert.Equal("F9", loaded.Hotkeys[HotkeyActions.AncOff]);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Czech_PlaceholdersMatchEnglish()
    {
        var strings = UiText.Load("cs");
        Assert.True(strings.Count > 150);
        Assert.Empty(UiText.Load("en"));
        foreach (var (en, cs) in strings)
        {
            Assert.Equal(Regex.Matches(en, @"\{\d\}").Select(m => m.Value).Order(), Regex.Matches(cs, @"\{\d\}").Select(m => m.Value).Order());
        }
        Assert.Equal("cs", LocalizationService.ResolveLanguage("cs"));
        Assert.All(HotkeyActions.All, a => Assert.True(strings.ContainsKey(a.Label), a.Label));
    }
}
