using Engine.Core.ECS;
using Engine.Core.Runtime;

namespace Editor.Backend.Viewport;

/// <summary>
/// One consistent snapshot of the live engine host for the frontend viewport.
/// Engine instances stay inside the backend composition root; the frontend only
/// uses them to drive the existing GameHost frame order.
/// </summary>
public readonly record struct EditorViewportFrame(
    GameHost Host,
    SessionGlobals Session,
    GameScene Scene,
    bool PlayModeActive,
    string ContentRoot,
    string? SelectedId,
    string GizmoMode);
