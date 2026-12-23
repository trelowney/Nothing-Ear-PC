using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace EarPC.Bluetooth;

public sealed record DiagnosticLogEntry(
    DateTimeOffset Timestamp,
    string Direction,
    string PortId,
    string Summary);

/// <summary>
/// Thread-safe bounded ring buffer capturing Bluetooth serial lifecycle and packet diagnostics,
/// with optional persistent rotating file output under <c>Logs/</c>.
/// </summary>
public sealed partial class ProtocolDiagnosticsLog
{
    public const int MaxSummaryLength = 500;
    public const string DefaultLogFileName = "earpc-diagnostics.log";

    private readonly int _capacity;
    private readonly ConcurrentQueue<DiagnosticLogEntry> _entries = new();
    private readonly object _fileLock = new();
    private string? _logFilePath;
    private long _maxFileBytes = 512 * 1024;
    private int _maxFiles = 3;

    public string? LogFilePath => _logFilePath;

    public ProtocolDiagnosticsLog(int capacity = 250)
    {
        _capacity = Math.Max(10, capacity);
    }

    public void AttachLogDirectory(string logsDirectory, long maxFileBytes = 512 * 1024, int maxFiles = 3)
    {
        if (string.IsNullOrWhiteSpace(logsDirectory))
        {
            return;
        }

        lock (_fileLock)
        {
            try
            {
                Directory.CreateDirectory(logsDirectory);
                _maxFileBytes = Math.Max(16 * 1024, maxFileBytes);
                _maxFiles = Math.Clamp(maxFiles, 1, 10);
                _logFilePath = Path.Combine(logsDirectory, DefaultLogFileName);
            }
            catch
            {
                _logFilePath = null;
            }
        }
    }

    public void Record(string direction, string portId, string summary)
    {
        var bounded = summary.Length > MaxSummaryLength ? summary[..MaxSummaryLength] + "…" : summary;
        var entry = new DiagnosticLogEntry(DateTimeOffset.Now, direction, portId, bounded);
        _entries.Enqueue(entry);
        while (_entries.Count > _capacity && _entries.TryDequeue(out _))
        {
        }

        AppendToFile(entry);
    }

    public void RecordBytes(string direction, string portId, ReadOnlySpan<byte> bytes)
    {
        string hex = Convert.ToHexString(bytes.Length > 32 ? bytes[..32] : bytes);
        string suffix = bytes.Length > 32 ? $" ... ({bytes.Length}B)" : $" ({bytes.Length}B)";
        Record(direction, portId, $"{hex}{suffix}");
    }

    public IReadOnlyList<DiagnosticLogEntry> Snapshot() => _entries.ToArray();

    public void Clear()
    {
        while (_entries.TryDequeue(out _))
        {
        }
    }

    public string FormatAsText(bool redactMacAddresses = false)
    {
        var lines = _entries.Select(e =>
        {
            var line = $"[{e.Timestamp:HH:mm:ss.fff}] {e.Direction,-5} {e.PortId}: {e.Summary}";
            return redactMacAddresses ? RedactMacAddresses(line) : line;
        });
        return string.Join(Environment.NewLine, lines);
    }

    private void AppendToFile(DiagnosticLogEntry entry)
    {
        var path = _logFilePath;
        if (path is null)
        {
            return;
        }

        lock (_fileLock)
        {
            try
            {
                RotateIfNeededLocked(path);
                var rawLine = $"[{entry.Timestamp:yyyy-MM-dd HH:mm:ss.fff}] {entry.Direction,-5} {entry.PortId}: {entry.Summary}";
                var safeLine = RedactMacAddresses(rawLine) + Environment.NewLine;
                File.AppendAllText(path, safeLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch
            {
                // Persistent logging must never disrupt Bluetooth or UI operations.
            }
        }
    }

    private void RotateIfNeededLocked(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        var info = new FileInfo(path);
        if (info.Length < _maxFileBytes)
        {
            return;
        }

        for (var i = _maxFiles - 1; i >= 1; i--)
        {
            var src = i == 1 ? path : $"{path}.{i - 1}";
            var dst = $"{path}.{i}";
            if (File.Exists(src))
            {
                File.Move(src, dst, overwrite: true);
            }
        }
    }

    public static string RedactMacAddresses(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }
        return MacColonRegex().Replace(
            MacHexRegex().Replace(text, m => $"[MAC:{m.Value[^4..]}]"),
            m => $"XX:XX:XX:XX:{m.Value[^5..]}");
    }

    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{2}[:\-]){5}[0-9A-Fa-f]{2}(?![0-9A-Fa-f])")]
    private static partial Regex MacColonRegex();

    [GeneratedRegex(@"\b[0-9A-Fa-f]{12}(?=_)", RegexOptions.CultureInvariant)]
    private static partial Regex MacHexRegex();
}
