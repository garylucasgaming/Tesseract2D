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
    /// Per-frame tilemap overlay input, composed and pushed by FrontendGame each
    /// Draw (null disables the overlay entirely). The renderer itself never
    /// builds overlay data — it only gates and draws.
    /// </summary>
    public TilemapOverlayFrame? TilemapOverlayFrame { get; set; }

    private readonly TilemapGridOverlay _tilemapGridOverlay = new();
    private TilemapOverlayDrawTarget? _tilemapOverlayDrawTarget;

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

        // Letterbox bars: clear the whole back buffer BLACK, then restore the
        // game rectangle for every batch below — SpriteBatch builds its
        // projection from the device viewport and glViewport maps the clipped
        // NDC cube into the game area, so scene content stays out of the bars
        // without any scissor state. Black, not a dimmed canvas tint: the
        // lighting composite multiplies the unlit game area down to pure
        // black, so any lighter bar tint reads as a light leak along the
        // letterbox edge (the multiply can never brighten the bars back).
        _graphicsDevice.Viewport = fullViewport;
        _graphicsDevice.Clear(Color.Black);
        _graphicsDevice.Viewport = gameViewport;

        try
        {
            // Raycast-override play frames draw in viewport pixel space rather
            // than through a scene/editor camera matrix.
            var raycastPlay = frame.PlayModeActive && scene.Systems.RaycastRenderOverrideActive;

            _spriteBatch.Begin();
            try
            {
            // Play mode paints the authored camera's background color; editor
            // mode keeps the theme canvas chrome. Alpha composites over the
            // black-cleared back buffer, matching the desktop host's fill.
            // Raycast-override play frames use an opaque black fill when the
            // scene authors no camera.
            var playBackground = frame.PlayModeActive && scene.HasActiveCamera
                ? scene.ActiveCamera.BackgroundColor
                : raycastPlay
                    ? new Vector4(0f, 0f, 0f, 1f)
                    : (Vector4?)null;
            DrawGameAreaChrome(gameViewport, frame.PlayModeActive, playBackground);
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
            // RaycastRenderSystem projects its columns/billboards directly in
            // gameViewport pixel coordinates, so an active raycast play frame
            // must not inherit the editor camera (or a scene camera) matrix.
            if (raycastPlay)
                viewMatrix = Matrix.Identity;
            // Snapshot for system-owned sub-batches: SpriteRenderSystem re-opens
            // this batch with the same state plus an effect for shader sprites.
            var cameraBatchState = new SpriteBatchState { TransformMatrix = viewMatrix };
            _spriteBatch.Begin(transformMatrix: viewMatrix);
            try
            {
                if (!frame.PlayModeActive)
                    DrawEditorGridAndAxes(session);

                scene.Render(_spriteBatch, _content);
                scene.Systems.Render(_spriteBatch, _content, cameraBatchState);
                scene.Systems.RenderUI(_spriteBatch, _content, UISpace.World);

                if (!frame.PlayModeActive)
                    DrawSelectionOverlay(scene, frame);

                if (!frame.PlayModeActive)
                    DrawCameraFovOverlays(scene, frame, gameViewport);

                // Phase 3a tilemap grid overlay: guarded hook only — the overlay
                // owns its draw calls inside this batch.
                if (!frame.PlayModeActive)
                    DrawTilemapGridOverlay(session, frame, gameViewport);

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
    /// Paints the game-area background and, in editor mode only, a 1 px
    /// game-area outline in device coordinates (which are fit-rect-relative).
    /// Play mode fills with the authored camera's background color (alpha
    /// composites over the black-cleared back buffer); editor mode keeps the
    /// theme canvas fill — it is editor chrome, like the outline. The outline
    /// is editor chrome: play mode and final game builds must present the
    /// authored frame without it. Deliberately does not touch
    /// <see cref="OverlayDrawsLastFrame"/>, which counts selection/gizmo draws only.
    /// </summary>
    private void DrawGameAreaChrome(XnaViewport gameViewport, bool playModeActive, Vector4? playBackground)
    {
        var gameRect = new Rectangle(0, 0, gameViewport.Width, gameViewport.Height);
        if (gameRect.Width <= 0 || gameRect.Height <= 0)
            return;

        var fill = playBackground.HasValue ? new Color(playBackground.Value) : _theme.Current.Colors["canvas"];
        _spriteBatch.Draw(_pixel, gameRect, fill);
        if (!playModeActive)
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

    /// <summary>
    /// Resolves the frame's SelectedId to its entity through the manager's
    /// indexed Guid lookup (O(1) dictionary access). Entity ids are stable
    /// Guids, so this needs no cache or invalidation signal — the manager's
    /// dictionary is the always-current index. Replaces the former per-frame
    /// overlay walk over the serializable-entities list, which allocated a
    /// fresh list plus a Guid-to-string and compare per entity on every editor
    /// frame. "D" exact-format parsing mirrors the old "D"-string comparison.
    /// </summary>
    private static GameObject? ResolveSelectedEntity(GameScene scene, string selectedId)
        => Guid.TryParseExact(selectedId, "D", out var id) ? scene.Entities.Find(id) : null;

    private void DrawSelectionOverlay(GameScene scene, EditorViewportFrame frame)
    {
        if (!ViewportOverlayPolicy.ShouldDraw(frame))
            return;

        var entity = ResolveSelectedEntity(scene, frame.SelectedId!);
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

        // Only the SELECTED camera entity draws (see the doc comment above): the
        // id match resolves to exactly one entity, so the former full walk
        // enumerating every serializable entity per frame reduced to this.
        var entity = ResolveSelectedEntity(scene, frame.SelectedId);
        if (entity is null)
            return;

        var camera = entity.GetComponent<GameCameraComponent>();
        if (camera is null)
            return;

        var transform = entity.GetComponent<TransformComponent>();
        if (transform is null)
            return;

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
            return;

        DrawOutline(rect, _theme.Current.Colors["cyan"], 2);
        OverlayDrawsLastFrame++;
    }

    /// <summary>
    /// Phase 3a tilemap grid overlay hook. Guarded: editor mode (outer call),
    /// the Tile Paint tool mode, and a paint-mode-enabled overlay frame only.
    /// Draws inside the active camera batch via the adapter below; geometry
    /// comes from TilemapOverlayModel over MapGridMath and data from the
    /// FrontendGame-composed snapshot — this method never reads scene objects.
    /// </summary>
    private void DrawTilemapGridOverlay(SessionGlobals session, EditorViewportFrame frame, XnaViewport gameViewport)
    {
        var overlayFrame = TilemapOverlayFrame;
        if (overlayFrame is null ||
            !overlayFrame.PaintMode ||
            !string.Equals(frame.GizmoMode, ViewportToolModes.TilePaint, StringComparison.Ordinal))
        {
            return;
        }

        // Visible world rect: same camera math as DrawEditorGridAndAxes. The
        // overlay grows the window per projection (iso/dual) before culling.
        var camera = session.EditorCamera;
        var zoom = Math.Max(camera.Zoom, 0.01f);
        var halfWidth = gameViewport.Width / (2f * zoom) + 1f;
        var halfHeight = gameViewport.Height / (2f * zoom) + 1f;
        _tilemapOverlayDrawTarget ??= new TilemapOverlayDrawTarget(_spriteBatch, _pixel, _theme, this);
        _tilemapGridOverlay.Draw(
            overlayFrame,
            _tilemapOverlayDrawTarget,
            camera.Position.X - halfWidth,
            camera.Position.Y - halfHeight,
            camera.Position.X + halfWidth,
            camera.Position.Y + halfHeight);
    }

    /// <summary>
    /// Bridge from the overlay's draw primitives onto the renderer's shared
    /// pixel texture and SpriteBatch. Never opens or closes a batch — it only
    /// adds draws to the camera batch the hook runs inside.
    /// </summary>
    private sealed class TilemapOverlayDrawTarget : ITilemapOverlayDrawTarget
    {
        private readonly SpriteBatch _spriteBatch;
        private readonly Texture2D _pixel;
        private readonly FrontendThemeState _theme;
        private readonly FrontendViewportRenderer _owner;
        // Ghost tileset texture cache. A failed load is remembered with the
        // built XNB's stamp at failure time, not as a permanent miss: after a
        // content pass (re)builds the asset (newer LastWriteTimeUtc) the next
        // attempt re-arms the load instead of serving the stale failure.
        private readonly Dictionary<string, TilesetCacheEntry> _textureCache = new(StringComparer.OrdinalIgnoreCase);

        private readonly record struct TilesetCacheEntry(Texture2D? Texture, long StampUtcTicks);

        public TilemapOverlayDrawTarget(
            SpriteBatch spriteBatch,
            Texture2D pixel,
            FrontendThemeState theme,
            FrontendViewportRenderer owner)
        {
            _spriteBatch = spriteBatch;
            _pixel = pixel;
            _theme = theme;
            _owner = owner;
        }

        public void FillRect(Rectangle rectangle, Color color)
        {
            if (rectangle.Width <= 0 || rectangle.Height <= 0)
                return;

            _spriteBatch.Draw(_pixel, rectangle, color);
            _owner.OverlayDrawsLastFrame++;
        }

        public void DrawLine(Vector2 start, Vector2 end, Color color)
        {
            var delta = end - start;
            var length = delta.Length();
            if (length < 0.01f)
                return;

            // One rotated 1×1 sprite stretched to (length, 2) along the segment,
            // so diagonal iso/dual lattice lines stay a single draw call each.
            var angle = MathF.Atan2(delta.Y, delta.X);
            _spriteBatch.Draw(
                _pixel,
                start,
                null,
                color,
                angle,
                new Vector2(0f, 0.5f),
                new Vector2(length, 2f),
                SpriteEffects.None,
                0f);
            _owner.OverlayDrawsLastFrame++;
        }

        public void DrawSprite(Texture2D texture, Rectangle destination, Rectangle source, Color color)
        {
            _spriteBatch.Draw(texture, destination, source, color);
            _owner.OverlayDrawsLastFrame++;
        }

        public Color ThemeColor(string token)
        {
            if (_theme.Current.Colors.TryGetValue(token, out var color))
                return color;

            return _theme.Current.Colors.TryGetValue("accent", out var accent)
                ? accent
                : Color.White;
        }

        public Texture2D? LoadTilesetTexture(string? tileSetPath)
        {
            if (string.IsNullOrWhiteSpace(tileSetPath))
                return null;

            // Same content lookup the runtime TileMapRenderSystem uses.
            var relativePath = AssetManager.GetContentRelativePath(
                Path.GetFileNameWithoutExtension(tileSetPath),
                AssetType.Texture);

            if (_textureCache.TryGetValue(tileSetPath, out var cached))
            {
                if (cached.Texture is { IsDisposed: false })
                    return cached.Texture;

                // Stale entry. A previous failure (null texture) retries only
                // when the built XNB is newer than the failed attempt — a
                // content pass rebuilding the asset re-arms the load, while an
                // unchanged stamp keeps serving the miss so a broken asset
                // cannot trigger a per-frame reload loop. A disposed texture
                // retries unconditionally: the current manager can produce a
                // fresh one, so the retry ends once it is cached again.
                if (cached.Texture is null && XnbStampUtcTicks(relativePath) <= cached.StampUtcTicks)
                    return null;
            }

            var stamp = XnbStampUtcTicks(relativePath);
            try
            {
                var texture = _owner._content.Load<Texture2D>(relativePath);
                _textureCache[tileSetPath] = new TilesetCacheEntry(texture, stamp);
                return texture;
            }
            catch (Exception exception)
            {
                Log.Warning($"[TilemapOverlay] tilesheet '{tileSetPath}' unavailable for ghost: {exception.Message}");
                _textureCache[tileSetPath] = new TilesetCacheEntry(null, stamp);
                return null;
            }
        }

        /// <summary>
        /// LastWriteTimeUtc ticks of the .xnb the ContentManager would load for
        /// a tilesheet key, or 0 when it is not built yet. MonoGame combines
        /// RootDirectory with the asset path and appends ".xnb"; probing that
        /// exact file keeps the not-built-yet miss cheap (one stat per failed
        /// entry per frame, no ContentManager exception) and lets a later
        /// content pass pick up the newly built asset on the next frame.
        /// </summary>
        private long XnbStampUtcTicks(string relativePath)
        {
            try
            {
                var xnbPath = Path.Combine(_owner._content.RootDirectory, relativePath + ".xnb");
                return File.Exists(xnbPath) ? File.GetLastWriteTimeUtc(xnbPath).Ticks : 0L;
            }
            catch
            {
                return 0L;
            }
        }
    }

    private void DrawHandle(Vector2 center)    {        var rect = new Rectangle((int)MathF.Round(center.X - HandleSize / 2f), (int)MathF.Round(center.Y - HandleSize / 2f), HandleSize, HandleSize);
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
