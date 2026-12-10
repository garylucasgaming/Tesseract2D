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
    bool RequiresEditorMode = false,
    /// <summary>Handler has no UI/GL thread affinity; the dispatcher runs it
    /// on a worker thread so long-running previews cannot freeze the message
    /// loop.</summary>
    bool RunsOnWorker = false);
