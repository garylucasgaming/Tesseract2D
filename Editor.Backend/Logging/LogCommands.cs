using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Logging;

/// <summary>
/// Buffers engine log entries for late subscribers. Replay is a read-only command:
/// it emits no events, marks nothing dirty, and creates no undo entry.
/// </summary>
public static class LogCommands
{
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
    }
}
