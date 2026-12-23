using System.Text;
using System.Text.Json;
using EarPC.Bluetooth;
using EarPC.Linux.Core;
using Xunit;

namespace EarPC.Linux.Tests;

public sealed class LinuxPhase1Tests
{
    private readonly LinuxVirtualAssetRouter _router = new();

    [Theory]
    [InlineData("ear://ear.local/")]
    [InlineData("ear://ear.local/index.html")]
    [InlineData("https://ear.local/")]
    [InlineData("https://ear.local/index.html")]
    public void ResolvesDesktopIndexAndInjectsLinuxShim(string uri)
    {
        Assert.True(_router.TryResolve(uri, out var response));
        Assert.Equal("text/html; charset=utf-8", response.ContentType);

        var html = Encoding.UTF8.GetString(response.Content);
        Assert.Contains("/linux-theme.css", html, StringComparison.Ordinal);
        Assert.Contains("/linux-bridge-shim.js", html, StringComparison.Ordinal);
        Assert.Contains("/desktop-shell.js", html, StringComparison.Ordinal);
        Assert.Contains("scan_button-c", html, StringComparison.Ordinal);
        Assert.Contains("Open Linux Bluetooth Settings", html, StringComparison.Ordinal);
        Assert.Contains("Native Linux control companion", html, StringComparison.Ordinal);
        Assert.Contains("linux-edition-pill", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Windows Bluetooth Settings", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Native Windows", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolvesAllDiscoveredMainControlRoutesWithInjectedScripts()
    {
        var routes = _router.GetMainControlRoutes();
        Assert.True(routes.Count >= 20, $"Expected at least 20 MainControl routes, found {routes.Count}");
        Assert.True(_router.TryResolve("ear://ear.local/MainControl_twos", out var flatResp));
        Assert.True(_router.TryResolve("ear://ear.local/MainControl/MainControl_twos", out var nestedResp));
        Assert.Equal(flatResp.LogicalName, nestedResp.LogicalName);
        Assert.Equal("text/html; charset=utf-8", nestedResp.ContentType);

        foreach (var route in routes)
        {
            Assert.True(_router.TryResolve($"ear://ear.local{route}", out var earResp), $"Missing route on ear:// : {route}");
            Assert.True(_router.TryResolve($"https://ear.local{route}", out var httpsResp), $"Missing route on https:// : {route}");
            Assert.Equal("text/html; charset=utf-8", earResp.ContentType);
            Assert.Equal(earResp.LogicalName, httpsResp.LogicalName);

            var html = Encoding.UTF8.GetString(earResp.Content);
            Assert.Contains("/desktop-theme.css", html, StringComparison.Ordinal);
            Assert.Contains("/linux-theme.css", html, StringComparison.Ordinal);
            Assert.DoesNotContain("/linux-bridge-shim.js", html, StringComparison.Ordinal);
            Assert.DoesNotContain("/serial-polyfill.js", html, StringComparison.Ordinal);
            Assert.Contains("/desktop-shell.js", html, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("ear://ear.local/linux-bridge-shim.js", "application/javascript; charset=utf-8")]
    [InlineData("ear://ear.local/desktop-shell.js", "application/javascript; charset=utf-8")]
    [InlineData("ear://ear.local/serial-polyfill.js", "application/javascript; charset=utf-8")]
    [InlineData("ear://ear.local/desktop-theme.css", "text/css; charset=utf-8")]
    [InlineData("ear://ear.local/linux-theme.css", "text/css; charset=utf-8")]
    [InlineData("ear://ear.local/sw.js", "application/javascript; charset=utf-8")]
    [InlineData("ear://ear.local/icons/dark_mode.png", "image/png")]
    [InlineData("ear://ear.local/icons/light_mode.png", "image/png")]
    [InlineData("ear://ear.local/icons/transparent.png", "image/png")]
    public void ResolvesCoreAssetsIconsAndMimeTypes(string uri, string expectedMime)
    {
        Assert.True(_router.TryResolve(uri, out var response));
        Assert.Equal(expectedMime, response.ContentType);
        Assert.NotEmpty(response.Content);
    }

    [Theory]
    [InlineData("https://example.com/index.html")]
    [InlineData("http://ear.local/index.html")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ear://ear.local/../../etc/passwd")]
    [InlineData("ear://ear.local/%2e%2e/secrets")]
    [InlineData("ear://ear.local/does-not-exist-404.js")]
    public void RejectsExternalOriginsTraversalsAndUnknownAssets(string uri)
    {
        Assert.False(_router.TryResolve(uri, out _));
    }

    [Fact]
    public void BuildsStartupBootstrapAndThemeScriptsSafely()
    {
        var remembered = new List<RememberedBluetoothDevice>
        {
            new()
            {
                BluetoothAddress = "AA:BB:CC:DD:EE:FF",
                DeviceName = "Nothing Ear (a)",
                Sku = "111",
                ModelBase = "twos",
                ModelJson = "{}",
                LastConnectedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            }
        };

        var bootstrap = LinuxDesktopBridgeHelpers.BuildStartupBootstrapScript(
            "window.__shimTest = true;",
            "LIGHT",
            remembered,
            "window.__serialTest = true;");

        Assert.Contains("window.__shimTest = true;", bootstrap, StringComparison.Ordinal);
        Assert.Contains("window.__serialTest = true;", bootstrap, StringComparison.Ordinal);
        Assert.Contains("window.__earInitialTheme = \"light\";", bootstrap, StringComparison.Ordinal);
        Assert.Contains("AA:BB:CC:DD:EE:FF", bootstrap, StringComparison.Ordinal);
        Assert.Contains("\"bluetoothAddress\":\"AA:BB:CC:DD:EE:FF\"", bootstrap, StringComparison.Ordinal);
        Assert.DoesNotContain("\"BluetoothAddress\"", bootstrap, StringComparison.Ordinal);
        Assert.Contains("window.__earAppVersion = \"", bootstrap, StringComparison.Ordinal);
        Assert.Contains("window.__earPlatform = \"linux\";", bootstrap, StringComparison.Ordinal);
        Assert.Equal("2.1.1", LinuxDesktopBridgeHelpers.GetAppVersion());

        var mainControlHtml = LinuxVirtualAssetRouter.InjectDesktopLayerIntoMainControlHtml("<html><head><title>ear (web)</title></head><body></body></html>");
        Assert.DoesNotContain("serial-polyfill.js", mainControlHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("linux-bridge-shim.js", mainControlHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("desktop-shell.js", mainControlHtml, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("dark", LinuxDesktopBridgeHelpers.NormalizeTheme(null));
        Assert.Equal("dark", LinuxDesktopBridgeHelpers.NormalizeTheme("invalid"));
        Assert.Equal("light", LinuxDesktopBridgeHelpers.NormalizeTheme("Light"));

        var themeScript = LinuxDesktopBridgeHelpers.BuildApplyThemeScript("light");
        Assert.Contains("applyTheme(\"light\")", themeScript, StringComparison.Ordinal);
    }

    [Fact]
    public void ParsesHostMessageTypesAndValidatesExternalUris()
    {
        Assert.True(LinuxDesktopBridgeHelpers.TryParseHostMessageType("{\"type\":\"smokeCheck\",\"ok\":true}", out var type, out var doc));
        using (doc)
        {
            Assert.Equal("smokeCheck", type);
        }

        Assert.False(LinuxDesktopBridgeHelpers.TryParseHostMessageType("not-json", out _, out var badDoc));
        Assert.Null(badDoc);

        Assert.False(LinuxDesktopBridgeHelpers.TryParseHostMessageType("{\"ok\":true}", out _, out var missingTypeDoc));
        missingTypeDoc?.Dispose();

        Assert.True(LinuxDesktopBridgeHelpers.IsAllowedExternalUri("https://github.com/MR-1124/Nothing-Ear-PC", out var httpsUri));
        Assert.Equal("https", httpsUri?.Scheme);
        Assert.True(LinuxDesktopBridgeHelpers.IsAllowedExternalUri("http://localhost:8080/", out _));

        Assert.False(LinuxDesktopBridgeHelpers.IsAllowedExternalUri("ear://ear.local/index.html", out _));
        Assert.False(LinuxDesktopBridgeHelpers.IsAllowedExternalUri("javascript:alert(1)", out _));
        Assert.False(LinuxDesktopBridgeHelpers.IsAllowedExternalUri("file:///etc/passwd", out _));
    }

    [Fact]
    public void AppEnvironmentAndSettingsRoundTripWorkInPortableAndDesktopModes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "earpc-linux-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var baseDir = Path.Combine(tempRoot, "app");
            var xdgData = Path.Combine(tempRoot, "xdg-data");
            Directory.CreateDirectory(baseDir);
            Directory.CreateDirectory(xdgData);

            var installedEnv = AppEnvironment.Resolve(null, baseDir, xdgData, defaultPortable: false);
            Assert.False(installedEnv.IsPortable);
            Assert.Equal(Path.Combine(xdgData, AppEnvironment.AppFolderName), installedEnv.DataDirectory);

            var resolvedXdg = LinuxDesktopBridgeHelpers.ResolveLocalDataRoot("/custom/xdg", "/home/alice");
            Assert.Equal("/custom/xdg", resolvedXdg);
            var resolvedFallbackHome = LinuxDesktopBridgeHelpers.ResolveLocalDataRoot("", "/home/alice");
            Assert.False(string.IsNullOrWhiteSpace(resolvedFallbackHome));

            var portableFlagEnv = AppEnvironment.Resolve(["--portable"], baseDir, xdgData, defaultPortable: false);
            Assert.True(portableFlagEnv.IsPortable);
            Assert.Equal(Path.Combine(baseDir, "data"), portableFlagEnv.DataDirectory);

            var settings = new AppSettings { Theme = "light", CloseToTray = false };
            settings.UpsertRememberedDevice("11:22:33:44:55:66", "CMF Buds 2", "sku1", "cmf_buds_2", "{\"id\":1}");
            AppSettingsStore.Save(portableFlagEnv, settings);

            var reloaded = AppSettingsStore.Load(portableFlagEnv);
            Assert.Equal("light", reloaded.Theme);
            Assert.False(reloaded.CloseToTray);
            Assert.Single(reloaded.RememberedDevices);
            Assert.Equal("11:22:33:44:55:66", reloaded.RememberedDevices[0].BluetoothAddress);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
