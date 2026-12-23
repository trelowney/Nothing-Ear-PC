using System.Text.Json;
using EarPC.Bluetooth;
using EarPC.Linux.Bluetooth;
using EarPC.Linux.Core;
using Xunit;

namespace EarPC.Linux.Tests;

public sealed class DesktopQoLPhase3Tests
{
    [Fact]
    public void XdgAutostartWritesPosixDesktopEntryAndCleansUpOnDisable()
    {
        var tempConfigHome = Path.Combine(Path.GetTempPath(), "earpc-autostart-" + Guid.NewGuid().ToString("N"));
        try
        {
            var exePath = "/opt/Nothing Ear (PC)/NothingEarPC";

            Assert.False(XdgAutostartService.IsEnabled(tempConfigHome));

            XdgAutostartService.SetEnabled(true, exePath, isPortable: true, configHomeOverride: tempConfigHome);
            Assert.True(XdgAutostartService.IsEnabled(tempConfigHome));

            var desktopFile = XdgAutostartService.GetAutostartFilePath(tempConfigHome);
            var content = File.ReadAllText(desktopFile);
            Assert.Contains("[Desktop Entry]", content, StringComparison.Ordinal);
            Assert.Contains("Exec=\"/opt/Nothing Ear (PC)/NothingEarPC\" --startup --portable", content, StringComparison.Ordinal);
            Assert.Contains("X-GNOME-Autostart-enabled=true", content, StringComparison.Ordinal);

            XdgAutostartService.SetEnabled(false, configHomeOverride: tempConfigHome);
            Assert.False(XdgAutostartService.IsEnabled(tempConfigHome));
            Assert.False(File.Exists(desktopFile));
        }
        finally
        {
            if (Directory.Exists(tempConfigHome))
            {
                Directory.Delete(tempConfigHome, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LinuxSingleInstanceManagerCoordinatesPrimaryAndSecondaryActivationOverUds()
    {
        var shortTempRoot = Path.Combine(Path.GetTempPath(), "ear" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(shortTempRoot);
        try
        {
            using var primary = LinuxSingleInstanceManager.Acquire(shortTempRoot, "test");
            Assert.True(primary.IsPrimary);

            var activated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            primary.ActivationRequested += () => activated.TrySetResult(true);

            using var secondary = LinuxSingleInstanceManager.Acquire(shortTempRoot, "test");
            Assert.False(secondary.IsPrimary);

            var notified = await secondary.TryNotifyPrimaryAsync();
            Assert.True(notified);

            var completed = await Task.WhenAny(activated.Task, Task.Delay(3000));
            Assert.Same(activated.Task, completed);
            Assert.True(await activated.Task);
        }
        finally
        {
            if (Directory.Exists(shortTempRoot))
            {
                Directory.Delete(shortTempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InstanceThatEndsLeavesTheFilesOfTheNextOneAlone()
    {
        var shortTempRoot = Path.Combine(Path.GetTempPath(), "ear" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(shortTempRoot);
        try
        {
            for (var round = 0; round < 200; round++)
            {
                var ending = LinuxSingleInstanceManager.Acquire(shortTempRoot, "test");
                Assert.True(ending.IsPrimary);
                var starting = Task.Run(() =>
                {
                    while (true)
                    {
                        var next = LinuxSingleInstanceManager.Acquire(shortTempRoot, "test");
                        if (next.IsPrimary)
                        {
                            return next;
                        }
                        next.Dispose();
                    }
                });
                ending.Dispose();

                using var running = await starting.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(File.Exists(Path.Combine(shortTempRoot, "NothingEarPC", "test.sock")), $"round {round}");
            }

            // A deleted lock file would let two instances lock two different files.
            Assert.True(File.Exists(Path.Combine(shortTempRoot, "NothingEarPC", "test.lock")));
        }
        finally
        {
            Directory.Delete(shortTempRoot, recursive: true);
        }
    }

    [Fact]
    public void SingleInstanceDetectsDeletedStaleOrMismatchedBackgroundBuildsForReplacement()
    {
        Assert.False(LinuxSingleInstanceManager.ShouldReplaceRunningInstance(1234, 1234, null, "1.1.3|p", null));
        Assert.False(LinuxSingleInstanceManager.ShouldReplaceRunningInstance(0, 5000, null, "1.1.3|p", null));
        Assert.True(LinuxSingleInstanceManager.ShouldReplaceRunningInstance(1234, 5000, null, "1.1.3|p", "/opt/nothing-ear-pc/NothingEarPC"));
        Assert.True(LinuxSingleInstanceManager.ShouldReplaceRunningInstance(1234, 5000, "1.1.3|p", "1.1.3|p", "/opt/nothing-ear-pc/NothingEarPC (deleted)"));
        Assert.True(LinuxSingleInstanceManager.ShouldReplaceRunningInstance(1234, 5000, "1.1.2|old", "1.1.3|new", "/opt/nothing-ear-pc/NothingEarPC"));
        Assert.False(LinuxSingleInstanceManager.ShouldReplaceRunningInstance(1234, 5000, "1.1.3|p", "1.1.3|p", "/opt/nothing-ear-pc/NothingEarPC"));
    }

    [Fact]
    public void AutoConnectStateTrackerHandlesEdgeTransitionCooldownAndManualSuppression()
    {
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var tracker = new AutoConnectStateTracker(() => now, TimeSpan.FromSeconds(20));
        const string mac = "AA:BB:CC:DD:EE:FF";

        Assert.False(tracker.ShouldAttempt(mac, isCurrentlyConnected: false, out _));

        Assert.True(tracker.ShouldAttempt(mac, isCurrentlyConnected: true, out var needsSettle));
        Assert.True(needsSettle);
        tracker.MarkAttempted(mac);

        now = now.AddSeconds(10);
        Assert.False(tracker.ShouldAttempt(mac, isCurrentlyConnected: true, out _));

        now = now.AddSeconds(15);
        Assert.True(tracker.ShouldAttempt(mac, isCurrentlyConnected: true, out needsSettle));
        Assert.False(needsSettle);

        tracker.SuppressUntilDisconnect(mac);
        Assert.False(tracker.ShouldAttempt(mac, isCurrentlyConnected: true, out _));

        Assert.False(tracker.ShouldAttempt(mac, isCurrentlyConnected: false, out _));

        now = now.AddSeconds(25);
        Assert.True(tracker.ShouldAttempt(mac, isCurrentlyConnected: true, out needsSettle));
        Assert.True(needsSettle);
    }

    [Fact]
    public void FlyoutStateDeserializesAndPositionsWithinWorkAreaBounds()
    {
        const string json = """
            {
              "isConnected": true,
              "deviceName": "CMF Buds 2",
              "modelBase": "twos",
              "firmware": "1.0.1.54",
              "battery": { "isStereo": false, "left": 85, "right": 90, "caseLevel": 60, "stereo": null },
              "anc": {
                "supported": true,
                "hasTransparency": true,
                "hasStrength": true,
                "hasMid": true,
                "hasAdaptive": true,
                "mode": "on",
                "strength": "high"
              },
              "bass": { "supported": true, "enabled": true, "threeStage": false, "level": 3, "minLevel": 1, "maxLevel": 5 },
              "equalizer": {
                "supported": true,
                "modes": [{ "index": 0, "name": "Balanced", "isActive": false }, { "index": 1, "name": "Bass", "isActive": true }]
              },
              "quickSettings": {
                "inEarSupported": true,
                "inEarEnabled": true,
                "lowLatencySupported": true,
                "lowLatencyEnabled": false,
                "spatialAudioSupported": true,
                "spatialAudioIndex": 0,
                "spatialAudioName": "Off",
                "spatialAudioOptions": [],
                "dualConnectSupported": true,
                "dualConnectEnabled": true,
                "dualConnectDevices": [{ "mac": "11:22:33:44:55:66", "name": "Phone", "isConnected": true, "isSelf": false }],
                "findBudsSupported": true,
                "isRinging": false
              }
            }
            """;

        var state = JsonSerializer.Deserialize<FlyoutState>(json);
        Assert.NotNull(state);
        Assert.True(state!.IsConnected);
        Assert.Equal("CMF Buds 2", state.DeviceName);
        Assert.Equal("1.0.1.54", state.Firmware);
        Assert.Equal(85, state.Battery.Left);
        Assert.Equal(60, state.Battery.CaseLevel);
        Assert.Equal("high", state.Anc.Strength);
        Assert.Equal(2, state.Equalizer.Modes.Count);
        Assert.Single(state.QuickSettings.DualConnectDevices);

        var (left, top) = TrayFlyoutPositioner.ComputePosition(
            anchorX: 1915,
            anchorY: 1075,
            flyoutWidth: 368,
            flyoutHeight: 510,
            workLeft: 0,
            workTop: 0,
            workRight: 1920,
            workBottom: 1080);

        Assert.InRange(left, 0, 1920 - 368);
        Assert.InRange(top, 0, 1080 - 510);
    }

    [Fact]
    public void XdgAutostartEscapesDesktopExecSpecialCharactersIncludingPercent()
    {
        var escaped = XdgAutostartService.EscapeDesktopExecArg("/opt/app 100%/\"$test`");
        Assert.Equal("\"/opt/app 100%%/\\\"\\$test\\`\"", escaped);
    }
}
