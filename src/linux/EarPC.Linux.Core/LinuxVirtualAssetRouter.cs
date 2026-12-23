using System.Collections.Frozen;
using System.Reflection;
using System.Text;
using EarPC.Bluetooth;

namespace EarPC.Linux.Core;

public sealed record VirtualAssetResponse(
    byte[] Content,
    string ContentType,
    string LogicalName,
    int StatusCode = 200);

/// <summary>
/// Resolves embedded desktop UI and upstream ear-web assets for custom <c>ear://ear.local/</c>
/// (WebKitGTK) and <c>https://ear.local/</c> URIs without modifying shared Windows assets.
/// </summary>
public sealed class LinuxVirtualAssetRouter
{
    public const string CustomScheme = "ear";
    public const string CustomOrigin = "ear://ear.local";

    private const string DesktopPrefix = "desktop-ui/";
    private const string EarWebPrefix = "ear-web/";
    private const string MainControlSegmentPrefix = "MainControl_";

    private static readonly FrozenDictionary<string, string> MimeTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".html"] = "text/html; charset=utf-8",
            [".htm"] = "text/html; charset=utf-8",
            [".js"] = "application/javascript; charset=utf-8",
            [".mjs"] = "application/javascript; charset=utf-8",
            [".css"] = "text/css; charset=utf-8",
            [".json"] = "application/json; charset=utf-8",
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".svg"] = "image/svg+xml",
            [".webp"] = "image/webp",
            [".ico"] = "image/x-icon",
            [".woff"] = "font/woff",
            [".woff2"] = "font/woff2",
            [".ttf"] = "font/ttf",
            [".otf"] = "font/otf",
            [".wav"] = "audio/wav",
            [".mp3"] = "audio/mpeg",
            [".bin"] = "application/octet-stream",
            [".txt"] = "text/plain; charset=utf-8"
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private readonly Assembly _resourceAssembly;
    private readonly FrozenDictionary<string, string> _resourceMap;
    private readonly string _platform;

    public LinuxVirtualAssetRouter(Assembly? resourceAssembly = null, string platform = "Linux")
    {
        _platform = platform;
        _resourceAssembly = resourceAssembly ?? typeof(LinuxVirtualAssetRouter).Assembly;
        _resourceMap = _resourceAssembly
            .GetManifestResourceNames()
            .ToFrozenDictionary(
                name => name.Replace('\\', '/'),
                name => name,
                StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> GetMainControlRoutes()
    {
        const string prefix = "ear-web/MainControl/MainControl_";
        const string suffix = ".html";
        var routes = new List<string>();
        foreach (var key in _resourceMap.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var segment = key.Substring(prefix.Length, key.Length - prefix.Length - suffix.Length);
                if (!string.IsNullOrWhiteSpace(segment) && !segment.Contains('/'))
                {
                    routes.Add($"/{MainControlSegmentPrefix}{segment}");
                }
            }
        }

        routes.Sort(StringComparer.OrdinalIgnoreCase);
        return routes;
    }

    public bool TryGetEmbeddedResource(string logicalName, out byte[] content)
    {
        var normalized = logicalName.Replace('\\', '/').TrimStart('/');
        if (_resourceMap.TryGetValue(normalized, out var actualName))
        {
            content = ReadManifestBytes(actualName);
            return true;
        }

        content = Array.Empty<byte>();
        return false;
    }

    public bool TryResolve(string uriString, out VirtualAssetResponse response)
    {
        response = default!;
        if (!Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var isSupportedScheme =
            uri.Scheme.Equals(CustomScheme, StringComparison.OrdinalIgnoreCase) ||
            uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

        if (!isSupportedScheme || !uri.Host.Equals(BluetoothProtocolConstants.VirtualHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var unescapedPath = Uri.UnescapeDataString(uri.AbsolutePath);
        if (!TryNormalizeRelativePath(unescapedPath, out var relativePath))
        {
            return false;
        }

        if (string.IsNullOrEmpty(relativePath) ||
            relativePath.Equals("index.html", StringComparison.OrdinalIgnoreCase))
        {
            if (TryReadResource(DesktopPrefix + "index.html", out var indexBytes))
            {
                var injectedIndex = InjectLinuxShimIntoHtml(Encoding.UTF8.GetString(indexBytes), _platform);
                response = new VirtualAssetResponse(
                    Encoding.UTF8.GetBytes(injectedIndex),
                    "text/html; charset=utf-8",
                    DesktopPrefix + "index.html");
                return true;
            }
        }

        if (relativePath.Equals("sw.js", StringComparison.OrdinalIgnoreCase))
        {
            const string noopServiceWorker =
                "self.addEventListener('install', () => self.skipWaiting());\n" +
                "self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()));\n";
            response = new VirtualAssetResponse(
                Encoding.UTF8.GetBytes(noopServiceWorker),
                "application/javascript; charset=utf-8",
                "virtual/sw.js");
            return true;
        }

        var trimmedRoute = relativePath.TrimEnd('/');
        var mainControlSlug = string.Empty;
        if (trimmedRoute.StartsWith(MainControlSegmentPrefix, StringComparison.OrdinalIgnoreCase))
        {
            mainControlSlug = trimmedRoute[MainControlSegmentPrefix.Length..];
        }
        else if (trimmedRoute.StartsWith("MainControl/" + MainControlSegmentPrefix, StringComparison.OrdinalIgnoreCase))
        {
            mainControlSlug = trimmedRoute[("MainControl/" + MainControlSegmentPrefix).Length..];
        }

        if (!string.IsNullOrWhiteSpace(mainControlSlug) && !mainControlSlug.Contains('/'))
        {
            var fileSlug = mainControlSlug.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                ? mainControlSlug
                : $"{mainControlSlug}.html";
            var logicalHtml = $"{EarWebPrefix}MainControl/{MainControlSegmentPrefix}{fileSlug}";
            if (TryReadResource(logicalHtml, out var rawHtmlBytes))
            {
                var injectedHtml = InjectDesktopLayerIntoMainControlHtml(Encoding.UTF8.GetString(rawHtmlBytes));
                response = new VirtualAssetResponse(
                    Encoding.UTF8.GetBytes(injectedHtml),
                    "text/html; charset=utf-8",
                    logicalHtml);
                return true;
            }
        }

        var desktopCandidate = DesktopPrefix + relativePath;
        if (TryReadResource(desktopCandidate, out var desktopBytes))
        {
            response = new VirtualAssetResponse(
                desktopBytes,
                GetMimeType(desktopCandidate),
                desktopCandidate);
            return true;
        }

        var earWebCandidate = EarWebPrefix + relativePath;
        if (TryReadResource(earWebCandidate, out var earWebBytes))
        {
            response = new VirtualAssetResponse(
                earWebBytes,
                GetMimeType(earWebCandidate),
                earWebCandidate);
            return true;
        }

        if (!Path.HasExtension(trimmedRoute))
        {
            var earWebIndexCandidate = $"{EarWebPrefix}{trimmedRoute}/index.html";
            if (TryReadResource(earWebIndexCandidate, out var earWebIndexBytes))
            {
                response = new VirtualAssetResponse(
                    earWebIndexBytes,
                    "text/html; charset=utf-8",
                    earWebIndexCandidate);
                return true;
            }
        }

        return false;
    }

    internal static bool TryNormalizeRelativePath(string rawPath, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains('\0'))
        {
            return rawPath == "/";
        }

        var replaced = rawPath.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrEmpty(replaced))
        {
            return true;
        }

        var segments = replaced.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (segment is "." or "..")
            {
                return false;
            }
        }

        normalized = string.Join('/', segments);
        return true;
    }

    internal static string InjectLinuxShimIntoHtml(string html, string platform = "Linux")
    {
        html = LocalizeLinuxIndexHtml(html, platform);

        const string injection =
            "<link rel=\"stylesheet\" href=\"/linux-theme.css\" />\n" +
            "  <script src=\"/linux-bridge-shim.js\"></script>";

        if (html.Contains("linux-theme.css", StringComparison.OrdinalIgnoreCase) &&
            html.Contains("linux-bridge-shim.js", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        var headCloseIndex = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        if (headCloseIndex < 0)
        {
            return injection + "\n" + html;
        }

        return html.Insert(headCloseIndex, $"  {injection}\n");
    }

    internal static string LocalizeLinuxIndexHtml(string html, string platform = "Linux")
    {
        if (string.IsNullOrEmpty(html))
        {
            return html;
        }

        // Replace Windows-specific copy without modifying shared Windows WebAssets.
        var bluetoothStack = platform == "Linux" ? " (BlueZ)" : "";
        html = html
            .Replace(
                "Native Windows control companion for Nothing &amp; CMF audio devices.",
                $"Native {platform} control companion for Nothing &amp; CMF audio devices.",
                StringComparison.Ordinal)
            .Replace(
                "Native Windows control companion for Nothing & CMF audio devices.",
                $"Native {platform} control companion for Nothing & CMF audio devices.",
                StringComparison.Ordinal)
            .Replace(
                "Open Windows Bluetooth Settings",
                $"Open {platform} Bluetooth Settings",
                StringComparison.Ordinal)
            .Replace(
                "Pair your Nothing or CMF audio device in Windows Bluetooth Settings.",
                $"Pair your Nothing or CMF audio device in {platform} Bluetooth Settings{bluetoothStack}.",
                StringComparison.Ordinal)
            .Replace(
                "Ensure they are connected in Windows Bluetooth Settings",
                $"Ensure they are connected in {platform} Bluetooth Settings{bluetoothStack}",
                StringComparison.Ordinal)
            .Replace(
                "loading=\"lazy\" />",
                "loading=\"eager\" />",
                StringComparison.Ordinal);

        if (!html.Contains("linux-edition-pill", StringComparison.Ordinal))
        {
            const string titleMarker = "<div class=\"brand-title\">ear (pc)</div>";
            var pillMarkup =
                "<div class=\"brand-title\">ear (pc)</div>\n" +
                $"                    <div class=\"linux-edition-pill\"><span class=\"linux-edition-dot\"></span>{(platform == "Linux" ? "LINUX · BLUEZ" : "MACOS")}</div>";
            html = html.Replace(titleMarker, pillMarkup, StringComparison.Ordinal);
        }

        return html;
    }

    internal static string InjectDesktopLayerIntoMainControlHtml(string html)
    {
        // Note: linux-bridge-shim.js and serial-polyfill.js are injected at DocumentStart via
        // BuildStartupBootstrapScript(); do not double-inject them here.
        const string injection =
            "  <link rel=\"stylesheet\" href=\"/desktop-theme.css\" />\n" +
            "  <link rel=\"stylesheet\" href=\"/linux-theme.css\" />\n" +
            "  <script src=\"/desktop-shell.js\"></script>\n";

        html = html.Replace("<title>ear (web)</title>", "<title>Nothing Ear (PC)</title>", StringComparison.OrdinalIgnoreCase);

        var headCloseIndex = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        if (headCloseIndex < 0)
        {
            return injection + html;
        }

        return html.Insert(headCloseIndex, injection);
    }

    private bool TryReadResource(string logicalPath, out byte[] bytes)
    {
        if (!_resourceMap.TryGetValue(logicalPath, out var actualName))
        {
            bytes = Array.Empty<byte>();
            return false;
        }

        bytes = ReadManifestBytes(actualName);
        return true;
    }

    private byte[] ReadManifestBytes(string actualName)
    {
        using var stream = _resourceAssembly.GetManifestResourceStream(actualName)
            ?? throw new InvalidOperationException($"Missing embedded asset stream '{actualName}'.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public static string GetMimeType(string path)
    {
        var ext = Path.GetExtension(path);
        return MimeTypes.TryGetValue(ext, out var mime)
            ? mime
            : "application/octet-stream";
    }
}
