using Engine.Core.Utilities;

namespace Engine.Frontend.Diagnostics;

/// <summary>
/// Persists editor log entries to a rolling file under
/// <c>%LOCALAPPDATA%\Tesseract2D\logs</c>. The in-memory LogBridge buffer dies
/// with the process, so a native WebView2 fail-fast (which bypasses every
/// managed handler) used to leave no trace of the final moments — this sink
/// keeps the tail on disk instead.
/// </summary>
/// <remarks>
/// Repeats are rate-limited per message key (one write per second, with the
/// suppressed repeat count attached to the next line) so a per-frame render
/// error cannot grow the file by megabytes, mirroring BackendBridge's
/// quiet-gap dedupe for the Console tool.
/// </remarks>
public sealed class SessionLogSink : IDisposable
{
    private const long MaxBytesPerDay = 8 * 1024 * 1024;
    private static readonly TimeSpan QuietGap = TimeSpan.FromSeconds(1);

    private readonly object _gate = new();
    private readonly string _directory;
    private readonly Dictionary<string, (DateTimeOffset LastWrite, int Suppressed)> _recent = new(StringComparer.Ordinal);
    private string? _currentFile;
    private bool _sizeCapped;
    private bool _disposed;

    private SessionLogSink(string directory)
    {
        _directory = directory;
    }

    /// <summary>Creates the log directory and starts listening. Never throws.</summary>
    public static SessionLogSink Start(string diagnosticsRoot)
    {
        try
        {
            var directory = Path.Combine(diagnosticsRoot, "logs");
            Directory.CreateDirectory(directory);
            var sink = new SessionLogSink(directory);
            Log.OnLogEntry += sink.OnLogEntry;
            return sink;
        }
        catch
        {
            // Diagnostics must never prevent the app from starting.
            return new SessionLogSink(string.Empty);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            Log.OnLogEntry -= OnLogEntry;
        }
    }

    private void OnLogEntry(LogEntry entry)
    {
        try
        {
            lock (_gate)
            {
                if (_disposed)
                    return;

                var now = DateTimeOffset.Now;
                var key = $"{entry.Severity}|{entry.Source}|{entry.Category}|{entry.Message}";
                var file = Path.Combine(_directory, $"editor-{now:yyyyMMdd}.log");
                if (!string.Equals(file, _currentFile, StringComparison.OrdinalIgnoreCase))
                {
                    _currentFile = file;
                    _sizeCapped = false;
                }

                if (_sizeCapped || !HasRoom(file))
                {
                    if (!_sizeCapped)
                    {
                        _sizeCapped = true;
                        Console.Error.WriteLine(
                            $"[SessionLogSink] Daily log cap reached; further entries are dropped until tomorrow ({file}).");
                    }

                    return;
                }

                if (_recent.TryGetValue(key, out var recent) && now - recent.LastWrite < QuietGap)
                {
                    _recent[key] = (recent.LastWrite, recent.Suppressed + 1);
                    return;
                }

                var suppressedSuffix = _recent.TryGetValue(key, out var previous)
                    ? previous.Suppressed > 0
                        ? $" (x{previous.Suppressed + 1} repeats suppressed)"
                        : string.Empty
                    : string.Empty;
                _recent[key] = (now, 0);
                if (_recent.Count > 256)
                {
                    _recent.Clear();
                    _recent[key] = (now, 0);
                }

                File.AppendAllText(
                    file,
                    $"[{now:HH:mm:ss.fff}] [{entry.Severity}] [{entry.Source}/{entry.Category}] {entry.Message}{suppressedSuffix}\r\n");
            }
        }
        catch
        {
            // A failing sink must never break the logging call site.
        }
    }

    private bool HasRoom(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return !info.Exists || info.Length < MaxBytesPerDay;
        }
        catch
        {
            return true;
        }
    }
}
