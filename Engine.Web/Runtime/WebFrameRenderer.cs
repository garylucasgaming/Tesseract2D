using Engine.Core.ECS;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;

namespace Engine_Web.Runtime
{
    /// <summary>
    /// Presents a host scene on the KNI BlazorGL canvas. Models the desktop
    /// <c>MonoGameFrameRenderer</c>: letterboxes to the project's authored target
    /// resolution so a resized browser window keeps the project framing; at the
    /// authored size the game area fills the canvas. The debug overlay (Tool 2)
    /// is a desktop host concern and is not wired here.
    /// </summary>
    public sealed class WebFrameRenderer : IFrameRenderer
    {
        // Same rationale as the desktop renderer: the lighting composite multiplies
        // the unlit game area down to black, so a lighter bar tint reads as a leak.
        private static readonly Color BarColor = Color.Black;

        private readonly GraphicsDevice _graphicsDevice;
        private readonly ContentManager _content;
        private SpriteBatch? _spriteBatch;
        private Texture2D? _pixel;

        public WebFrameRenderer(GraphicsDevice graphicsDevice, ContentManager content)
        {
            _graphicsDevice = graphicsDevice;
            _content = content;
        }

        public void Initialize(SessionGlobals session)
        {
            _spriteBatch ??= new SpriteBatch(_graphicsDevice);
            _pixel ??= new Texture2D(_graphicsDevice, 1, 1);
            _pixel.SetData(new[] { Color.White });
            session.SetViewport(_graphicsDevice.Viewport);
        }

        public void Render(GameScene scene, SessionGlobals session)
        {
            var spriteBatch = _spriteBatch ?? throw new InvalidOperationException(
                "[WebFrameRenderer] Initialize must be called before Render.");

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

        public void Shutdown()
        {
            _spriteBatch?.Dispose();
            _spriteBatch = null;
            _pixel?.Dispose();
            _pixel = null;
        }
    }
}
