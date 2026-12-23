using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace EarPC.Bluetooth;

/// <summary>
/// Updates a portable copy. A new version is downloaded beside the settings and started with <see cref="ApplyArg"/>
/// once the old one is about to exit; it then replaces the old file and starts it again.
/// The running file is never swapped, because .NET still reads parts of itself from it.
/// </summary>
public sealed class PortableUpdater(string dataDirectory, Func<string, string?>? readFileVersion = null)
{
    public const string AssetName = "NothingEarPC-Portable-win-x64.exe";
    public const string ApplyArg = "--apply-update";
    private const string FailedFileName = "failed.txt";
    private const long MaxDownloadBytes = 500_000_000;

    private static readonly SemaphoreSlim DownloadLock = new(1, 1);
    private readonly Func<string, string?> _readFileVersion =
        readFileVersion ?? (path => FileVersionInfo.GetVersionInfo(path).FileVersion);

    public string Folder { get; } = Path.Combine(dataDirectory, "update");
    public string StagedPath => Path.Combine(Folder, AssetName);

    /// <summary>Path of a downloaded version newer than the current one, or null.</summary>
    public string? FindReady(string currentVersion)
    {
        if (!File.Exists(StagedPath) || File.Exists(Path.Combine(Folder, FailedFileName)))
        {
            return null;
        }
        return UpdateChecker.TryParseVersion(_readFileVersion(StagedPath), out var staged) &&
               UpdateChecker.TryParseVersion(currentVersion, out var current) && staged > current
            ? StagedPath
            : null;
    }

    /// <summary>Removes an update that was already installed or could not be installed.</summary>
    public void CleanUp()
    {
        try
        {
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still in use by the finishing update; the next start removes it.
        }
    }

    public async Task DownloadAsync(UpdateCheckResult update, HttpClient? httpClient = null, CancellationToken token = default)
    {
        if (update.DownloadUrl is null || update.Sha256 is null)
        {
            throw new InvalidOperationException("The release has no verifiable portable file.");
        }

        await DownloadLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (FindReady(update.CurrentVersion) is not null)
            {
                return;
            }
            CleanUp();
            Directory.CreateDirectory(Folder);
            string partial = StagedPath + ".part";
            try
            {
                await DownloadFileAsync(update, partial, httpClient, token).ConfigureAwait(false);

                // A release whose file carries another version would be installed again on every start.
                if (!UpdateChecker.TryParseVersion(_readFileVersion(partial), out var actual) ||
                    !UpdateChecker.TryParseVersion(update.LatestVersion, out var expected) || actual != expected)
                {
                    throw new InvalidDataException("The downloaded file has an unexpected version.");
                }
                File.Move(partial, StagedPath, overwrite: true);
            }
            catch
            {
                File.Delete(partial);
                throw;
            }
        }
        finally
        {
            DownloadLock.Release();
        }
    }

    private static async Task DownloadFileAsync(UpdateCheckResult update, string path, HttpClient? httpClient, CancellationToken token)
    {
        using HttpClient? ownClient = httpClient is null ? new HttpClient { Timeout = Timeout.InfiniteTimeSpan } : null;
        ownClient?.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NothingEarPC-Updater", "1.0"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(30));

        using var response = await (httpClient ?? ownClient!)
            .GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false))
        await using (var target = File.Create(path))
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
            {
                if ((total += read) > MaxDownloadBytes)
                {
                    throw new InvalidDataException("The downloaded file is too large.");
                }
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), limit.Token).ConfigureAwait(false);
            }
        }

        if (!string.Equals(Convert.ToHexString(hash.GetHashAndReset()), update.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The downloaded file does not match its checksum.");
        }
    }

    /// <summary>Starts the downloaded version, which waits for this process to exit before replacing its file.</summary>
    public static void StartApply(string stagedPath, string targetPath, bool startMinimized)
    {
        var info = new ProcessStartInfo(stagedPath) { UseShellExecute = false };
        info.ArgumentList.Add(ApplyArg);
        info.ArgumentList.Add(targetPath);
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        if (startMinimized)
        {
            info.ArgumentList.Add("--startup");
        }
        using var _ = Process.Start(info);
    }

    /// <summary>Runs inside the downloaded version. The old file stays intact unless the whole copy succeeded.</summary>
    public static async Task ApplyAsync(string stagedPath, string targetPath, int oldProcessId, bool startMinimized)
    {
        string copy = targetPath + ".new";
        try
        {
            await WaitForExitAsync(oldProcessId).ConfigureAwait(false);
            File.Copy(stagedPath, copy, overwrite: true);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(copy, targetPath, overwrite: true);
                    break;
                }
                catch (Exception ex) when (attempt < 10 && ex is (IOException or UnauthorizedAccessException))
                {
                    // Antivirus or a closing process may hold the old file for a moment.
                    await Task.Delay(500).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            // Without this mark the old version would try the same update on every start.
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(stagedPath)!, FailedFileName), ex.Message);
            try { File.Delete(copy); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        var info = new ProcessStartInfo(targetPath) { UseShellExecute = false };
        if (startMinimized)
        {
            info.ArgumentList.Add("--startup");
        }
        using var _ = Process.Start(info);
    }

    private static async Task WaitForExitAsync(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(1)).ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
    }
}
