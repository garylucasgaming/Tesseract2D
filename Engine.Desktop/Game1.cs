using Engine.Core.ECS;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System;
using System.IO;

namespace Engine.Desktop
{
    /// <summary>
    /// Standalone DesktopGL front end. The MonoGame window owns the platform
    /// lifecycle; the shared <see cref="GameHost"/> owns the engine frame loop.
    /// </summary>
    public class Game1 : Game
    {
        private const float TargetTickTime = 1f / 60f;

        private readonly GraphicsDeviceManager _graphics;
        private EngineContext _context = null!;
        private SessionGlobals _session = null!;
        private GameHost _host = null!;
        private float _physicsAccumulator;

        public Game1()
        {
            _graphics = new GraphicsDeviceManager(this);
            Content.RootDirectory = "Content";
            IsMouseVisible = true;
        }

        protected override void Initialize()
        {
            base.Initialize();

            var projectRoot = Environment.GetEnvironmentVariable("TESSERACT2D_PROJECT_ROOT");
            _context = new EngineContext
            {
                CurrentProjectRoot = string.IsNullOrWhiteSpace(projectRoot) ? null : projectRoot
            };

            var scenePath = Environment.GetEnvironmentVariable("TESSERACT2D_SCENE");
            var hasSceneOverride = !string.IsNullOrWhiteSpace(scenePath) && File.Exists(scenePath);
            if(!string.IsNullOrWhiteSpace(scenePath) && !hasSceneOverride)
            {
                Log.Warning(
                    $"[DesktopGL] TESSERACT2D_SCENE '{scenePath}' does not exist; falling back to manifest or an empty scene.");
            }

            ProjectManifest manifest = null;
            if(!hasSceneOverride && !string.IsNullOrWhiteSpace(projectRoot))
            {
                var manifestPath = ProjectLayout.GetManifestPath(projectRoot);
                if(File.Exists(manifestPath))
                {
                    try
                    {
                        manifest = ProjectManifestSerializer.Load(manifestPath);
                        _context.CurrentProjectManifest = manifest;
                        _context.CurrentProjectName = string.IsNullOrWhiteSpace(manifest.ProjectName)
                            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot)))
                            : manifest.ProjectName;
                    }
                    catch(Exception ex)
                    {
                        Log.Warning($"[DesktopGL] Could not read project manifest at '{manifestPath}': {ex.Message}");
                    }
                }
                else
                {
                    Log.Warning(
                        $"[DesktopGL] No project manifest at '{manifestPath}'. Falling back to an empty scene.");
                }
            }

            _session = new SessionGlobals(_context, new MonoGameInputSource());
            Globals.Current = _session;

            // Size the runtime window to the project's authored resolution so the
            // game framing matches the editor letterbox. Manifest-less runs keep
            // MonoGame's default window size.
            if(manifest?.Rendering is { } rendering &&
               rendering.TargetWidth > 0 && rendering.TargetHeight > 0)
            {
                _graphics.PreferredBackBufferWidth = rendering.TargetWidth;
                _graphics.PreferredBackBufferHeight = rendering.TargetHeight;
                _graphics.ApplyChanges();
            }

            var renderer = new MonoGameFrameRenderer(GraphicsDevice, Content);
            _host = new GameHost(_context, _session, renderer);
            _host.Initialize();

            if(hasSceneOverride)
            {
                _host.LoadScene(scenePath!);
            }
            else if(manifest != null)
            {
                try
                {
                    _host.LoadManifestScenes(manifest, projectRoot);
                }
                catch(Exception ex)
                {
                    Log.Error($"[DesktopGL] Could not load manifest scenes: {ex.Message}");
                    _host.AttachScene(new GameScene(_context, session: _session));
                }
            }
            else
            {
                _host.AttachScene(new GameScene(_context, session: _session));
            }

            _context.PlayState = true;

            Exiting += (_, _) => _host.Shutdown();
        }

        protected override void Update(GameTime gameTime)
        {
            if(GamePad.GetState(PlayerIndex.One).Buttons.Back == ButtonState.Pressed ||
               Keyboard.GetState().IsKeyDown(Keys.Escape))
            {
                Exit();
            }

            float deltaTime = (float)gameTime.ElapsedGameTime.TotalSeconds;
            _host.Update(deltaTime, () =>
            {
                _physicsAccumulator += deltaTime;
                while(_physicsAccumulator >= TargetTickTime)
                {
                    _host.TickUpdate(TargetTickTime);
                    _physicsAccumulator -= TargetTickTime;
                }
            });

            base.Update(gameTime);
        }

        protected override void Draw(GameTime gameTime)
        {
            _host.Render();
            base.Draw(gameTime);
        }
    }
}
