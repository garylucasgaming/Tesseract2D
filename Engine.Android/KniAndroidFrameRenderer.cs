using Engine.Core.Diagnostics;
using Engine.Core.ECS;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;

namespace Engine.Android
{
    /// <summary>
    /// Presents a host scene through the KNI Android window. Same presentation
    /// contract as <c>Engine.Desktop.Host.MonoGameFrameRenderer</c>: letterboxed to
    /// the project's authored resolution so any device size keeps the project
    /// framing, plus the engine's debug overlay (Tool 2) over the full back buffer.
    /// The renderer owns a <see cref="TrackedContentManager"/> instance that is
    /// shared with the host via <see cref="GameBootstrap.StartHost"/>.
    /// <para>
    /// KNI keeps the Microsoft.Xna.Framework namespaces, so this is engine code
    /// identical to the desktop renderer except for the namespace and ownership
    /// comments.
    /// </para>
    /// </summary>
    public sealed class KniAndroidFrameRenderer : IFrameRenderer, IFrameDebugOverlay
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

        public KniAndroidFrameRenderer(GraphicsDevice graphicsDevice, ContentManager content)
        {
            _graphicsDevice = graphicsDevice;
            _content = content;
            // 2x pixel scale so the 8px glyphs stay readable on phone densities.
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
                "[KniAndroidFrameRenderer] Initialize must be called before Render.");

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

                // Snapshot for system-owned sub-batches: SpriteRenderSystem
                // re-opens this batch with the same PointClamp sampler plus an
                // effect for shader sprites.
                var playBatchState = new SpriteBatchState { SamplerState = SamplerState.PointClamp };
                spriteBatch.Begin(samplerState: SamplerState.PointClamp);
                var background = scene.HasActiveCamera
                    ? new Color(scene.ActiveCamera.BackgroundColor)
                    : Color.Black;
                spriteBatch.Draw(_pixel, new Rectangle(0, 0, gameViewport.Width, gameViewport.Height), background);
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
        /// panel stays at the top-left corner.
        /// </summary>
        public void DrawOverlay(DebugOverlaySnapshot snapshot)
        {
            var spriteBatch = _spriteBatch ?? throw new InvalidOperationException(
                "[KniAndroidFrameRenderer] Initialize must be called before Render.");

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
