using Engine.Core.Utilities;

namespace SmokePass;

/// <summary>
/// Collects every Error-severity entry the engine emits during a smoke run,
/// via the structured <see cref="Log.OnLogEntry"/> broadcast. Subscribed
/// before the host boots so boot-time load errors are captured too.
/// </summary>
internal sealed class ErrorLogSink : IDisposable
{
    private readonly object _gate = new();
    private readonly List<LogEntry> _errors = new();

    public ErrorLogSink()
    {
        Log.OnLogEntry += OnEntry;
    }

    public IReadOnlyList<LogEntry> Errors
    {
        get
        {
            lock(_gate)
                return _errors.ToArray();
        }
    }

    private void OnEntry(LogEntry entry)
    {
        if(entry.Severity != LogSeverity.Error)
            return;

        lock(_gate)
            _errors.Add(entry);
    }

    public void Dispose()
    {
        Log.OnLogEntry -= OnEntry;
    }
}
