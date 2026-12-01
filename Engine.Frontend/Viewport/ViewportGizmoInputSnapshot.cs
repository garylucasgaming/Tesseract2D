using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using XnaViewport = Microsoft.Xna.Framework.Graphics.Viewport;

namespace Engine.Frontend.Viewport;

/// <summary>
/// One frame of gizmo input. Enabled is false when overlays must not be drawn or hit-tested.
/// </summary>
public sealed record ViewportGizmoInputSnapshot(
    bool LeftDown,
    Vector2 Mouse,
    Vector2 PreviousMouse,
    Camera2D Camera,
    XnaViewport Viewport,
    ViewportGizmoTarget Target,
    string Mode,
    bool Enabled,
    bool PreviousLeftDown = false);
