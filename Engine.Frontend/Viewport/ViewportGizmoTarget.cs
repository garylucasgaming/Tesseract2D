namespace Engine.Frontend.Viewport;

/// <summary>
/// World-space selection bounds for one gizmo target. X/Y are the transform world
/// position (render center), Width/Height are the unscaled size, and ScaleX/ScaleY
/// are the transform scale axes. Left/Top are the render top-left origin; when NaN
/// they default to X/Y for simple tests and should be set from Transform.RenderTopLeft.
/// </summary>
public sealed record ViewportGizmoTarget(
    float X,
    float Y,
    float Width,
    float Height,
    float ScaleX,
    float ScaleY,
    float Left = float.NaN,
    float Top = float.NaN);
