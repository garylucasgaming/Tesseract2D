using Editor.Backend.Viewport;

namespace Engine.Frontend.Viewport;

public static class ViewportOverlayPolicy
{
    public static bool ShouldDraw(EditorViewportFrame frame)
    {
        if (frame.PlayModeActive)
            return false;
        if (string.IsNullOrWhiteSpace(frame.SelectedId))
            return false;
        if (string.Equals(frame.GizmoMode, ViewportToolModes.TilePaint, StringComparison.Ordinal))
            return false;
        return true;
    }
}
