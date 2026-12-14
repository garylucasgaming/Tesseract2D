using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Engine.Core.Utilities;

namespace Editor.Backend.Logging;

/// <summary>
/// Buffers engine log entries for late subscribers. Replay is a read-only command:
/// it emits no events, marks nothing dirty, and creates no undo entry.
/// </summary>
public static class LogCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, LogBridge logs)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(logs);

        catalog.Register(
            new CommandMetadata(
                Id: "log.replay",
                Title: "Replay Log",
                InputSchema: JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new
                    {
                        severity = new { type = "string", description = "Exact log level to match: Info, Warning, Error or Print." },
                        keyword = new { type = "string", description = "Case-insensitive substring matched against each entry's message." },
                        limit = new { type = "integer", description = "Maximum number of entries returned, taken from the end after filtering." },
                    },
                    required = Array.Empty<string>(),
                }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "array" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "console:read" },
                Undoable: false,
                MutatesScene: false),
            (input, _) =>
            {
                var filter = input.ValueKind == JsonValueKind.Object
                    ? input.Deserialize<ReplayFilter>(InputOptions)
                    : null;

                var entries = logs.Snapshot();
                if (filter is not null)
                {
                    entries = FilterEntries(entries, filter.Severity, filter.Keyword, filter.Limit);
                }

                return JsonSerializer.SerializeToElement(entries.Select(entry => entry.Payload).ToArray());
            });

        catalog.Register(
            new CommandMetadata(
                Id: "log.client.append",
                Title: "Append Client Log",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "message" } }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "console:read" },
                Undoable: false,
                MutatesScene: false),
            (input, _) =>
            {
                var request = input.Deserialize<ClientLogRequest>(InputOptions);
                var message = request?.Message;
                if (string.IsNullOrWhiteSpace(message))
                {
                    throw new InvalidOperationException("A log message is required.");
                }

                var source = string.IsNullOrWhiteSpace(request!.Source) ? "frontend" : request.Source.Trim();
                var severity = (request.Severity ?? "info").Trim().ToLowerInvariant();
                switch (severity)
                {
                    case "error":
                        Log.Error(message, source, "client");
                        break;
                    case "warning":
                        Log.Warning(message, source, "client");
                        break;
                    default:
                        Log.Info(message, source, "client");
                        break;
                }

                return JsonSerializer.SerializeToElement(new { ok = true });
            });
    }

    private static List<EditorEvent> FilterEntries(
        IReadOnlyList<EditorEvent> entries, string? severity, string? keyword, int? limit)
    {
        IEnumerable<EditorEvent> filtered = entries;

        if (!string.IsNullOrWhiteSpace(severity))
        {
            var requested = severity.Trim();
            filtered = filtered.Where(entry =>
                string.Equals(PayloadString(entry, "severity"), requested, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            filtered = filtered.Where(entry =>
                PayloadString(entry, "message")?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true);
        }

        var result = filtered.ToList();
        if (limit is > 0)
        {
            result = result.TakeLast(limit.Value).ToList();
        }

        return result;
    }

    private static string? PayloadString(EditorEvent entry, string propertyName)
    {
        var payload = entry.Payload;
        return payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty(propertyName, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private sealed class ReplayFilter
    {
        public string? Severity { get; set; }

        public string? Keyword { get; set; }

        public int? Limit { get; set; }
    }

    private sealed class ClientLogRequest
    {
        public string? Message { get; set; }

        public string? Severity { get; set; }

        public string? Source { get; set; }
    }
}
