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
    /// <summary>The handler writes project/asset files without touching the live
    /// scene (asset saves, file commands); agents must treat it as a write even
    /// when <see cref="MutatesScene"/> is false.</summary>
    bool MutatesFiles = false,
    /// <summary>Handler has no UI/GL thread affinity; the dispatcher runs it
    /// on a worker thread so long-running previews cannot freeze the message
    /// loop.</summary>
    bool RunsOnWorker = false);
