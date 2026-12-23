using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using EarPC.Bluetooth;

namespace EarPC.Linux.Core;

/// <summary>
/// Single-instance coordinator using an exclusive lock file, binary identity metadata, and a Unix
/// domain socket under <c>$XDG_RUNTIME_DIR/NothingEarPC</c> (with temp fallback). Secondary
/// invocations send <c>ACTIVATE</c> over the UDS socket, or cleanly replace stale/older-version
/// instances (e.g. a background tray process left behind after a <c>.deb</c>/<c>.tar.gz</c> upgrade).
/// </summary>
public sealed class LinuxSingleInstanceManager : IDisposable
{
    public const string ActivateCommand = "ACTIVATE";

    private readonly FileStream? _lockStream;
    private readonly Socket? _serverSocket;
    private readonly CancellationTokenSource? _serverCts;
    private readonly string _socketPath;
    private readonly string _lockPath;
    private readonly string _metaPath;
    private bool _disposed;

    public bool IsPrimary { get; }

    public event Action? ActivationRequested;
    public Func<IpcRequest, Task<IpcResponse>>? CommandHandler { get; set; }

    private LinuxSingleInstanceManager(
        bool isPrimary,
        string lockPath,
        string metaPath,
        string socketPath,
        FileStream? lockStream,
        Socket? serverSocket,
        CancellationTokenSource? serverCts)
    {
        IsPrimary = isPrimary;
        _lockPath = lockPath;
        _metaPath = metaPath;
        _socketPath = socketPath;
        _lockStream = lockStream;
        _serverSocket = serverSocket;
        _serverCts = serverCts;

        if (isPrimary && _serverSocket is not null && _serverCts is not null)
        {
            _ = Task.Run(() => ListenLoopAsync(_serverSocket, _serverCts.Token));
        }
    }

    public static LinuxSingleInstanceManager Acquire(
        string? runtimeDirectoryOverride = null,
        string instanceKey = "nothing-ear-pc",
        bool replaceStaleInstance = false,
        string? binaryStampOverride = null)
    {
        var baseRuntimeDir = ResolveRuntimeDirectory(runtimeDirectoryOverride);
        var instanceDir = Path.Combine(baseRuntimeDir, "NothingEarPC");
        Directory.CreateDirectory(instanceDir);

        var lockPath = Path.Combine(instanceDir, $"{instanceKey}.lock");
        var metaPath = Path.Combine(instanceDir, $"{instanceKey}.meta");
        var socketPath = Path.Combine(instanceDir, $"{instanceKey}.sock");
        var currentStamp = binaryStampOverride ?? BuildCurrentBinaryStamp();

        var lockStream = TryAcquireLockStream(lockPath);
        if (lockStream is null && replaceStaleInstance)
        {
            TryTerminateStaleOrOutdatedHolder(lockPath, metaPath, currentStamp);
            for (var attempt = 0; attempt < 30 && lockStream is null; attempt++)
            {
                Thread.Sleep(50);
                lockStream = TryAcquireLockStream(lockPath);
            }
        }

        if (lockStream is null)
        {
            return new LinuxSingleInstanceManager(false, lockPath, metaPath, socketPath, null, null, null);
        }

        try
        {
            WriteMetadataFile(metaPath, Environment.ProcessId, currentStamp);

            if (File.Exists(socketPath))
            {
                File.Delete(socketPath);
            }

            var serverSocket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            serverSocket.Bind(new UnixDomainSocketEndPoint(socketPath));
            serverSocket.Listen(8);

            var cts = new CancellationTokenSource();
            return new LinuxSingleInstanceManager(true, lockPath, metaPath, socketPath, lockStream, serverSocket, cts);
        }
        catch
        {
            lockStream.Dispose();
            throw;
        }
    }

    private static FileStream? TryAcquireLockStream(string lockPath)
    {
        FileStream? lockStream = null;
        try
        {
            lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            lockStream.SetLength(0);
            var pidBytes = Encoding.UTF8.GetBytes(Environment.ProcessId.ToString());
            lockStream.Write(pidBytes);
            lockStream.Flush();
            return lockStream;
        }
        catch (IOException)
        {
            lockStream?.Dispose();
            return null;
        }
    }

    internal static string BuildCurrentBinaryStamp()
    {
        var version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString()
                      ?? typeof(LinuxSingleInstanceManager).Assembly.GetName().Version?.ToString()
                      ?? "0.0.0.0";
        var exePath = Environment.ProcessPath ?? AppContext.BaseDirectory;
        try
        {
            if (File.Exists(exePath))
            {
                var fi = new FileInfo(exePath);
                return $"{version}|{exePath}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            }
        }
        catch
        {
            // Fall through to version + path stamp.
        }

        return $"{version}|{exePath}";
    }

    internal static bool ShouldReplaceRunningInstance(
        int holderPid,
        int currentPid,
        string? holderStamp,
        string currentStamp,
        string? procExeTarget)
    {
        if (holderPid <= 1 || holderPid == currentPid)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(procExeTarget) &&
            procExeTarget.EndsWith(" (deleted)", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(holderStamp))
        {
            // Missing .meta stamp indicates an older build running in the background.
            return true;
        }

        return !string.Equals(holderStamp.Trim(), currentStamp.Trim(), StringComparison.Ordinal);
    }

    private static void TryTerminateStaleOrOutdatedHolder(string lockPath, string metaPath, string currentStamp)
    {
        var holderPid = 0;
        string? holderStamp = null;

        try
        {
            if (File.Exists(metaPath))
            {
                var lines = File.ReadAllLines(metaPath);
                if (lines.Length >= 1 && int.TryParse(lines[0].Trim(), out var parsedPid))
                {
                    holderPid = parsedPid;
                }

                if (lines.Length >= 2)
                {
                    holderStamp = lines[1].Trim();
                }
            }
            else if (File.Exists(lockPath))
            {
                using var readStream = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(readStream, Encoding.UTF8);
                var pidText = reader.ReadLine()?.Trim();
                if (int.TryParse(pidText, out var parsedPid))
                {
                    holderPid = parsedPid;
                }
            }
        }
        catch
        {
            // Ignore metadata read races.
        }

        string? procExeTarget = null;
        string? procComm = null;
        if (OperatingSystem.IsLinux() && holderPid > 1)
        {
            try
            {
                var exeLink = $"/proc/{holderPid}/exe";
                if (File.Exists(exeLink))
                {
                    procExeTarget = new FileInfo(exeLink).LinkTarget
                                    ?? File.ResolveLinkTarget(exeLink, returnFinalTarget: false)?.FullName;
                }

                var commPath = $"/proc/{holderPid}/comm";
                if (File.Exists(commPath))
                {
                    procComm = File.ReadAllText(commPath).Trim();
                }
            }
            catch
            {
                // Process may have exited concurrently or belong to another user.
            }
        }

        if (!ShouldReplaceRunningInstance(holderPid, Environment.ProcessId, holderStamp, currentStamp, procExeTarget))
        {
            return;
        }

        if (OperatingSystem.IsLinux() &&
            !string.IsNullOrWhiteSpace(procComm) &&
            !procComm.StartsWith("NothingEarPC", StringComparison.OrdinalIgnoreCase) &&
            !procComm.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            using var proc = Process.GetProcessById(holderPid);
            if (OperatingSystem.IsLinux())
            {
                try
                {
                    using var term = Process.Start(new ProcessStartInfo("kill", ["-TERM", holderPid.ToString()]) { UseShellExecute = false });
                    term?.WaitForExit(500);
                }
                catch { }

                if (proc.WaitForExit(800))
                {
                    return;
                }
            }

            proc.Kill(entireProcessTree: false);
            proc.WaitForExit(1200);
        }
        catch
        {
            // Process may already have exited or be inaccessible.
        }
    }

    private static void WriteMetadataFile(string metaPath, int pid, string stamp)
    {
        try
        {
            File.WriteAllText(metaPath, $"{pid}\n{stamp}\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            // Non-fatal.
        }
    }

    public async Task<bool> TryNotifyPrimaryAsync(CancellationToken cancellationToken = default)
    {
        var resp = await TrySendRequestAsync(new IpcRequest { Command = IpcCommandProtocol.CmdActivate }, cancellationToken).ConfigureAwait(false);
        return resp is { Ok: true };
    }

    public async Task<IpcResponse?> TrySendRequestAsync(IpcRequest request, CancellationToken cancellationToken = default)
    {
        if (IsPrimary || !File.Exists(_socketPath))
        {
            return null;
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // A busy computer may answer late. Giving up early would report a command as failed although it was carried out.
            timeoutCts.CancelAfter(request.Command == IpcCommandProtocol.CmdActivate ? 2000 : 10000);

            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await client.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), timeoutCts.Token).ConfigureAwait(false);

            var payload = Encoding.UTF8.GetBytes(IpcCommandProtocol.SerializeRequest(request) + "\n");
            await client.SendAsync(payload, SocketFlags.None, timeoutCts.Token).ConfigureAwait(false);

            var buf = new byte[16 * 1024];
            var sb = new StringBuilder();
            while (true)
            {
                var read = await client.ReceiveAsync(buf, SocketFlags.None, timeoutCts.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }
                sb.Append(Encoding.UTF8.GetString(buf, 0, read));
                var text = sb.ToString();
                var nl = text.IndexOf('\n');
                if (nl >= 0)
                {
                    var line = text[..nl];
                    return IpcCommandProtocol.TryParseResponse(line, out var parsed) ? parsed : IpcResponse.Success();
                }
            }

            return sb.Length > 0 && IpcCommandProtocol.TryParseResponse(sb.ToString(), out var finalResp)
                ? finalResp
                : IpcResponse.Success();
        }
        catch
        {
            return null;
        }
    }

    private async Task ListenLoopAsync(Socket serverSocket, CancellationToken ct)
    {
        var buffer = new byte[4096];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = await serverSocket.AcceptAsync(ct).ConfigureAwait(false);
                var read = await client.ReceiveAsync(buffer, SocketFlags.None, ct).ConfigureAwait(false);
                if (read > 0)
                {
                    var commandLine = Encoding.UTF8.GetString(buffer, 0, read).Trim();
                    IpcResponse response;
                    if (IpcCommandProtocol.TryParseRequest(commandLine, out var request) && request is not null)
                    {
                        if (CommandHandler is not null)
                        {
                            response = await CommandHandler(request).ConfigureAwait(false);
                        }
                        else if (string.Equals(request.Command, ActivateCommand, StringComparison.OrdinalIgnoreCase))
                        {
                            ActivationRequested?.Invoke();
                            response = IpcResponse.Success();
                        }
                        else
                        {
                            response = IpcResponse.Fail($"Command '{request.Command}' is not supported.");
                        }
                    }
                    else
                    {
                        response = IpcResponse.Fail("Invalid IPC command.");
                    }

                    try
                    {
                        var respBytes = Encoding.UTF8.GetBytes(IpcCommandProtocol.SerializeResponse(response) + "\n");
                        await client.SendAsync(respBytes, SocketFlags.None, ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Legacy fire-and-forget client may close early.
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                // Keep listener alive on transient client disconnects.
            }
        }
    }

    public static string ResolveRuntimeDirectory(string? overrideDir = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir))
        {
            return overrideDir;
        }

        var xdgRuntime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(xdgRuntime))
        {
            return xdgRuntime;
        }

        var tmpRoot = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.Combine(tmpRoot, $"NothingEarPC-{Environment.UserName}");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _serverCts?.Cancel();
            _serverSocket?.Dispose();
        }
        catch
        {
            // Ignore shutdown exceptions.
        }

        _serverCts?.Dispose();
        _lockStream?.Dispose();

        if (IsPrimary)
        {
            try
            {
                if (File.Exists(_socketPath))
                {
                    File.Delete(_socketPath);
                }

                if (File.Exists(_metaPath))
                {
                    File.Delete(_metaPath);
                }

                if (File.Exists(_lockPath))
                {
                    File.Delete(_lockPath);
                }
            }
            catch
            {
                // Ignore cleanup failure.
            }
        }
    }
}
