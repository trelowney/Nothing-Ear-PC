using System.Text.Json;
using EarPC.Bluetooth;

namespace EarPC.Linux.Core;

/// <summary>
/// Platform-agnostic helpers for WebKitGTK user scripts, host-to-JS message formatting,
/// incoming JS message parsing, and safe external URI checks.
/// </summary>
public static class LinuxDesktopBridgeHelpers
{
    public static string NormalizeTheme(string? theme) =>
        string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";

    public static string ResolveLocalDataRoot(string? xdgDataHome = null, string? homeDir = null)
    {
        var xdg = !string.IsNullOrWhiteSpace(xdgDataHome)
            ? xdgDataHome
            : Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
        {
            return xdg.Trim();
        }

        var special = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!string.IsNullOrWhiteSpace(special))
        {
            return special;
        }

        var home = !string.IsNullOrWhiteSpace(homeDir)
            ? homeDir
            : Environment.GetEnvironmentVariable("HOME");
        if (!string.IsNullOrWhiteSpace(home))
        {
            return Path.Combine(home.Trim(), ".local", "share");
        }

        return Path.Combine(Path.GetTempPath(), "NothingEarPC-data");
    }

    public static string GetAppVersion()
    {
        var ver = typeof(LinuxDesktopBridgeHelpers).Assembly.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "2.0.0";
    }

    private static readonly JsonSerializerOptions CamelCaseJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string SerializeRememberedDevices(IReadOnlyList<RememberedBluetoothDevice> rememberedDevices)
    {
        var dto = rememberedDevices
            .OrderByDescending(d => d.LastConnectedUtc)
            .Select(d => new
            {
                bluetoothAddress = d.BluetoothAddress,
                deviceName = d.DeviceName,
                sku = d.Sku,
                modelBase = d.ModelBase,
                modelJson = d.ModelJson
            });
        return JsonSerializer.Serialize(dto, CamelCaseJsonOptions);
    }

    public static string BuildStartupBootstrapScript(
        string shimSource,
        string initialTheme,
        IReadOnlyList<RememberedBluetoothDevice> rememberedDevices,
        string? serialPolyfillSource = null,
        string? appVersion = null,
        string platform = "linux")
    {
        var normalizedTheme = NormalizeTheme(initialTheme);
        var rememberedJson = SerializeRememberedDevices(rememberedDevices);
        var themeJson = JsonSerializer.Serialize(normalizedTheme);
        var versionJson = JsonSerializer.Serialize(string.IsNullOrWhiteSpace(appVersion) ? GetAppVersion() : appVersion);

        var script = $"{shimSource}\n" +
                     $"window.__earInitialTheme = {themeJson};\n" +
                     $"window.__earRememberedDevices = {rememberedJson};\n" +
                     $"window.__earAppVersion = {versionJson};\n" +
                     $"window.__earPlatform = \"{platform}\";\n";

        if (!string.IsNullOrWhiteSpace(serialPolyfillSource))
        {
            script += $"\n{serialPolyfillSource}\n";
        }

        return script;
    }

    public static string BuildReceiveHostMessageScript(string rawJson)
    {
        return $"window.__earReceiveHostMessage && window.__earReceiveHostMessage({rawJson});";
    }

    public static string BuildApplyThemeScript(string theme)
    {
        var normalizedTheme = NormalizeTheme(theme);
        var themeJson = JsonSerializer.Serialize(normalizedTheme);
        return $"window.earDesktop && typeof window.earDesktop.applyTheme === 'function' && window.earDesktop.applyTheme({themeJson});";
    }

    public static bool TryParseHostMessageType(string rawJson, out string? type, out JsonDocument? document)
    {
        type = null;
        document = null;
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return false;
        }

        try
        {
            document = JsonDocument.Parse(rawJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("type", out var typeProp) &&
                typeProp.ValueKind == JsonValueKind.String)
            {
                type = typeProp.GetString();
                return !string.IsNullOrWhiteSpace(type);
            }

            return false;
        }
        catch (JsonException)
        {
            document?.Dispose();
            document = null;
            return false;
        }
    }

    public static bool IsAllowedExternalUri(string? url, out Uri? parsedUri)
    {
        parsedUri = null;
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var candidate))
        {
            return false;
        }

        if (candidate.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
            candidate.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            parsedUri = candidate;
            return true;
        }

        return false;
    }
}
