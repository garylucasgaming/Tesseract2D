using Engine.Core.Diagnostics;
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
using System.Reflection;

namespace Engine.Desktop.Host
{
    /// <summary>
    /// Standalone DesktopGL host. The MonoGame window owns the platform lifecycle;
    /// the shared <see cref="GameHost"/> owns the engine frame loop.
    /// <para>
    /// The host reads the same three things the editor viewport reads: the project
    /// manifest, <c>Content/Bin/Content</c>, and the built gameplay assembly. It
    /// builds none of them.
    /// </para>
    /// </summary>
    public sealed class DesktopGame : Game
    {
        private const float TargetTickTime = 1f / 60f;

        private readonly DesktopLaunchOptions _options;
        private readonly GraphicsDeviceManager _graphics;
        private EngineContext _context = null!;
        private SessionGlobals _session = null!;
        private GameHost _host = null!;
        private DesktopLogFile? _logFile;
        private float _physicsAccumulator;
        private bool _f3WasDown;

        public DesktopGame(DesktopLaunchOptions? options = null)
        {
            _options = options ?? new DesktopLaunchOptions();
            _graphics = new GraphicsDeviceManager(this);
            Content.RootDirectory = "Content";
            IsMouseVisible = true;
            // Keep the letterbox observable: a resized window must letterbox, not stretch.
            Window.AllowUserResizing = true;
        }

        protected override void Initialize()
        {
            base.Initialize();

            var projectRoot = _options.ProjectRoot;
            _logFile = DesktopLogFile.TryCreate(projectRoot);
            Log.Info($"[DesktopGL] Desktop log: {_logFile?.FilePath ?? "(file logging unavailable)"}");
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

            _context = new EngineContext
            {
                CurrentProjectRoot = string.IsNullOrWhiteSpace(projectRoot) ? null : projectRoot
            };
            // Ambient engine consumers (AssetManager, Spritesheet fallbacks) read the
            // static current context; this process is the current project.
            EngineContext.Current = _context;

            var manifest = LoadManifest(projectRoot);
            _context.CurrentProjectManifest = manifest;
            _context.CurrentProjectName = ResolveProjectName(projectRoot, manifest);

            _session = new SessionGlobals(_context, new MonoGameInputSource { IsActiveProvider = () => IsActive });
            Globals.Current = _session;

            if(!string.IsNullOrWhiteSpace(projectRoot))
            {
                ConfigureContentRoot(projectRoot, manifest);
            }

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

            Window.Title = string.IsNullOrWhiteSpace(_context.CurrentProjectName)
                ? "Tesseract2D"
                : $"{_context.CurrentProjectName} - Tesseract2D";

            Log.Info($"[DesktopGL] Project root: {projectRoot ?? "(none)"}");
            LoadGameplayAssembly();

            // BF35: the tracked manager records every runtime Load<T> (key,
            // type, instance, estimated bytes) and shares the Game content's
            // service provider + root, so the render passes see the same
            // device and asset cache — only tracking/eviction are new. The
            // host owns it; scene unload/switch paths sweep assets no active
            // scene references anymore.
            var trackedContent = new TrackedContentManager(Content.ServiceProvider, Content.RootDirectory);
            var renderer = new MonoGameFrameRenderer(GraphicsDevice, trackedContent);
            _host = new GameHost(_context, _session, renderer);
            _host.TrackedContent = trackedContent;
            _host.Initialize();

            var scenePath = _options.ScenePath;
            if(!string.IsNullOrWhiteSpace(scenePath) && File.Exists(scenePath))
            {
                // An explicit scene replaces the manifest scene set, but the project
                // context above (manifest, content root, databases) still applies.
                _host.LoadScene(scenePath);
            }
            else
            {
                if(!string.IsNullOrWhiteSpace(scenePath))
                {
                    Log.Warning(
                        $"[DesktopGL] Scene override '{scenePath}' does not exist; falling back to the manifest scene set.");
                }

                LoadProjectScenes(manifest, projectRoot);
            }

            _context.PlayState = true;

            // SystemsManager wires the ContentManager into audio and animation during a
            // render pass. Play state is already on here, so prime one frame before the
            // loop's first Update or a play-on-start audio component would load against
            // a bank that has no ContentManager yet.
            _host.Render();

            Exiting += (_, _) =>
            {
                AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
                _host.Shutdown();
                _session.Dispose();
                _logFile?.Dispose();
            };
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Log.Error($"[DesktopGL] Unhandled exception: {e.ExceptionObject}");
        }

        protected override void Update(GameTime gameTime)
        {
            if(_options.ExitOnEscape &&
               (GamePad.GetState(PlayerIndex.One).Buttons.Back == ButtonState.Pressed ||
                Keyboard.GetState().IsKeyDown(Keys.Escape)))
            {
                Exit();
            }

            // Debug overlay (Tool 2): F3 flips the tool at runtime,
            // edge-detected so holding the key toggles once.
            var keyboard = Keyboard.GetState();
            if(keyboard.IsKeyDown(Keys.F3) && !_f3WasDown)
            {
                DebugTools.SetEnabled(
                    DebugTool.DebugOverlay,
                    !DebugTools.IsEnabled(DebugTool.DebugOverlay));
            }

            _f3WasDown = keyboard.IsKeyDown(Keys.F3);

            var deltaTime = (float)gameTime.ElapsedGameTime.TotalSeconds;
            _host.Update(deltaTime, () =>
            {
                _physicsAccumulator += deltaTime;
                while(_physicsAccumulator >= TargetTickTime)
                {
                    _host.TickUpdate(TargetTickTime);
                    _physicsAccumulator -= TargetTickTime;
                }

                // Profiler tool: feed the spiral-of-death signal per frame.
                _host.ReportFixedStepAccumulator(_physicsAccumulator * 1000.0);
            });

            base.Update(gameTime);
        }

        protected override void Draw(GameTime gameTime)
        {
            _host.Render();
            base.Draw(gameTime);
        }

        private static ProjectManifest? LoadManifest(string? projectRoot)
        {
            if(string.IsNullOrWhiteSpace(projectRoot))
            {
                return null;
            }

            var manifestPath = ProjectLayout.GetManifestPath(projectRoot);
            if(!File.Exists(manifestPath))
            {
                Log.Warning(
                    $"[DesktopGL] No project manifest at '{manifestPath}'. Running without project scenes, databases, or target resolution.");
                return null;
            }

            try
            {
                return ProjectManifestSerializer.Load(manifestPath);
            }
            catch(Exception ex)
            {
                Log.Warning($"[DesktopGL] Could not read project manifest at '{manifestPath}': {ex.Message}");
                return null;
            }
        }

        private static string? ResolveProjectName(string? projectRoot, ProjectManifest? manifest)
        {
            if(manifest is not null && !string.IsNullOrWhiteSpace(manifest.ProjectName))
            {
                return manifest.ProjectName;
            }

            if(string.IsNullOrWhiteSpace(projectRoot))
            {
                return null;
            }

            return Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot)));
        }

        private void ConfigureContentRoot(string projectRoot, ProjectManifest? manifest)
        {
            // Derives from ProjectPaths so the runtime loads from exactly the
            // folder the content builder wrote (<contentRoot>/Bin/Content).
            var contentRoot = ProjectPaths.GetContentRuntimeRoot(projectRoot, manifest);

            if(Directory.Exists(contentRoot))
            {
                Content.RootDirectory = contentRoot;
                Log.Info($"[DesktopGL] Content root: {contentRoot}");
                return;
            }

            Log.Warning(
                $"[DesktopGL] Built content not found at '{contentRoot}'. Open this project in the editor once to build content; asset loads will fail.");
        }

        private void LoadGameplayAssembly()
        {
            var assemblyName = _options.GameplayAssemblyName;
            if(string.IsNullOrWhiteSpace(assemblyName))
            {
                Log.Info("[DesktopGL] No gameplay assembly configured; custom script types will not resolve.");
                return;
            }

            try
            {
                // Referencing the gameplay project copies the DLL next to this exe, but
                // assembly loading is lazy. Force the load before scene deserialization
                // so TypeResolver can see the project's components, managers, and systems.
                var assembly = Assembly.Load(new AssemblyName(assemblyName));
                TypeResolver.SetPreferredAssembly(assembly);
                Log.Info($"[DesktopGL] Gameplay assembly loaded: {assembly.GetName().Name} ({assembly.Location})");
            }
            catch(Exception ex)
            {
                Log.Warning(
                    $"[DesktopGL] Gameplay assembly '{assemblyName}' could not be loaded; custom script types will not resolve. {ex.Message}");
            }
        }

        private void LoadProjectScenes(ProjectManifest? manifest, string? projectRoot)
        {
            if(manifest is null || string.IsNullOrWhiteSpace(projectRoot))
            {
                _host.AttachScene(new GameScene(_context, session: _session));
                return;
            }

            try
            {
                var scenes = _host.LoadManifestScenes(manifest, projectRoot);
                Log.Info(
                    $"[DesktopGL] Loaded {scenes.Count} manifest scene(s): {string.Join(", ", scenes.Select(scene => scene.SceneName))}");
            }
            catch(Exception ex)
            {
                Log.Error($"[DesktopGL] Could not load manifest scenes: {ex.Message}");
                _host.AttachScene(new GameScene(_context, session: _session));
            }
        }
    }
}
