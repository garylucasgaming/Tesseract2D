using Engine.Core.Diagnostics;
using Engine.Core.ECS;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;

namespace Engine.Desktop.Host
{
    /// <summary>
    /// Presents a host scene through the real MonoGame DesktopGL window. Renders
    /// letterboxed to the project's authored resolution so a resized window keeps
    /// the project framing; at the authored window size the game area fills it.
    /// Also presents the engine's debug overlay (Tool 2) over the full back
    /// buffer when the DebugOverlay debug tool is enabled.
    /// </summary>
    public sealed class MonoGameFrameRenderer : IFrameRenderer, IFrameDebugOverlay
    {
        // Pure black: the lighting composite multiplies the unlit game area
        // down to black, so any lighter bar tint reads as a light leak along
        // the letterbox edge (same artifact the editor viewport had with its
        // dimmed-canvas bar clear).
        private static readonly Color BarColor = Color.Black;

        private readonly GraphicsDevice _graphicsDevice;
        private readonly ContentManager _content;
        private SpriteBatch? _spriteBatch;
        private Texture2D? _pixel;
        private readonly DebugOverlayRenderer _overlayRenderer;
        public MonoGameFrameRenderer(GraphicsDevice graphicsDevice, ContentManager content)
        {
            _graphicsDevice = graphicsDevice;
            _content = content;
            // 2x pixel scale so the 8px glyphs stay readable at common window sizes.
            _overlayRenderer = new DebugOverlayRenderer(graphicsDevice, scale: 2);
        }

        public void Initialize(SessionGlobals session)
        {
            _spriteBatch ??= new SpriteBatch(_graphicsDevice);
            _pixel ??= new Texture2D(_graphicsDevice, 1, 1);
            _pixel.SetData([Color.White]);
            session.SetViewport(_graphicsDevice.Viewport);
        }

        public void Render(GameScene scene, SessionGlobals session)
        {
            var spriteBatch = _spriteBatch ?? throw new InvalidOperationException(
                "[MonoGameFrameRenderer] Initialize must be called before Render.");

            var backBuffer = _graphicsDevice.PresentationParameters;
            var fullViewport = new Viewport(0, 0, backBuffer.BackBufferWidth, backBuffer.BackBufferHeight);

            var (targetWidth, targetHeight) = ViewportLayout.GetTargetResolution(
                session.Context.CurrentProjectManifest);
            var fit = ViewportLayout.Fit(
                backBuffer.BackBufferWidth,
                backBuffer.BackBufferHeight,
                targetWidth,
                targetHeight);
            var gameViewport = new Viewport(fit.X, fit.Y, Math.Max(1, fit.Width), Math.Max(1, fit.Height));

            _graphicsDevice.Viewport = fullViewport;
            _graphicsDevice.Clear(BarColor);
            _graphicsDevice.Viewport = gameViewport;
            session.SetViewport(gameViewport);

            try
            {
                scene.Systems.GetSystem<UIInputSystem>()?.SetViewport(gameViewport);

                // The authored camera paints its own background color; scenes
                // without a camera fall back to opaque black. Alpha composites
                // over the black bar clear, so lower alpha reads darker.
                var background = scene.HasActiveCamera
                    ? new Color(scene.ActiveCamera.BackgroundColor)
                    : Color.Black;
                spriteBatch.Begin(samplerState: SamplerState.PointClamp);
                spriteBatch.Draw(_pixel, new Rectangle(0, 0, gameViewport.Width, gameViewport.Height), background);
                spriteBatch.End();

                // World pass uses the active play camera exactly like the editor
                // viewport does; scenes without a camera keep an identity view.
                // Raycast-override frames draw directly in viewport pixel space,
                // so they always use an identity world matrix.
                var raycastOverride = scene.Systems.RaycastRenderOverrideActive;
                var viewMatrix = !raycastOverride && scene.HasActiveCamera
                    ? scene.ActiveCamera.GetViewMatrix(gameViewport)
                    : Matrix.Identity;
                // Snapshot for system-owned sub-batches: SpriteRenderSystem
                // re-opens this batch with the same PointClamp sampler plus an
                // effect for shader sprites.
                var playBatchState = new SpriteBatchState
                {
                    SamplerState = SamplerState.PointClamp,
                    TransformMatrix = viewMatrix,
                };
                spriteBatch.Begin(samplerState: SamplerState.PointClamp, transformMatrix: viewMatrix);
                scene.Render(spriteBatch, _content);
                scene.Systems.Render(spriteBatch, _content, playBatchState);
                scene.Systems.RenderUI(spriteBatch, _content, UISpace.World);
                spriteBatch.End();

                spriteBatch.Begin(samplerState: SamplerState.PointClamp);
                scene.Systems.RenderUI(spriteBatch, _content, UISpace.Screen);
                spriteBatch.End();
            }
            finally
            {
                _graphicsDevice.Viewport = fullViewport;
            }
        }

        /// <summary>
        /// Debug overlay (Tool 2): GameHost calls this once per frame after its
        /// scene render passes, while the DebugOverlay tool is enabled. Drawn
        /// over the full back buffer (not the letterboxed game viewport) so the
        /// panel stays at the window's top-left corner.
        /// </summary>
        public void DrawOverlay(DebugOverlaySnapshot snapshot)
        {
            var spriteBatch = _spriteBatch ?? throw new InvalidOperationException(
                "[MonoGameFrameRenderer] Initialize must be called before Render.");

            var backBuffer = _graphicsDevice.PresentationParameters;

            var fullViewport = new Viewport(0, 0, backBuffer.BackBufferWidth, backBuffer.BackBufferHeight);

            _graphicsDevice.Viewport = fullViewport;
            spriteBatch.Begin(samplerState: SamplerState.PointClamp);
            try
            {
                _overlayRenderer.Draw(
                    spriteBatch,
                    snapshot,
                    new Rectangle(0, 0, fullViewport.Width, fullViewport.Height));
            }
            finally
            {
                spriteBatch.End();
            }
        }

        public void Shutdown()
        {
            _spriteBatch?.Dispose();
            _spriteBatch = null;
            _pixel?.Dispose();
            _pixel = null;
            _overlayRenderer.Dispose();
        }
    }
}
