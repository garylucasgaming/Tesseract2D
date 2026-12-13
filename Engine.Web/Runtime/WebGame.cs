using Engine.Core.Diagnostics;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;

namespace Engine_Web.Runtime
{
    /// <summary>
    /// KNI BlazorGL host: replaces the Phase-2 placeholder <c>Engine_WebGame</c>
    /// with the shared <see cref="GameBootstrap"/> so the web target runs real
    /// engine scenes. Mirrors the desktop host's split — the KNI Game owns the
    /// platform lifecycle (canvas, browser frame loop via TickDotNet), the shared
    /// bootstrap owns project context, manifest, scene load and the fixed-step
    /// engine loop.
    /// <para>
    /// The bundled project (manifest + scene YAML) arrives in memory via
    /// <see cref="WebProjectStore"/>; content XNBs stream from
    /// <c>wwwroot/content</c> through the ContentManager. The gameplay assembly
    /// is statically referenced (Engine.Gameplay), so TypeResolver sees its types
    /// without Assembly.Load.
    /// </para>
    /// </summary>
    public sealed class WebGame : Game
    {
        private readonly GraphicsDeviceManager _graphics;
        private readonly WebProjectStore _store;
        private GameBootstrap _bootstrap = null!;
        private GameHost _host = null!;

        public WebGame(WebProjectStore? store = null)
        {
            _store = store ?? new WebProjectStore(null, null, null);
            _graphics = new GraphicsDeviceManager(this);
            // KNI TitleContainer fetches XNBs over HTTP relative to the page base;
            // wwwroot/content mirrors the built Content/Bin/Content layout.
            Content.RootDirectory = "content";
            IsMouseVisible = true;
        }

        protected override void Initialize()
        {
            base.Initialize();

            // Platform-neutral sequencing lives in GameBootstrap (Engine.Core.Runtime);
            // this host only owns canvas lifecycle, input, and renderer wiring.
            // ProjectRoot stays null (no file system on wasm): the manifest and
            // scenes come from the WebProjectStore instead of disk.
            _bootstrap = GameBootstrap.Initialize(new GameBootstrapOptions
            {
                ProjectRoot = null,
                Input = new MonoGameInputSource { IsActiveProvider = () => IsActive },
                Content = Content,
                LogPrefix = "[Web]"
            });

            if(_store.Manifest is { } manifest)
            {
                // Same ambient context the disk hosts fill via the bootstrap's
                // manifest load path; the letterboxing renderer reads it.
                _bootstrap.Context.CurrentProjectManifest = manifest;
                _bootstrap.Context.CurrentProjectName = _store.ProjectName;
            }

            Log.Info($"[Web] Project: {_store.ProjectName ?? "(none)"}; content root: {Content.RootDirectory}");

            // BF35: tracked manager shares the game Content's service provider +
            // root so the render passes see the same device and asset cache.
            var trackedContent = new TrackedContentManager(Content.ServiceProvider, Content.RootDirectory);
            var renderer = new WebFrameRenderer(GraphicsDevice, trackedContent);
            _host = _bootstrap.StartHost(renderer, trackedContent);

            // StartHost attaches the fallback empty scene (no disk manifest path);
            // swap in the bundled startup scene now that the host exists.
            if(_store.StartupScenePath is { } scenePath)
            {
                try
                {
                    _host.LoadScene(scenePath);
                    Log.Info($"[Web] Startup scene loaded: {scenePath}");
                }
                catch(Exception ex)
                {
                    Log.Error($"[Web] Could not load bundled scene '{scenePath}': {ex.Message}");
                }
            }
        }

        protected override void Update(GameTime gameTime)
        {
            var deltaTime = (float)gameTime.ElapsedGameTime.TotalSeconds;
            _bootstrap.RunFrame(deltaTime);

            base.Update(gameTime);
        }

        protected override void Draw(GameTime gameTime)
        {
            _host.Render();
            base.Draw(gameTime);
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing && _host is not null)
            {
                _host.Shutdown();
                _bootstrap.Session.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
