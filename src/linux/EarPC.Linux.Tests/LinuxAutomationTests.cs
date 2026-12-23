using System.Diagnostics;
using System.Text;
using EarPC.Bluetooth;
using EarPC.Linux.Bluetooth;
using EarPC.Linux.Core;
using Xunit;

namespace EarPC.Linux.Tests;

public sealed class LinuxAutomationTests
{
    [Theory]
    [InlineData("/usr/lib/firefox/firefox", "firefox", "firefox", "firefox")]
    [InlineData("/usr/bin/python3.12", "/usr/bin/python3|/usr/bin/lutris", "lutris", "lutris")]
    [InlineData("/usr/lib/wine/wine64-preloader", "C:\\Games\\Hra.exe", "Hra.exe", "Hra")]
    [InlineData("/opt/app/app (deleted)", "/opt/app/app", "app", "app")]
    [InlineData(null, "", "kthreadd", "kthreadd")]
    public void ChoosesTheNameAUserWouldType(string? exe, string args, string comm, string expected) =>
        Assert.Equal(expected, LinuxProgramMonitor.ChooseName(exe, args.Split('|'), comm));

    [Fact]
    public void FindsARunningProgram()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }
        using var sleeper = Process.Start("sleep", "20");
        try
        {
            // The child is a copy of this process until it starts the program.
            Assert.True(SpinWait.SpinUntil(() => LinuxProgramMonitor.GetProgramName(sleeper.Id) == "sleep" ||
                                                 LinuxProgramMonitor.GetRunningPrograms().Contains("sleep"), 5000));
        }
        finally
        {
            sleeper.Kill();
        }
    }

    [Theory]
    [InlineData("Ctrl+Alt+A", X11Keys.Control | X11Keys.Alt, 'a')]
    [InlineData("Ctrl+Shift+5", X11Keys.Control | X11Keys.Shift, '5')]
    [InlineData("Win+F12", X11Keys.Super, 0xFFC9)]
    public void TranslatesShortcutsToX11(string text, uint modifiers, int keySym)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var gesture));
        Assert.Equal(modifiers, X11Keys.ToModifiers(gesture!));
        Assert.Equal((uint)keySym, X11Keys.ToKeySym(gesture!));
    }

    [Fact]
    public void RecognizesLdac()
    {
        Assert.True(BlueZTransport.IsLdac((byte)0xFF, new byte[] { 0x2D, 1, 0, 0, 0xAA, 0, 4, 1 }));
        Assert.False(BlueZTransport.IsLdac((byte)0xFF, new byte[] { 0xD7, 0, 0, 0, 0x24, 0 })); // aptX HD
        Assert.False(BlueZTransport.IsLdac((byte)0, new byte[] { 0x21, 0x15, 2, 0x35 }));
    }

    [Fact]
    public void ServesTheCompanionPage()
    {
        var router = new LinuxVirtualAssetRouter();
        Assert.True(router.TryResolve("ear://ear.local/companion.html", out var page));
        Assert.Contains("companion.js", Encoding.UTF8.GetString(page.Content));
        Assert.True(router.TryResolve("ear://ear.local/companion.js", out var script));
        Assert.StartsWith("application/javascript", script.ContentType);
        Assert.True(router.TryGetEmbeddedResource("desktop-ui/ear-i18n.js", out _));
    }

    [Fact]
    public async Task MonitorTellsWhichRememberedHeadphonesAreConnected()
    {
        var settings = new AppSettings { AutoConnectRemembered = false };
        settings.UpsertRememberedDevice("AA:BB:CC:11:22:33", "Mock", "FEB1C7", "B171", "{}");
        settings.UpsertRememberedDevice("AA:BB:CC:00:00:00", "Away", "FEB1C7", "B171", "{}");
        var reported = new TaskCompletionSource<IReadOnlyDictionary<string, bool>>();
        var bridge = new SerialBridgeHost(new MockNothingBluetoothTransport(), new Picker(), new Messenger());
        await using var monitor = new RememberedConnectionMonitor(
            bridge, () => settings, () => true, (_, _) => Task.CompletedTask, s => reported.TrySetResult(s), () => true);
        monitor.Start();

        var status = await reported.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(status["AA:BB:CC:11:22:33"]);
        Assert.False(status["AA:BB:CC:00:00:00"]);
    }

    private sealed class Messenger : IWebBridgeMessenger
    {
        public void PostJson(string json) { }
    }

    private sealed class Picker : IDevicePicker
    {
        public Task<BluetoothDeviceChoice?> PickDeviceAsync(
            IReadOnlyList<BluetoothDeviceChoice> choices, Func<Task<IReadOnlyList<BluetoothDeviceChoice>>> refresh,
            CancellationToken cancellationToken) => Task.FromResult<BluetoothDeviceChoice?>(null);
    }
}
