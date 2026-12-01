namespace Engine.Frontend.Viewport;

/// <summary>
/// Pure, injectable frontend-only camera input seam.
/// Consumes Camera2D.Position and Camera2D.Zoom state;
/// produces a ViewportCameraInputSnapshot each frame via Read().
/// </summary>
public interface IViewportCameraInput
{
    ViewportCameraInputSnapshot Read();
}
