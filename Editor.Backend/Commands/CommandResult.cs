using System.Text.Json;
using Editor.Backend.Events;

namespace Editor.Backend.Commands;

public sealed record CommandResult(
    bool Success,
    JsonElement Output,
    IReadOnlyList<EditorEvent> Events,
    string? Error)
{
    public static CommandResult FromSuccess(JsonElement output, IReadOnlyList<EditorEvent> events)
        => new(true, output, events, null);

    public static CommandResult FromFailure(string errorCode, IReadOnlyList<EditorEvent> events)
        => new(false, JsonSerializer.SerializeToElement(new { }), events, errorCode);
}
