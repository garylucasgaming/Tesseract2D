namespace Engine.Core.Utilities;

// Structured, severity-tagged diagnostic entry emitted for every engine log call.
public sealed record LogEntry(
    DateTimeOffset Timestamp,
    LogSeverity Severity,
    string Source,
    string Category,
    string Message,
    IReadOnlyDictionary<string, object?>? Data = null);
