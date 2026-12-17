using Engine.Core.Diagnostics;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System;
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
        private readonly DesktopLaunchOptions _options;
        private readonly GraphicsDeviceManager _graphics;
        private GameBootstrap _bootstrap = null!;
        private EngineContext _context = null!;
        private SessionGlobals _session = null!;
        private GameHost _host = null!;
        private DesktopLogFile? _logFile;
        private bool _f3WasDown;

        public DesktopGame(DesktopLaunchOptions? options = null)
        {
            _options = options ?? new DesktopLaunchOptions();
            _graphics = new GraphicsDeviceManager(this);
            // Same opt-out as the editor host (FrontendGame PreparingDeviceSettings):
            // MonoGame DesktopGL clears the back buffer on every mid-frame
            // SetRenderTarget(null) while the usage is DiscardContents (the
            // default) — the LightingSystem's composite unbind would erase the
            // drawn frame and composite over black. Hosts clear at frame start,
            // so nothing depends on the bind-time discard.
            _graphics.PreparingDeviceSettings += (_, args) =>
                args.GraphicsDeviceInformation.PresentationParameters.RenderTargetUsage =
                    RenderTargetUsage.PreserveContents;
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

            // Platform-neutral sequencing lives in GameBootstrap (Engine.Core.Runtime);
            // this host only owns window lifecycle, input, and renderer wiring.
            var bootstrap = GameBootstrap.Initialize(new GameBootstrapOptions
            {
                ProjectRoot = projectRoot,
                ScenePath = _options.ScenePath,
                GameplayAssemblyName = _options.GameplayAssemblyName,
                Input = new MonoGameInputSource { IsActiveProvider = () => IsActive },
                Content = Content,
                LogPrefix = "[DesktopGL]"
            });
            _bootstrap = bootstrap;
            _context = bootstrap.Context;
            _session = bootstrap.Session;

            // Size the runtime window to the project's authored resolution so the
            // game framing matches the editor letterbox. Manifest-less runs keep
            // MonoGame's default window size.
            if(bootstrap.Manifest?.Rendering is { } rendering &&
               rendering.TargetWidth > 0 && rendering.TargetHeight > 0)
            {
                _graphics.PreferredBackBufferWidth = rendering.TargetWidth;
                _graphics.PreferredBackBufferHeight = rendering.TargetHeight;
                _graphics.ApplyChanges();
            }

            Window.Title = string.IsNullOrWhiteSpace(bootstrap.ProjectName)
                ? "Tesseract2D"
                : $"{bootstrap.ProjectName} - Tesseract2D";

            Log.Info($"[DesktopGL] Project root: {projectRoot ?? "(none)"}");

            // BF35: the tracked manager records every runtime Load<T> (key,
            // type, instance, estimated bytes) and shares the Game content's
            // service provider + root, so the render passes see the same
            // device and asset cache — only tracking/eviction are new. The
            // host owns it; scene unload/switch paths sweep assets no active
            // scene references anymore.
            var trackedContent = new TrackedContentManager(Content.ServiceProvider, Content.RootDirectory);
            var renderer = new MonoGameFrameRenderer(GraphicsDevice, trackedContent);
            _host = bootstrap.StartHost(renderer, trackedContent);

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
            _bootstrap.RunFrame(deltaTime);

            base.Update(gameTime);
        }

        protected override void Draw(GameTime gameTime)
        {
            _host.Render();
            base.Draw(gameTime);
        }
    }
}

