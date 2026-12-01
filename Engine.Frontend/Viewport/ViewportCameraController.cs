using Engine.Core.Utilities;
using Microsoft.Xna.Framework;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Pure, injectable frontend-only camera controller.
/// Consumes <see cref="IViewportCameraInput"/> and mutates a <see cref="Camera2D"/>
/// based on right-drag and keyboard pan, without touching engine core, input managers,
/// scene DTOs, or project manifests.
/// </summary>
public sealed class ViewportCameraController
{
    private readonly IViewportCameraInput _input;

    public ViewportCameraController(IViewportCameraInput input)
    {
        _input = input;
    }

    public void Update(Camera2D camera, float deltaTime, bool playModeActive)
    {
        if (playModeActive)
        {
            _input.Read();
            return;
        }

        var snapshot = _input.Read();

        // 1. Right-drag or middle-drag delta (both pan)
        if (snapshot.RightButtonDown || snapshot.MiddleButtonDown)
        {
            var current = snapshot.MousePosition;
            var previous = snapshot.PreviousMousePosition;
            var delta = new Vector2(current.X - previous.X, current.Y - previous.Y);
            camera.Position -= delta / Math.Max(camera.Zoom, 0.01f);
        }

        // 2. Keyboard pan axes from W/S/A/D and arrow booleans, normalized when nonzero
        float panX = 0f, panY = 0f;

        if (snapshot.W) panY -= 1f;
        if (snapshot.S) panY += 1f;
        if (snapshot.A) panX -= 1f;
        if (snapshot.D) panX += 1f;
        if (snapshot.Up) panY -= 1f;
        if (snapshot.Down) panY += 1f;
        if (snapshot.Left) panX -= 1f;
        if (snapshot.ArrowRight) panX += 1f;

        if (panX != 0f || panY != 0f)
        {
            var pan = new Vector2(panX, panY);
            pan = Vector2.Normalize(pan);
            camera.Position += pan * (600f / Math.Max(camera.Zoom, 0.01f)) * deltaTime;
        }

        // 3. Scroll-wheel zoom: each notch scales zoom by 10%; the wheel delta is
        // a multiple of 120 per notch. Zoom in on scroll-up (positive delta).
        if (snapshot.ScrollWheelDelta != 0)
        {
            var notches = snapshot.ScrollWheelDelta / 120f;
            camera.Zoom = Math.Clamp(
                camera.Zoom * MathF.Pow(1.1f, notches),
                camera.MinZoom,
                camera.MaxZoom);
        }
    }
}
