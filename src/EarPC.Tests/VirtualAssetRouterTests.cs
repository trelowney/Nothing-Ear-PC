using System.Text;
using System.Text.Json;
using EarPC.App.Services;
using EarPC.Bluetooth;
using Xunit;

namespace EarPC.Tests;

public sealed class VirtualAssetRouterTests
{
    private readonly VirtualAssetRouter _router = new();

    public static IEnumerable<object[]> AllMainControlRoutes() =>
    [
        ["MainControl_cleffa"],
        ["MainControl_corsola"],
        ["MainControl_crobat"],
        ["MainControl_donphan"],
        ["MainControl_elekid"],
        ["MainControl_espeon"],
        ["MainControl_feraligator"],
        ["MainControl_flaaffy"],
        ["MainControl_forretress"],
        ["MainControl_girafarig"],
        ["MainControl_gligar"],
        ["MainControl_hoothoot"],
        ["MainControl_hoppip"],
        ["MainControl_igglybuff"],
        ["MainControl_jumpluff"],
        ["MainControl_lanturn"],
        ["MainControl_nothing_connected"],
        ["MainControl_one"],
        ["MainControl_sticks"],
        ["MainControl_two"],
        ["MainControl_twos"]
    ];

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    public void RootAndIndex_ServeDesktopLayerIndexHtml(string path)
    {
        bool handled = _router.TryResolve($"{BluetoothProtocolConstants.VirtualOrigin}{path}", out VirtualAssetResponse res);

        Assert.True(handled);
        Assert.Equal(200, res.StatusCode);
        Assert.Equal("text/html; charset=utf-8", res.ContentType);

        string html = Encoding.UTF8.GetString(res.Body);
        Assert.Contains("ear (pc)", html, StringComparison.Ordinal);
        Assert.Contains("scan_button-c", html, StringComparison.Ordinal);
        Assert.Contains("desktop-theme.css", html, StringComparison.Ordinal);
        Assert.Contains("desktop-shell.js", html, StringComparison.Ordinal);
        Assert.Contains("MR-1124", html, StringComparison.Ordinal);
        Assert.Contains("connection-error-box", html, StringComparison.Ordinal);
        Assert.Contains("readWithTimeout", html, StringComparison.Ordinal);
        Assert.Contains("earDesktopAutoConnect", html, StringComparison.Ordinal);
        Assert.Contains("findModelByDeviceName", html, StringComparison.Ordinal);
        Assert.Contains("findRememberedDeviceModel", html, StringComparison.Ordinal);
        Assert.Contains("https://github.com/trelowney/Nothing-Ear-PC/issues", html, StringComparison.Ordinal);
        Assert.Contains("https://buymeacoffee.com/mr1124", html, StringComparison.Ordinal);
        Assert.DoesNotContain("ear-web", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("discord.gg", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ko-fi.com", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("max-height: 500px", html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(AllMainControlRoutes))]
    public void ExtensionlessMainControlRoutes_ResolveAndInjectDesktopLayer(string route)
    {
        bool handled = _router.TryResolve($"{BluetoothProtocolConstants.VirtualOrigin}/{route}", out VirtualAssetResponse res);

        Assert.True(handled);
        Assert.Equal(200, res.StatusCode);
        Assert.Equal("text/html; charset=utf-8", res.ContentType);

        string html = Encoding.UTF8.GetString(res.Body);
        Assert.Contains("/desktop-theme.css", html, StringComparison.Ordinal);
        Assert.Contains("/desktop-shell.js", html, StringComparison.Ordinal);
        Assert.Contains("<title>Nothing Ear (PC)</title>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void EarConfigJson_ResolvesAsValidJsonArray()
    {
        bool handled = _router.TryResolve($"{BluetoothProtocolConstants.VirtualOrigin}/js/ear_config_file.json", out VirtualAssetResponse res);

        Assert.True(handled);
        Assert.Equal(200, res.StatusCode);
        Assert.Equal("application/json; charset=utf-8", res.ContentType);

        using JsonDocument doc = JsonDocument.Parse(res.Body);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.True(doc.RootElement.GetArrayLength() > 10);
    }

    [Theory]
    [InlineData("/js/bluetooth_socket.js", "application/javascript; charset=utf-8")]
    [InlineData("/js/nothing_connected.js", "application/javascript; charset=utf-8")]
    [InlineData("/desktop-theme.css", "text/css; charset=utf-8")]
    [InlineData("/desktop-shell.js", "application/javascript; charset=utf-8")]
    [InlineData("/serial-polyfill.js", "application/javascript; charset=utf-8")]
    [InlineData("/global.css", "text/css; charset=utf-8")]
    [InlineData("/tailwind.css", "text/css; charset=utf-8")]
    [InlineData("/assets/b171_black_duo.webp", "image/webp")]
    [InlineData("/fonts/ndot_55.otf", "font/otf")]
    [InlineData("/icons/256x256.png", "image/png")]
    [InlineData("/icons/16x16.png", "image/png")]
    [InlineData("/icons/dark_mode.png", "image/png")]
    [InlineData("/icons/light_mode.png", "image/png")]
    [InlineData("/icons/transparent.png", "image/png")]
    [InlineData("/sw.js", "application/javascript; charset=utf-8")]
    public void CoreStaticAssets_ResolveWithExpectedMimeTypes(string path, string expectedMime)
    {
        bool handled = _router.TryResolve($"{BluetoothProtocolConstants.VirtualOrigin}{path}", out VirtualAssetResponse res);

        Assert.True(handled);
        Assert.Equal(200, res.StatusCode);
        Assert.Equal(expectedMime, res.ContentType);
        Assert.NotEmpty(res.Body);
    }

    [Fact]
    public void ExternalOrigin_IsNotHandledByVirtualRouter()
    {
        bool handled = _router.TryResolve("https://github.com/radiance-project/ear-web", out _);
        Assert.False(handled);
    }

    [Fact]
    public void UnknownVirtualPath_Returns404()
    {
        bool handled = _router.TryResolve($"{BluetoothProtocolConstants.VirtualOrigin}/does/not/exist.txt", out VirtualAssetResponse res);

        Assert.True(handled);
        Assert.Equal(404, res.StatusCode);
    }

    [Fact]
    public void PathTraversal_IsRejected()
    {
        Assert.Null(VirtualAssetRouter.NormalizeRelativePath("/js/../secret.txt"));
        Assert.Null(VirtualAssetRouter.NormalizeRelativePath("/js/%2e%2e/secret.txt"));

        bool handled = _router.TryResolve($"{BluetoothProtocolConstants.VirtualOrigin}/js/../ear-web/res/index.html", out VirtualAssetResponse res);

        Assert.True(handled);
        Assert.Equal(404, res.StatusCode);
    }
}
