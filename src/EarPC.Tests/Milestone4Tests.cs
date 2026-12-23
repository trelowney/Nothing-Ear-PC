using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class Milestone4Tests
{
    [Fact]
    public void IpcCommandProtocol_ParsesCliArgsAndRoundTripsJson()
    {
        Assert.True(IpcCommandProtocol.TryParseCliArgs(["--anc", "transparency"], out var ancReq, out var err));
        Assert.Null(err);
        Assert.NotNull(ancReq);
        Assert.Equal(IpcCommandProtocol.CmdAnc, ancReq.Command);
        Assert.Equal("transparency", ancReq.Value);

        var serialized = IpcCommandProtocol.SerializeRequest(ancReq);
        Assert.True(IpcCommandProtocol.TryParseRequest(serialized, out var roundTripped));
        Assert.Equal(IpcCommandProtocol.CmdAnc, roundTripped?.Command);
        Assert.Equal("transparency", roundTripped?.Value);

        Assert.True(IpcCommandProtocol.TryParseCliArgs(["--bass", "4"], out var bassReq, out err));
        Assert.Null(err);
        Assert.Equal(4, bassReq?.IntValue);

        Assert.False(IpcCommandProtocol.TryParseCliArgs(["--anc", "bogus"], out _, out err));
        Assert.NotNull(err);

        Assert.True(IpcCommandProtocol.TryParseRequest("ACTIVATE", out var activateReq));
        Assert.Equal(IpcCommandProtocol.CmdActivate, activateReq?.Command);

        var respJson = IpcCommandProtocol.SerializeResponse(IpcResponse.Success("ok", version: "2.0.0"));
        Assert.True(IpcCommandProtocol.TryParseResponse(respJson, out var resp));
        Assert.True(resp?.Ok);
        Assert.Equal("2.0.0", resp?.Version);
    }

    [Fact]
    public void LowBatteryMonitor_AppliesThresholdHysteresisAndDeviceReset()
    {
        var monitor = new LowBatteryMonitor();
        var state = FlyoutState.Disconnected with
        {
            IsConnected = true,
            DeviceName = "CMF Buds 2",
            ModelBase = "B179",
            Battery = new FlyoutBatteryState(IsStereo: false, Left: 20, Right: 80, CaseLevel: 15, Stereo: null)
        };

        var first = monitor.Evaluate(state, 20);
        Assert.Equal(2, first.Count);
        Assert.Contains(first, a => a.Component == "Left" && a.Percent == 20);
        Assert.Contains(first, a => a.Component == "Case" && a.Percent == 15);

        // No repeat alert while still low
        Assert.Empty(monitor.Evaluate(state, 20));

        // Slight bump below hysteresis (20 + 5 = 25) does not re-arm
        state = state with { Battery = state.Battery with { Left = 22 } };
        Assert.Empty(monitor.Evaluate(state, 20));

        // Charging to >= 25 re-arms Left
        state = state with { Battery = state.Battery with { Left = 30 } };
        Assert.Empty(monitor.Evaluate(state, 20));
        state = state with { Battery = state.Battery with { Left = 18 } };
        var reAlert = monitor.Evaluate(state, 20);
        Assert.Single(reAlert);
        Assert.Equal("Left", reAlert[0].Component);

        // Disconnect resets state
        monitor.Evaluate(FlyoutState.Disconnected, 20);
        Assert.Single(monitor.Evaluate(FlyoutState.Disconnected with
        {
            IsConnected = true,
            DeviceName = "Nothing Headphone (1)",
            ModelBase = "H1",
            Battery = new FlyoutBatteryState(IsStereo: true, Left: null, Right: null, CaseLevel: null, Stereo: 10)
        }, 20));
    }

    [Fact]
    public async Task UpdateChecker_ParsesVersionsAndHandlesApiResponses()
    {
        Assert.True(UpdateChecker.TryParseVersion("v2.1.0-beta.1", out var v));
        Assert.Equal(new Version(2, 1, 0, 0), v);
        Assert.False(UpdateChecker.TryParseVersion("not-a-version", out _));

        using var newerClient = new HttpClient(new StubHandler(HttpStatusCode.OK,
            """{"tag_name":"v2.1.0","html_url":"https://github.com/MR-1124/Nothing-Ear-PC/releases/tag/v2.1.0"}"""));
        var newerResult = await UpdateChecker.CheckForUpdateAsync("2.0.0", newerClient);
        Assert.True(newerResult.Success);
        Assert.True(newerResult.UpdateAvailable);
        Assert.Equal("2.1.0", newerResult.LatestVersion);

        using var sameClient = new HttpClient(new StubHandler(HttpStatusCode.OK,
            """{"tag_name":"v2.0.0","html_url":"https://github.com/MR-1124/Nothing-Ear-PC/releases/tag/v2.0.0"}"""));
        var sameResult = await UpdateChecker.CheckForUpdateAsync("2.0.0", sameClient);
        Assert.True(sameResult.Success);
        Assert.False(sameResult.UpdateAvailable);

        using var noReleaseClient = new HttpClient(new StubHandler(HttpStatusCode.NotFound, "{}"));
        var noReleaseResult = await UpdateChecker.CheckForUpdateAsync("2.0.0", noReleaseClient);
        Assert.True(noReleaseResult.Success);
        Assert.False(noReleaseResult.UpdateAvailable);

        using var errorClient = new HttpClient(new StubHandler(HttpStatusCode.InternalServerError, "{}"));
        var errorResult = await UpdateChecker.CheckForUpdateAsync("2.0.0", errorClient);
        Assert.False(errorResult.Success);
    }

    [Fact]
    public void ProtocolDiagnosticsLog_PersistsRedactedAndRotatesFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"earpc-log-test-{Guid.NewGuid():N}");
        try
        {
            var log = new ProtocolDiagnosticsLog();
            log.AttachLogDirectory(tempDir, maxFileBytes: 16 * 1024, maxFiles: 2);
            log.Record("AUTH", "AA:BB:CC:DD:EE:FF", "Connected AA:BB:CC:DD:EE:FF");
            log.Record("OPEN", "AA:BB:CC:DD:EE:FF_aeac4a03dff5498f843a34487cf133eb", "Opened");

            var mainLog = Path.Combine(tempDir, ProtocolDiagnosticsLog.DefaultLogFileName);
            Assert.True(File.Exists(mainLog));
            var content = File.ReadAllText(mainLog);
            Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", content, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("XX:XX:XX:XX:EE:FF", content, StringComparison.Ordinal);

            // Force rotation over 16 KB
            var payload = new string('X', 400);
            for (var i = 0; i < 60; i++)
            {
                log.Record("TX", "port", payload);
            }
            Assert.True(File.Exists($"{mainLog}.1"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LocalizationService_ResolvesLanguagesAndFallsBackToEnglish()
    {
        // English is the default even on a Windows in another supported language.
        System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("cs-CZ");
        Assert.Equal("en", LocalizationService.ResolveLanguage("auto"));
        Assert.Equal("en", new AppSettings().Language);
        Assert.Equal("Disconnected", LocalizationService.Get("tray_disconnected", "en"));
        Assert.Equal("Desconectado", LocalizationService.Get("tray_disconnected", "es"));
        Assert.Equal("Déconnecté", LocalizationService.Get("tray_disconnected", "fr"));
        Assert.Equal("Getrennt", LocalizationService.Get("tray_disconnected", "de"));
        Assert.Equal("Disconnected", LocalizationService.Get("tray_disconnected", "zz"));
        Assert.Equal("missing_key", LocalizationService.Get("missing_key", "fr"));
        Assert.Equal("en", LocalizationService.ResolveLanguage("zz"));
    }

    private sealed class StubHandler(HttpStatusCode statusCode, string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(resp);
        }
    }
}
