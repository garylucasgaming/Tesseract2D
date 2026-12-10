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
    /// </summary>
    public sealed class MonoGameFrameRenderer : IFrameRenderer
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

        public MonoGameFrameRenderer(GraphicsDevice graphicsDevice, ContentManager content)
        {
            _graphicsDevice = graphicsDevice;
            _content = content;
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

                // Snapshot for system-owned sub-batches: SpriteRenderSystem
                // re-opens this batch with the same PointClamp sampler plus an
                // effect for shader sprites.
                var playBatchState = new SpriteBatchState { SamplerState = SamplerState.PointClamp };
                spriteBatch.Begin(samplerState: SamplerState.PointClamp);
                spriteBatch.Draw(_pixel, new Rectangle(0, 0, gameViewport.Width, gameViewport.Height), Color.CornflowerBlue);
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

        public void Shutdown()
        {
            _spriteBatch?.Dispose();
            _spriteBatch = null;
            _pixel?.Dispose();
            _pixel = null;
        }
    }
}
