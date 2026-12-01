using Editor.Backend.Viewport;
using Microsoft.Xna.Framework;

namespace Engine.Frontend.Viewport;

public sealed record ViewportGizmoHandles(
    Vector2 BaseCorner,
    Vector2 Center,
    Vector2 TranslateXEnd,
    Vector2 TranslateYEnd,
    Vector2 ScaleXEnd,
    Vector2 ScaleYEnd,
    Vector2 ScaleCorner,
    Vector2 SizeRightMid,
    Vector2 SizeBottomMid,
    Vector2 SizeCorner);

/// <summary>
/// Single source of truth for gizmo handle geometry. Both renderer and controller
/// must use this to avoid visible/clickable mismatch.
/// </summary>
public static class ViewportGizmoLayout
{
    public const float HandleLength = 50f;
    public const float ClickTolerance = 8f;

    public static ViewportGizmoHandles GetHandles(ViewportGizmoTarget target, string mode)
    {
        var left = float.IsNaN(target.Left) ? target.X : target.Left;
        var top = float.IsNaN(target.Top) ? target.Y : target.Top;
        var baseCorner = new Vector2(left, top);
        var size = new Vector2(target.Width * target.ScaleX, target.Height * target.ScaleY);
        var center = new Vector2(target.X, target.Y);
        return new ViewportGizmoHandles(
            BaseCorner: baseCorner,
            Center: center,
            TranslateXEnd: baseCorner + new Vector2(size.X + HandleLength, 0f),
            TranslateYEnd: baseCorner + new Vector2(0f, size.Y + HandleLength),
            ScaleXEnd: baseCorner + new Vector2(size.X + HandleLength, 0f),
            ScaleYEnd: baseCorner + new Vector2(0f, size.Y + HandleLength),
            ScaleCorner: baseCorner + size,
            SizeRightMid: baseCorner + new Vector2(size.X, size.Y / 2f),
            SizeBottomMid: baseCorner + new Vector2(size.X / 2f, size.Y),
            SizeCorner: baseCorner + size);
    }
}
