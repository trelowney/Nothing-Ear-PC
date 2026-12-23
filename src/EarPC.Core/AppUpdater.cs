using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace EarPC.Bluetooth;

/// <summary>
/// Downloads a new version beside the settings and installs it once the running one has exited.
/// A portable copy is replaced by the downloaded file. An installed copy runs the downloaded MSI from a helper copy
/// of itself. The running file is never swapped, because .NET still reads parts of itself from it.
/// </summary>
public sealed class AppUpdater
{
    public const string PortableAsset = "NothingEarPC-Portable-win-x64.exe";
    public const string InstallerAsset = "NothingEarPC-Setup-win-x64.msi";
    public const string ApplyArg = "--apply-update";
    // The installer closes every NothingEarPC.exe, so the helper needs another name.
    private const string HelperFileName = "NothingEarPC-Updater.exe";
    private const string FailedFileName = "failed.txt";
    private const string VersionFileName = "version.txt";
    private const long MaxDownloadBytes = 500_000_000;

    private static readonly SemaphoreSlim DownloadLock = new(1, 1);
    private readonly bool _portable;
    private readonly Func<string, string?> _readFileVersion;

    public AppUpdater(string dataDirectory, bool portable, Func<string, string?>? readFileVersion = null)
    {
        _portable = portable;
        _readFileVersion = readFileVersion ?? (path => FileVersionInfo.GetVersionInfo(path).FileVersion);
        Folder = Path.Combine(dataDirectory, "update");
    }

    public static string AssetFor(bool portable) => portable ? PortableAsset : InstallerAsset;

    public string Folder { get; }
    public string StagedPath => Path.Combine(Folder, AssetFor(_portable));
    private string FailedPath => Path.Combine(Folder, FailedFileName);
    private string VersionPath => Path.Combine(Folder, VersionFileName);

    /// <summary>True when installing this version failed before, so the user should not be asked again and again.</summary>
    public bool HasFailed(string? version) =>
        version is not null && File.Exists(FailedPath) && File.ReadAllText(FailedPath) == version;

    /// <summary>Removes the downloaded files but remembers a version that could not be installed.</summary>
    public void CleanUp()
    {
        try
        {
            if (File.Exists(FailedPath))
            {
                foreach (string file in Directory.GetFiles(Folder).Where(f => f != FailedPath))
                {
                    File.Delete(file);
                }
            }
            else if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still in use by the finishing update; the next check removes it.
        }
    }

    public async Task DownloadAsync(UpdateCheckResult update, HttpClient? httpClient = null, CancellationToken token = default)
    {
        if (update.DownloadUrl is null || update.Sha256 is null)
        {
            throw new InvalidOperationException("The release has no verifiable file.");
        }

        await DownloadLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (File.Exists(FailedPath))
            {
                File.Delete(FailedPath);
            }
            CleanUp();
            Directory.CreateDirectory(Folder);
            string partial = StagedPath + ".part";
            try
            {
                await DownloadFileAsync(update, partial, httpClient, token).ConfigureAwait(false);

                // A release whose file carries another version would be offered again after every update.
                if (_portable && (!UpdateChecker.TryParseVersion(_readFileVersion(partial), out var actual) ||
                    !UpdateChecker.TryParseVersion(update.LatestVersion, out var expected) || actual != expected))
                {
                    throw new InvalidDataException("The downloaded file has an unexpected version.");
                }
                File.Move(partial, StagedPath, overwrite: true);
                File.WriteAllText(VersionPath, update.LatestVersion);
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

    /// <summary>Starts the process that waits for this one to exit and then installs the downloaded version.</summary>
    public void StartApply(string targetPath, bool startMinimized)
    {
        string runner = StagedPath;
        if (!_portable)
        {
            runner = Path.Combine(Folder, HelperFileName);
            File.Copy(targetPath, runner, overwrite: true);
        }
        Start(runner, startMinimized, ApplyArg, targetPath, Environment.ProcessId.ToString());
    }

    /// <summary>Runs in the process started by <see cref="StartApply"/>, whose file lies in the update folder.</summary>
    public static async Task ApplyAsync(string runnerPath, string targetPath, int oldProcessId, bool startMinimized)
    {
        string folder = Path.GetDirectoryName(runnerPath)!;
        try
        {
            await WaitForExitAsync(oldProcessId).ConfigureAwait(false);
            if (Path.GetFileName(runnerPath) == HelperFileName)
            {
                await RunInstallerAsync(Path.Combine(folder, InstallerAsset)).ConfigureAwait(false);
            }
            else
            {
                await ReplaceFileAsync(runnerPath, targetPath).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Without this mark the old version would offer the same update right after it starts again.
            File.Copy(Path.Combine(folder, VersionFileName), Path.Combine(folder, FailedFileName), overwrite: true);
        }
        Start(targetPath, startMinimized);
    }

    private static async Task RunInstallerAsync(string msiPath)
    {
        var info = new ProcessStartInfo("msiexec.exe") { UseShellExecute = false };
        foreach (string arg in new[] { "/i", msiPath, "/passive", "/norestart" })
        {
            info.ArgumentList.Add(arg);
        }
        using var installer = Process.Start(info)!;
        await installer.WaitForExitAsync().ConfigureAwait(false);
        // 3010 means success with a restart of Windows pending.
        if (installer.ExitCode is not (0 or 3010))
        {
            throw new InvalidOperationException($"The installer ended with code {installer.ExitCode}.");
        }
    }

    /// <summary>The old file stays intact unless the whole copy succeeded.</summary>
    private static async Task ReplaceFileAsync(string newFile, string targetPath)
    {
        string copy = targetPath + ".new";
        try
        {
            File.Copy(newFile, copy, overwrite: true);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(copy, targetPath, overwrite: true);
                    return;
                }
                catch (Exception ex) when (attempt < 10 && ex is (IOException or UnauthorizedAccessException))
                {
                    // Antivirus or a closing process may hold the old file for a moment.
                    await Task.Delay(500).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            try { File.Delete(copy); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void Start(string path, bool startMinimized, params string[] args)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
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
