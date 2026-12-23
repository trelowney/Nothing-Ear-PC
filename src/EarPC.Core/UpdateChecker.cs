using System.Net.Http.Headers;
using System.Text.Json;

namespace EarPC.Bluetooth;

public sealed record UpdateCheckResult(
    bool Success,
    bool UpdateAvailable,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? Error = null,
    string? DownloadUrl = null,
    string? Sha256 = null);

/// <summary>
/// Cross-platform GitHub Releases update checker comparing semantic versions.
/// </summary>
public static class UpdateChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/trelowney/Nothing-Ear-PC/releases/latest";
    public const string RepositoryUrl = "https://github.com/trelowney/Nothing-Ear-PC";
    public const string ReleasesPageUrl = "https://github.com/trelowney/Nothing-Ear-PC/releases/latest";

    private static readonly HttpClient DefaultClient = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("NothingEarPC-UpdateChecker/2.0");
        return client;
    }

    private const string DownloadUrlPrefix = "https://github.com/trelowney/Nothing-Ear-PC/releases/download/";

    /// <summary>Finds a file of a release together with the checksum GitHub calculated for it.</summary>
    private static (string? Url, string? Sha256) FindAsset(JsonElement release, string assetName)
    {
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.TryGetProperty("name", out var name) && name.GetString() == assetName &&
                    asset.TryGetProperty("browser_download_url", out var urlEl) && urlEl.GetString() is { } url &&
                    url.StartsWith(DownloadUrlPrefix, StringComparison.OrdinalIgnoreCase) &&
                    asset.TryGetProperty("digest", out var digestEl) && digestEl.GetString() is { } digest &&
                    digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    return (url, digest["sha256:".Length..]);
                }
            }
        }
        return (null, null);
    }

    public static bool TryParseVersion(string? raw, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }

        var dashIdx = cleaned.IndexOf('-');
        if (dashIdx >= 0)
        {
            cleaned = cleaned[..dashIdx];
        }

        var plusIdx = cleaned.IndexOf('+');
        if (plusIdx >= 0)
        {
            cleaned = cleaned[..plusIdx];
        }

        if (!Version.TryParse(cleaned, out var parsed))
        {
            return false;
        }

        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build),
            Math.Max(0, parsed.Revision));
        return true;
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(
        string currentVersion,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default,
        bool portable = true)
    {
        if (!TryParseVersion(currentVersion, out var current) || current is null)
        {
            return new UpdateCheckResult(false, false, currentVersion, null, null, "Invalid current version string.");
        }

        try
        {
            var client = httpClient ?? DefaultClient;
            using var response = await client.GetAsync(LatestReleaseApiUrl, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // The repository has no published release yet, so there is nothing newer.
                return new UpdateCheckResult(true, false, currentVersion, null, ReleasesPageUrl);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    false,
                    false,
                    currentVersion,
                    null,
                    ReleasesPageUrl,
                    $"GitHub API returned {(int)response.StatusCode}.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() : ReleasesPageUrl;

            if (!TryParseVersion(tagName, out var latest) || latest is null)
            {
                return new UpdateCheckResult(false, false, currentVersion, tagName, htmlUrl, "Could not parse release tag.");
            }

            var (downloadUrl, sha256) = FindAsset(root, AppUpdater.AssetFor(portable));
            var displayLatest = $"{latest.Major}.{latest.Minor}.{latest.Build}";
            return new UpdateCheckResult(
                true,
                latest > current,
                currentVersion,
                displayLatest,
                string.IsNullOrWhiteSpace(htmlUrl) ? ReleasesPageUrl : htmlUrl,
                DownloadUrl: downloadUrl,
                Sha256: sha256);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, false, currentVersion, null, ReleasesPageUrl, ex.Message);
        }
    }
}
