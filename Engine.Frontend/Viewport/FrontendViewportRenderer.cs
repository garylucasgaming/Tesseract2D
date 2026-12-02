using Editor.Backend.Viewport;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Engine.Frontend.Shell;
using Engine.Frontend.Theme;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using XnaViewport = Microsoft.Xna.Framework.Graphics.Viewport;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Draws one live engine frame into the Photino-owned MonoGame viewport. The frame
/// order mirrors the frozen WinForms renderer, and adds selection/gizmo overlays.
/// </summary>
public sealed class FrontendViewportRenderer : IDisposable
{
    private const int GridSpacing = 32;
    private const int HandleSize = 6;

    private readonly GraphicsDevice _graphicsDevice;
    private readonly SpriteBatch _spriteBatch;
    private readonly ContentManager _content;
    private readonly ViewportSimulationState _simulationState;
    private readonly FrontendThemeState _theme;
    private readonly Texture2D _pixel;

    public FrontendViewportRenderer(
        GraphicsDevice graphicsDevice,
        SpriteBatch spriteBatch,
        ContentManager content,
        ViewportSimulationState simulationState,
        FrontendThemeState? theme = null)
    {
        _graphicsDevice = graphicsDevice ?? throw new ArgumentNullException(nameof(graphicsDevice));
        _spriteBatch = spriteBatch ?? throw new ArgumentNullException(nameof(spriteBatch));
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _simulationState = simulationState ?? throw new ArgumentNullException(nameof(simulationState));
        _theme = theme ?? new FrontendThemeState();
        _pixel = new Texture2D(graphicsDevice, 1, 1);
        _pixel.SetData([Color.White]);
    }

    public int OverlayDrawsLastFrame { get; private set; }

    /// <summary>
    /// Project-authored render target (0,0 when the manifest has none). The
    /// camera FOV gizmo uses this instead of the live letterbox rect: zoom 1 on a
    /// 1280x720 project always means a 1280x720 world view, even while the
    /// editor window is smaller or larger than the target.
    /// </summary>
    public (int Width, int Height) TargetResolution { get; set; }

    public void Render(GameScene scene, SessionGlobals session)
        => Render(scene, session, new EditorViewportFrame(null!, session, scene, _simulationState.PlayModeActive, string.Empty, null, ViewportToolModes.Translate));

    public void Render(GameScene scene, SessionGlobals session, EditorViewportFrame frame)
    {
        OverlayDrawsLastFrame = 0;

        var backBuffer = _graphicsDevice.PresentationParameters;
        var fullViewport = new XnaViewport(0, 0, backBuffer.BackBufferWidth, backBuffer.BackBufferHeight);

        // The game rectangle was set as the device viewport by FrontendGame.Update
        // this frame; callers that bypass it (legacy 2-arg path) get the full
        // window, which keeps today's free-aspect behavior.
        var gameViewport = _graphicsDevice.Viewport;

        // Letterbox bars: clear the whole back buffer with a darkened canvas, then
        // restore the game rectangle for every batch below — SpriteBatch builds its
        // projection from the device viewport and glViewport maps the clipped NDC
        // cube into the game area, so scene content stays out of the bars without
        // any scissor state.
        _graphicsDevice.Viewport = fullViewport;
        _graphicsDevice.Clear(_theme.Current.Colors["canvas"] * 0.45f);
        _graphicsDevice.Viewport = gameViewport;

        try
        {
            _spriteBatch.Begin();
            try
            {
                DrawGameAreaChrome(gameViewport);
            }
            finally
            {
                _spriteBatch.End();
            }

            // Editor mode always frames with the shared editor camera; play mode
            // switches to the scene's authored runtime camera only when one exists.
            var camera = frame.PlayModeActive && scene.HasActiveCamera
                ? scene.ActiveCamera
                : session.EditorCamera;
            var viewMatrix = camera.GetViewMatrix(gameViewport);
            _spriteBatch.Begin(transformMatrix: viewMatrix);
            try
            {
                if (!frame.PlayModeActive)
                    DrawEditorGridAndAxes(session);

                scene.Render(_spriteBatch, _content);
                scene.Systems.Render(_spriteBatch, _content);
                scene.Systems.RenderUI(_spriteBatch, _content, UISpace.World);

                if (!frame.PlayModeActive)
                    DrawSelectionOverlay(scene, frame);

                if (!frame.PlayModeActive)
                    DrawCameraFovOverlays(scene, frame, gameViewport);

                if (!frame.PlayModeActive)
                    scene.Systems.RenderUI(_spriteBatch, _content, UISpace.Screen);
            }
            finally
            {
                _spriteBatch.End();
            }

            if (frame.PlayModeActive)
            {
                _spriteBatch.Begin(samplerState: SamplerState.PointClamp);
                try
                {
                    scene.Systems.RenderUI(_spriteBatch, _content, UISpace.Screen);
                }
                finally
                {
                    _spriteBatch.End();
                }
            }
        }
        finally
        {
            // Restore the full back buffer so the next clear, the no-frame
            // placeholder, and a failed live draw all cover the whole window.
            _graphicsDevice.Viewport = fullViewport;
        }
    }

    /// <summary>
    /// Paints the game-area background and a 1 px game-area outline in device
    /// coordinates (which are fit-rect-relative). Deliberately does not touch
    /// <see cref="OverlayDrawsLastFrame"/>, which counts selection/gizmo draws only.
    /// </summary>
    private void DrawGameAreaChrome(XnaViewport gameViewport)
    {
        var gameRect = new Rectangle(0, 0, gameViewport.Width, gameViewport.Height);
        if (gameRect.Width <= 0 || gameRect.Height <= 0)
            return;

        _spriteBatch.Draw(_pixel, gameRect, _theme.Current.Colors["canvas"]);
        DrawOutline(gameRect, _theme.Current.Colors["borderActive"], 1);
    }

    public void Dispose()
        => _pixel.Dispose();

    private void DrawEditorGridAndAxes(SessionGlobals session)
    {
        var viewport = _graphicsDevice.Viewport;
        var camera = session.EditorCamera;
        var zoom = Math.Max(camera.Zoom, 0.01f);
        var halfWidth = viewport.Width / (2f * zoom) + GridSpacing;
        var halfHeight = viewport.Height / (2f * zoom) + GridSpacing;
        var minX = (int)Math.Floor(camera.Position.X - halfWidth);
        var maxX = (int)Math.Ceiling(camera.Position.X + halfWidth);
        var minY = (int)Math.Floor(camera.Position.Y - halfHeight);
        var maxY = (int)Math.Ceiling(camera.Position.Y + halfHeight);

        const int majorSpacing = GridSpacing * 4;
        var minorColor = _theme.Current.Colors["gridMinor"];
        var majorColor = _theme.Current.Colors["gridMajor"];

        for (var x = (minX / GridSpacing) * GridSpacing + GridSpacing; x < maxX; x += GridSpacing)
            FillRect(new Rectangle(x, minY, 1, maxY - minY), x % majorSpacing == 0 ? majorColor : minorColor);

        for (var y = (minY / GridSpacing) * GridSpacing + GridSpacing; y < maxY; y += GridSpacing)
            FillRect(new Rectangle(minX, y, maxX - minX, 1), y % majorSpacing == 0 ? majorColor : minorColor);

        FillRect(new Rectangle(0, minY, 1, maxY - minY), _theme.Current.Colors["axisX"]);
        FillRect(new Rectangle(minX, 0, maxX - minX, 1), _theme.Current.Colors["axisY"]);
    }

    private void DrawSelectionOverlay(GameScene scene, EditorViewportFrame frame)
    {
        if (!ViewportOverlayPolicy.ShouldDraw(frame))
            return;

        var selectedId = frame.SelectedId!;
        var entity = scene.Entities.GetSerializableEntities()
            .FirstOrDefault(candidate => candidate is not null &&
                string.Equals(candidate.Id.ToString("D"), selectedId, StringComparison.OrdinalIgnoreCase));
        var transform = entity?.GetComponent<TransformComponent>();
        if (transform is null)
            return;

        var topLeft = transform.RenderTopLeft;
        var size = transform.Size * transform.Scale;
        var rect = new Rectangle((int)MathF.Round(topLeft.X), (int)MathF.Round(topLeft.Y), (int)MathF.Round(size.X), (int)MathF.Round(size.Y));
        if (rect.Width <= 0 || rect.Height <= 0)
            return;

        var target = new ViewportGizmoTarget(transform.WorldPosition.X, transform.WorldPosition.Y, transform.Size.X, transform.Size.Y, transform.Scale.X, transform.Scale.Y, topLeft.X, topLeft.Y);
        var handles = ViewportGizmoLayout.GetHandles(target, frame.GizmoMode ?? ViewportToolModes.Translate);

        DrawOutline(rect, _theme.Current.Colors["borderActive"], 2);
        DrawHandle(handles.Center);

        var mode = frame.GizmoMode ?? ViewportToolModes.Translate;
        if (string.Equals(mode, ViewportToolModes.Translate, StringComparison.Ordinal))
        {
            DrawLine(handles.BaseCorner, handles.TranslateXEnd, _theme.Current.Colors["axisX"]);
            DrawLine(handles.BaseCorner, handles.TranslateYEnd, _theme.Current.Colors["axisY"]);
            DrawHandle(handles.TranslateXEnd);
            DrawHandle(handles.TranslateYEnd);
        }
        else if (string.Equals(mode, ViewportToolModes.Scale, StringComparison.Ordinal))
        {
            DrawLine(handles.BaseCorner, handles.ScaleXEnd, _theme.Current.Colors["axisX"]);
            DrawLine(handles.BaseCorner, handles.ScaleYEnd, _theme.Current.Colors["axisY"]);
            DrawHandle(handles.ScaleXEnd);
            DrawHandle(handles.ScaleYEnd);
            DrawHandle(handles.ScaleCorner);
        }
        else if (string.Equals(mode, ViewportToolModes.Size, StringComparison.Ordinal))
        {
            DrawHandle(handles.SizeRightMid);
            DrawHandle(handles.SizeBottomMid);
            DrawHandle(handles.SizeCorner);
        }
    }

    /// <summary>
    /// A36 camera FOV gizmo: draws the authored world-space view rectangle
    /// (the project target resolution divided by the camera zoom, centered on the
    /// transform + Offset) — but only for the SELECTED camera entity. An always-on
    /// dim rect around unselected cameras read as belonging to whatever entity was
    /// selected (author report, 2026-12-02), so unselected cameras draw nothing.
    /// Editor mode only. Honest limitations: axis-aligned (camera Rotation is
    /// not reflected — the overlay line primitives are axis-aligned) and camera
    /// limits/follow are not applied — this shows the authored view, not the
    /// play-session view.
    /// </summary>
    private void DrawCameraFovOverlays(GameScene scene, EditorViewportFrame frame, XnaViewport gameViewport)
    {
        if (!ViewportOverlayPolicy.ShouldDraw(frame) || string.IsNullOrWhiteSpace(frame.SelectedId))
            return;

        var selectedId = frame.SelectedId;
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity is null ||
                !string.Equals(entity.Id.ToString("D"), selectedId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var camera = entity.GetComponent<GameCameraComponent>();
            if (camera is null)
                continue;

            var transform = entity.GetComponent<TransformComponent>();
            if (transform is null)
                continue;

            var zoom = MathF.Max(0.01f, camera.Zoom);
            // The authored view is the project target divided by zoom. Falling
            // back to the fit rect keeps free-aspect projects working (and the
            // legacy no-manifest path honest).
            var (targetWidth, targetHeight) = TargetResolution;
            var viewWidth = targetWidth > 0 ? targetWidth : gameViewport.Width;
            var viewHeight = targetHeight > 0 ? targetHeight : gameViewport.Height;
            var halfWidth = viewWidth / 2f / zoom;
            var halfHeight = viewHeight / 2f / zoom;
            var center = transform.WorldPosition + camera.Offset;
            var rect = new Rectangle(
                (int)MathF.Round(center.X - halfWidth),
                (int)MathF.Round(center.Y - halfHeight),
                (int)MathF.Round(halfWidth * 2f),
                (int)MathF.Round(halfHeight * 2f));
            if (rect.Width <= 0 || rect.Height <= 0)
                continue;

            DrawOutline(rect, _theme.Current.Colors["cyan"], 2);
            OverlayDrawsLastFrame++;
        }
    }

    private void DrawHandle(Vector2 center)
    {        var rect = new Rectangle((int)MathF.Round(center.X - HandleSize / 2f), (int)MathF.Round(center.Y - HandleSize / 2f), HandleSize, HandleSize);
        FillRect(rect, _theme.Current.Colors["pink"]);
    }

    private void DrawLine(Vector2 start, Vector2 end, Color color)
    {
        if (Math.Abs(start.Y - end.Y) < 0.001f)
        {
            var x = (int)MathF.Round(MathF.Min(start.X, end.X));
            var w = (int)MathF.Round(MathF.Abs(end.X - start.X));
            FillRect(new Rectangle(x, (int)MathF.Round(start.Y), Math.Max(1, w), 2), color);
            return;
        }

        if (Math.Abs(start.X - end.X) < 0.001f)
        {
            var y = (int)MathF.Round(MathF.Min(start.Y, end.Y));
            var h = (int)MathF.Round(MathF.Abs(end.Y - start.Y));
            FillRect(new Rectangle((int)MathF.Round(start.X), y, 2, Math.Max(1, h)), color);
        }
    }

    private void DrawOutline(Rectangle rectangle, Color color, int thickness)
    {
        FillRect(new Rectangle(rectangle.Left, rectangle.Top, rectangle.Width, thickness), color);
        FillRect(new Rectangle(rectangle.Left, rectangle.Bottom - thickness, rectangle.Width, thickness), color);
        FillRect(new Rectangle(rectangle.Left, rectangle.Top, thickness, rectangle.Height), color);
        FillRect(new Rectangle(rectangle.Right - thickness, rectangle.Top, thickness, rectangle.Height), color);
    }

    private void FillRect(Rectangle rectangle, Color color)
    {
        if (rectangle.Width <= 0 || rectangle.Height <= 0)
            return;

        _spriteBatch.Draw(_pixel, rectangle, color);
        OverlayDrawsLastFrame++;
    }
}
