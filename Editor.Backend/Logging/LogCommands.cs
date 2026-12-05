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
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = Array.Empty<string>() }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "array" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "console:read" },
                Undoable: false,
                MutatesScene: false),
            (_, _) => JsonSerializer.SerializeToElement(logs.Snapshot().Select(entry => entry.Payload).ToArray()));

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

    private sealed class ClientLogRequest
    {
        public string? Message { get; set; }

        public string? Severity { get; set; }

        public string? Source { get; set; }
    }
}
