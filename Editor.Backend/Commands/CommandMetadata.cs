using System.Text.Json;

namespace Editor.Backend.Commands;

public sealed record CommandMetadata(
    string Id,
    string Title,
    JsonElement InputSchema,
    JsonElement OutputShape,
    IReadOnlyList<string> EmittedEvents,
    IReadOnlyList<string> Permissions,
    bool Undoable,
    bool MutatesScene = true,
    bool RequiresEditorMode = false);
