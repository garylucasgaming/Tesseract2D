using Editor.Backend.Session;

namespace Editor.Backend.Maps;

/// <summary>
/// Static bridge handing the editor's <see cref="UndoStack"/> to
/// <see cref="MapToolService"/> for viewport tile painting. The paint path is
/// not a catalog command (the user-facing "map.tile.paint" command was removed
/// in the tilemap trim), so it cannot receive the stack through a command
/// handler; the service is also constructed before the stack in the frozen
/// <c>EditorBackendHost</c> call site. Engine.Frontend's Program.cs assigns
/// the host stack here right after host initialization, mirroring
/// <see cref="MapPaintRoute"/>.
/// </summary>
internal static class MapUndoRoute
{
    internal static UndoStack? UndoStack { get; set; }
}
