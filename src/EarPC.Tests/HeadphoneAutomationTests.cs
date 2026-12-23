using System.IO;
using System.Text.Json;
using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

/// <summary>The logic shared by the Windows, Linux and macOS apps.</summary>
public sealed class HeadphoneAutomationTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();
    private readonly AppSettings _settings = new();
    private readonly List<string> _sent = [];
    private readonly List<string> _messages = [];
    private int _saves;
    private DateTime _now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private HeadphoneAutomation Create() => new(
        _settings,
        command =>
        {
            _sent.Add(JsonSerializer.Serialize(command));
            return Task.CompletedTask;
        },
        (text, _) => _messages.Add(text), () => _saves++, (_, _) => { }, () => _now);

    private static FlyoutState Connected(string anc = "on") => FlyoutState.Disconnected with
    {
        IsConnected = true,
        DeviceName = "Nothing Ear",
        ModelBase = "B171",
        Anc = new FlyoutAncState(true, true, true, true, true, anc, "high")
    };

    private void Pass(double seconds) => _now = _now.AddSeconds(seconds);

    [Fact]
    public async Task ProfileAppliesForTheActiveWindowAndReturnsAfterwards()
    {
        _settings.AppProfiles.Add(new AppProfile { Name = "Call", Programs = "discord", Anc = "transparency" });
        var automation = Create();
        automation.UpdateState(Connected());
        Pass(4);

        await automation.FollowProgramsAsync("discord", () => None);
        Assert.Empty(_sent); // One look is not enough, it could be a quick Alt+Tab.
        await automation.FollowProgramsAsync("discord", () => None);
        Assert.Contains("transparency", Assert.Single(_sent));

        automation.UpdateState(Connected("transparency"));
        _sent.Clear();
        await automation.FollowProgramsAsync("editor", () => None);
        await automation.FollowProgramsAsync("editor", () => None);
        Assert.Contains("high", string.Concat(_sent));
    }

    [Fact]
    public async Task ProfileEndsWhenItsProgramIsClosedAndOnlyThisAppIsActive()
    {
        _settings.AppProfiles.Add(new AppProfile { Name = "Call", Programs = "discord", Anc = "transparency" });
        var automation = Create();
        automation.UpdateState(Connected());
        Pass(4);
        await automation.FollowProgramsAsync("discord", () => None);
        await automation.FollowProgramsAsync("discord", () => None);
        automation.UpdateState(Connected("transparency"));

        _sent.Clear();
        await automation.FollowProgramsAsync(null, () => new HashSet<string> { "discord" });
        Assert.Empty(_sent);
        await automation.FollowProgramsAsync(null, () => None);
        Assert.Contains("high", string.Concat(_sent));
    }

    [Fact]
    public async Task ProfileForAnActiveWindowFollowsRunningProgramsWhereTheWindowIsUnknown()
    {
        _settings.AppProfiles.Add(new AppProfile { Name = "Call", Programs = "discord", Anc = "off" });
        var automation = Create();
        automation.UpdateState(Connected());
        Pass(4);

        await automation.FollowProgramsAsync(null, () => None, activeProgramKnown: false);
        Assert.Empty(_sent);
        await automation.FollowProgramsAsync(null, () => new HashSet<string> { "discord" }, activeProgramKnown: false);
        Assert.Contains("off", Assert.Single(_sent));

        _sent.Clear();
        automation.UpdateState(Connected("off"));
        Assert.True(await automation.RestoreBeforeExitAsync());
        Assert.NotEmpty(_sent);
        Assert.False(await automation.RestoreBeforeExitAsync());
    }

    [Fact]
    public void ReportsOnlyTheLossOfAConnectionThatWorked()
    {
        int lost = 0;
        var automation = Create();
        automation.WorkingConnectionLost += () => lost++;

        automation.UpdateState(Connected());
        Pass(2);
        automation.UpdateState(FlyoutState.Disconnected);
        Assert.Equal(0, lost);

        automation.UpdateState(Connected());
        Pass(60);
        automation.UpdateState(FlyoutState.Disconnected);
        Assert.Equal(1, lost);
    }

    [Fact]
    public async Task ReadsPersonalSoundEveryTenSecondsAndRemembersTheUsersChoice()
    {
        var automation = Create();
        await automation.WatchPersonalSoundAsync();
        Assert.Empty(_sent);

        automation.UpdateState(Connected());
        Pass(5);
        await automation.WatchPersonalSoundAsync();
        Pass(5);
        await automation.WatchPersonalSoundAsync();
        Assert.Single(_sent);
        Pass(6);
        await automation.WatchPersonalSoundAsync();
        Assert.Equal(2, _sent.Count);

        automation.PersonalSoundReported(changedByUser: true, enabled: true, ldac: false);
        Assert.Equal(1, _saves);
        Assert.True(Assert.Single(_settings.PersonalSoundExpected).Value);
    }

    [Theory]
    [InlineData("on", "transparency")]
    [InlineData("transparency", "off")]
    [InlineData("off", "on")]
    public async Task ShortcutCyclesNoiseControl(string before, string after)
    {
        var automation = Create();
        automation.UpdateState(Connected(before));
        Assert.True(await automation.RunActionAsync(HotkeyActions.CycleAnc));
        Assert.Contains($"\"{after}\"", Assert.Single(_sent));
        Assert.False(await automation.RunActionAsync(HotkeyActions.ToggleFlyout));
    }

    [Fact]
    public void RunCommandAcceptsOnlyKnownActions()
    {
        Assert.True(IpcCommandProtocol.TryParseCliArgs(["--run", "cycleanc"], out var request, out _));
        Assert.Equal(IpcCommandProtocol.CmdRun, request!.Command);
        Assert.Equal(HotkeyActions.CycleAnc, request.Value);
        IpcCommandProtocol.TryParseCliArgs(["--run", "format"], out _, out string? error);
        Assert.Contains(HotkeyActions.CycleAnc, error);
        Assert.True(IpcCommandProtocol.TryParseCliArgs(["--open", "profiles"], out request, out _));
        Assert.Equal((IpcCommandProtocol.CmdOpen, "profiles"), (request!.Command, request.Value));
    }

    [Fact]
    public void CompanionPageSavesProfilesSettingsAndEqualizers()
    {
        var host = new Host();
        string file = Path.Combine(Path.GetTempPath(), $"ear-eq-{Guid.NewGuid():N}.json");
        host.File = file;
        var page = new CompanionPage(
            new AppEnvironment(true, ".", "."), _settings, new ProtocolDiagnosticsLog(), Create(), "9.9.9", host);
        void Send(object message) => page.Handle(JsonSerializer.SerializeToElement(message));

        Send(new { type = "companion", view = "profiles", action = "ready" });
        Assert.Contains("companion?.load(", host.Scripts[^1]);
        Assert.Contains("steam", host.Scripts[^1]);

        Send(new
        {
            view = "profiles", action = "saveProfiles",
            data = new
            {
                appProfilesEnabled = true, globalHotkeysEnabled = true,
                appProfiles = new[] { new { name = "Game", programs = "steam", trigger = "running", bass = 3, enabled = true } },
                eqProfiles = Array.Empty<object>(),
                hotkeys = new { cycleAnc = "Ctrl+Alt+X" }
            }
        });
        Assert.Equal(3, Assert.Single(_settings.AppProfiles).Bass);
        Assert.Equal("Ctrl+Alt+X", _settings.Hotkeys["cycleAnc"]);
        Assert.True(_settings.GlobalHotkeysEnabled);
        Assert.Contains("profilesSaved", host.Actions);

        Send(new { view = "settings", action = "saveSettings", data = new { theme = "light", language = "cs", closeToTray = false } });
        Assert.Equal(("light", "cs", false), (_settings.Theme, _settings.Language, _settings.CloseToTray));
        Assert.Equal(2, host.Saves);

        try
        {
            var bands = EqProfileFormat.FlatBands();
            Send(new { view = "profiles", action = "exportEq", profiles = new[] { new { id = "a", name = "Mine", bands } } });
            Send(new { view = "profiles", action = "importEq" });
            Assert.Contains("companion?.imported(", host.Scripts[^1]);
            Assert.Contains("Mine", host.Scripts[^1]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private sealed class Host : ICompanionHost
    {
        public readonly List<string> Scripts = [];
        public readonly List<string> Actions = [];
        public int Saves;
        public string? File;
        public string Platform => "linux";
        public bool ActiveWindowKnown => true;
        public bool ShortcutsSupported => true;
        public string Command => "nothing-ear-pc";
        public IEnumerable<string> RunningPrograms() => ["steam"];
        public string? ChooseFile(bool save, string suggestedName) => File;
        public Task SendCommandAsync(object command) => Task.CompletedTask;
        public void RunScript(string view, string script) => Scripts.Add(script);
        public void SaveSettings() => Saves++;
        public void OnAction(string view, string action, JsonElement message) => Actions.Add(action);
    }
}
