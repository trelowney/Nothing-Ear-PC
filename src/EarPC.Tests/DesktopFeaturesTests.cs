using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class DesktopFeaturesTests
{
    [Fact]
    public void AppSettingsStore_RoundTripsInPortableDirectory()
    {
        string tempBase = Path.Combine(Path.GetTempPath(), $"earpc-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempBase);

        try
        {
            var env = AppEnvironment.Resolve(["--portable"], tempBase);
            var settings = new AppSettings
            {
                CloseToTray = false,
                MinimizeToTray = true,
                StartWithWindows = false,
                AutoConnectRemembered = false,
                Theme = "light",
                LastDeviceName = "Nothing Ear",
                LastDeviceAddress = "AA:BB:CC:11:22:33"
            };
            settings.UpsertRememberedDevice("AA:BB:CC:11:22:33", "Nothing Ear", "FEB1C7", "B171", "{\"name\":\"Nothing Ear\",\"base\":\"B171\"}");

            AppSettingsStore.Save(env, settings);
            AppSettings loaded = AppSettingsStore.Load(env);

            Assert.False(loaded.CloseToTray);
            Assert.True(loaded.MinimizeToTray);
            Assert.False(loaded.StartWithWindows);
            Assert.False(loaded.AutoConnectRemembered);
            Assert.Equal("light", loaded.Theme);
            Assert.True(loaded.IsLightTheme);
            Assert.Equal("Nothing Ear", loaded.LastDeviceName);
            RememberedBluetoothDevice? rem = loaded.FindRememberedDevice("aa:bb:cc:11:22:33");
            Assert.NotNull(rem);
            Assert.Equal("FEB1C7", rem.Sku);
            Assert.Equal("B171", rem.ModelBase);

            loaded.ClearRememberedDevices();
            Assert.Empty(loaded.RememberedDevices);
            Assert.Null(loaded.LastDeviceAddress);
            Assert.True(File.Exists(Path.Combine(tempBase, "data", "settings.json")));
        }
        finally
        {
            Directory.Delete(tempBase, recursive: true);
        }
    }

    [Fact]
    public void WindowsStartupService_FormatsCommandLineAndTogglesTestRegistryKey()
    {
        Assert.Equal("\"C:\\App\\NothingEarPC.exe\" --startup", WindowsStartupService.BuildStartupCommandLine(@"C:\App\NothingEarPC.exe", isPortable: false));
        Assert.Equal("\"C:\\App\\NothingEarPC.exe\" --portable --startup", WindowsStartupService.BuildStartupCommandLine(@"C:\App\NothingEarPC.exe", isPortable: true));

        string testSubKey = $@"Software\EarPC_UnitTest_{Guid.NewGuid():N}";
        try
        {
            Assert.True(WindowsStartupService.Sync(true, @"C:\App\NothingEarPC.exe", isPortable: true, runKeyPath: testSubKey, valueName: "TestEntry"));
            Assert.True(WindowsStartupService.IsEnabled(runKeyPath: testSubKey, valueName: "TestEntry"));

            Assert.True(WindowsStartupService.Sync(false, @"C:\App\NothingEarPC.exe", isPortable: true, runKeyPath: testSubKey, valueName: "TestEntry"));
            Assert.False(WindowsStartupService.IsEnabled(runKeyPath: testSubKey, valueName: "TestEntry"));
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testSubKey, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public async Task SingleInstanceManager_BlocksSecondInstanceAndNotifiesPrimary()
    {
        string key = $"EarPC_Test_{Guid.NewGuid():N}";
        using var primary = SingleInstanceManager.Acquire(key);
        Assert.True(primary.IsPrimary);

        var activated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.StartListening(() => activated.TrySetResult(true));

        using var secondary = SingleInstanceManager.Acquire(key);
        Assert.False(secondary.IsPrimary);

        bool notified = await secondary.TryNotifyPrimaryAsync(TimeSpan.FromSeconds(2));
        Assert.True(notified);

        Task completed = await Task.WhenAny(activated.Task, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.Same(activated.Task, completed);
        Assert.True(await activated.Task);
    }

    [Fact]
    public void ProtocolDiagnosticsLog_RespectsCapacityAndFormatsEntries()
    {
        var log = new ProtocolDiagnosticsLog(capacity: 10);
        for (int i = 0; i < 15; i++)
        {
            log.Record("TX", "port1", $"frame-{i}");
        }

        IReadOnlyList<DiagnosticLogEntry> snapshot = log.Snapshot();
        Assert.Equal(10, snapshot.Count);
        Assert.Equal("frame-5", snapshot[0].Summary);
        Assert.Equal("frame-14", snapshot[^1].Summary);

        string formatted = log.FormatAsText();
        Assert.Contains("TX", formatted, StringComparison.Ordinal);
        Assert.Contains("frame-14", formatted, StringComparison.Ordinal);

        log.Record("INFO", "AA:BB:CC:11:22:33", new string('x', 800));
        Assert.True(log.Snapshot()[^1].Summary.Length <= ProtocolDiagnosticsLog.MaxSummaryLength + 1);

        string redacted = log.FormatAsText(redactMacAddresses: true);
        Assert.DoesNotContain("AA:BB:CC:11:22:33", redacted, StringComparison.Ordinal);
        Assert.Contains("XX:XX:XX:XX:22:33", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void AppSettingsStore_BacksUpCorruptSettingsFile()
    {
        string tempBase = Path.Combine(Path.GetTempPath(), $"earpc-corrupt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempBase);
        try
        {
            var env = AppEnvironment.Resolve(["--portable"], tempBase);
            env.EnsureDirectoriesExist();
            string path = AppSettingsStore.GetSettingsPath(env);
            File.WriteAllText(path, "{ invalid json");

            AppSettings recovered = AppSettingsStore.Load(env);
            Assert.NotNull(recovered);
            Assert.True(File.Exists(path + ".bak"));
            Assert.Equal("{ invalid json", File.ReadAllText(path + ".bak"));
        }
        finally
        {
            Directory.Delete(tempBase, recursive: true);
        }
    }

    [Fact]
    public async Task SerialBridgeHost_HandlesMalformedJsonAndOversizedWriteAndBlocksDuplicateOpen()
    {
        var transport = new MockNothingBluetoothTransport();
        var picker = new FirstDevicePicker();
        var messenger = new RecordingMessenger();
        await using var bridge = new SerialBridgeHost(transport, picker, messenger);

        Assert.False(await bridge.HandleWebMessageAsync("{ not json"));
        Assert.False(await bridge.HandleWebMessageAsync("{\"type\":123}"));
        Assert.Contains(bridge.Diagnostics.Snapshot(), d => d.PortId == "serial:parse");

        await bridge.HandleWebMessageAsync(JsonSerializer.Serialize(new
        {
            type = "serial:requestPort",
            reqId = "r1",
            filterServiceClassIds = new[] { BluetoothProtocolConstants.NothingSppServiceUuid.ToString("D") }
        }));
        string sppPortId = bridge.AuthorizedPorts.Single().PortId;

        await Task.WhenAll(
            bridge.HandleWebMessageAsync(JsonSerializer.Serialize(new { type = "serial:open", reqId = "o1", portId = sppPortId })),
            bridge.HandleWebMessageAsync(JsonSerializer.Serialize(new { type = "serial:open", reqId = "o2", portId = sppPortId })));
        Assert.True(bridge.HasOpenPorts);

        var oversized = Convert.ToBase64String(new byte[70 * 1024]);
        await bridge.HandleWebMessageAsync(JsonSerializer.Serialize(new { type = "serial:write", reqId = "w1", portId = sppPortId, dataBase64 = oversized }));
        JsonElement writeErr = await messenger.WaitForResponseAsync("w1");
        Assert.False(writeErr.GetProperty("ok").GetBoolean());
        Assert.Equal("QuotaExceededError", writeErr.GetProperty("errorName").GetString());

        JsonElement open1 = await messenger.WaitForResponseAsync("o1");
        JsonElement open2 = await messenger.WaitForResponseAsync("o2");
        Assert.True(open1.GetProperty("ok").GetBoolean() ^ open2.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task SerialBridgeHost_RecordsDiagnosticsAndEmitsClosedOnRemoteDisconnect()
    {
        var transport = new MockNothingBluetoothTransport();
        var picker = new FirstDevicePicker();
        var messenger = new RecordingMessenger();
        await using var bridge = new SerialBridgeHost(transport, picker, messenger);

        await bridge.HandleWebMessageAsync(JsonSerializer.Serialize(new
        {
            type = "serial:requestPort",
            reqId = "r1",
            filterServiceClassIds = new[] { BluetoothProtocolConstants.NothingSppServiceUuid.ToString("D") }
        }));

        string sppPortId = bridge.AuthorizedPorts.Single().PortId;
        await bridge.HandleWebMessageAsync(JsonSerializer.Serialize(new { type = "serial:open", reqId = "r2", portId = sppPortId }));

        // Trigger remote disconnect
        transport.SimulateRemoteDisconnect();

        JsonElement closedEvent = await messenger.WaitForEventAsync("serial:closed", sppPortId);
        Assert.Equal("serial:closed", closedEvent.GetProperty("type").GetString());

        IReadOnlyList<DiagnosticLogEntry> diag = bridge.Diagnostics.Snapshot();
        Assert.Contains(diag, d => d.Direction == "AUTH");
        Assert.Contains(diag, d => d.Direction == "OPEN");
        Assert.Contains(diag, d => d.Direction == "CLOSE");
    }

    private sealed class FirstDevicePicker : IDevicePicker
    {
        public Task<BluetoothDeviceChoice?> PickDeviceAsync(
            IReadOnlyList<BluetoothDeviceChoice> availableDevices,
            Func<Task<IReadOnlyList<BluetoothDeviceChoice>>> refreshAsync,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(availableDevices.FirstOrDefault());
    }

    private sealed class RecordingMessenger : IWebBridgeMessenger
    {
        private readonly ConcurrentQueue<string> _messages = new();
        private readonly SemaphoreSlim _signal = new(0);

        public void PostJson(string json)
        {
            _messages.Enqueue(json);
            _signal.Release();
        }

        public async Task<JsonElement> WaitForResponseAsync(string reqId)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(3);
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (DateTime.UtcNow < deadline)
            {
                foreach (string raw in _messages)
                {
                    if (!seen.Add(raw))
                    {
                        continue;
                    }
                    using JsonDocument doc = JsonDocument.Parse(raw);
                    JsonElement root = doc.RootElement.Clone();
                    if (root.TryGetProperty("type", out var t) && t.GetString() == "serial:response" &&
                        root.TryGetProperty("reqId", out var r) && r.GetString() == reqId)
                    {
                        return root;
                    }
                }

                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }
                await _signal.WaitAsync(remaining);
            }

            throw new TimeoutException($"Timed out waiting for response '{reqId}'.");
        }

        public async Task<JsonElement> WaitForEventAsync(string eventType, string portId)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(3);
            var seen = new HashSet<string>(StringComparer.Ordinal);

            while (DateTime.UtcNow < deadline)
            {
                foreach (string raw in _messages)
                {
                    if (!seen.Add(raw))
                    {
                        continue;
                    }
                    using JsonDocument doc = JsonDocument.Parse(raw);
                    JsonElement root = doc.RootElement.Clone();
                    if (root.TryGetProperty("type", out var t) && t.GetString() == eventType &&
                        root.TryGetProperty("portId", out var p) && p.GetString() == portId)
                    {
                        return root;
                    }
                }

                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }
                await _signal.WaitAsync(remaining);
            }

            throw new TimeoutException($"Timed out waiting for '{eventType}' on '{portId}'.");
        }
    }

    [Theory]
    [InlineData("system", true, true)]
    [InlineData("system", false, false)]
    [InlineData("dark", true, false)]
    [InlineData("light", false, true)]
    public void Theme_FollowsSystemUnlessChosen(string theme, bool systemIsLight, bool expected)
    {
        var previous = AppSettings.SystemUsesLightTheme;
        try
        {
            AppSettings.SystemUsesLightTheme = () => systemIsLight;
            Assert.Equal(expected, new AppSettings { Theme = theme }.IsLightTheme);
            Assert.True(new AppSettings().FollowsSystemTheme);
        }
        finally
        {
            AppSettings.SystemUsesLightTheme = previous;
        }
    }
}
