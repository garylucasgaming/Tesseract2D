using System;
using Engine.Core.Diagnostics;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Engine.Android
{
    /// <summary>
    /// KNI Android host. The <see cref="Activity1"/> activity owns the platform
    /// lifecycle; this Game owns the shared GameBootstrap frame loop, mirroring
    /// Engine.Desktop.Host's DesktopGame: extract the bundled MVP project, point
    /// the ContentManager at the desktop-layout content root, build the tracked
    /// content manager + frame renderer, and let GameBootstrap do Initialize →
    /// StartHost, then RunFrame/Render per frame.
    /// <para>
    /// The host reads the same three things the desktop host reads: the project
    /// manifest, <c>Content/Bin/Content</c>, and the gameplay assembly. It builds
    /// none of them.
    /// </para>
    /// </summary>
    public sealed class AndroidHostGame : Game
    {
        private const string LogPrefix = "[Android]";

        private readonly GraphicsDeviceManager _graphics;
        private GameBootstrap _bootstrap = null!;
        private SessionGlobals _session = null!;
        private GameHost _host = null!;

        public AndroidHostGame()
        {
            _graphics = new GraphicsDeviceManager(this);
            // Fullscreen in any orientation; the letterbox renderer fits the
            // manifest's authored resolution into whatever the device gives us.
            _graphics.IsFullScreen = true;
            _graphics.SupportedOrientations =
                DisplayOrientation.LandscapeLeft | DisplayOrientation.LandscapeRight | DisplayOrientation.Portrait;
            // Repointed to the extracted desktop layout by the bootstrap.
            Content.RootDirectory = "Content";
        }

        protected override void Initialize()
        {
            base.Initialize();

            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

            // MVP project delivery: extract the bundled test project (manifest +
            // Content/Bin/Content, desktop layout verbatim) once into app data.
            var projectRoot = AndroidProjectBundle.Instance.Extract();
            Log.Info($"{LogPrefix} Project root: {projectRoot}");

            // Platform-neutral sequencing lives in GameBootstrap (Engine.Core.Runtime).
            // GameplayAssemblyName: the static Engine.Gameplay reference rides in the
            // APK and Android can Assembly.Load app assemblies by name, so force the
            // load exactly like the desktop host does (TypeResolver prefers it).
            _bootstrap = GameBootstrap.Initialize(new GameBootstrapOptions
            {
                ProjectRoot = projectRoot,
                ScenePath = null,
                GameplayAssemblyName = "Engine.Gameplay",
                Input = new AndroidTouchInputSource { IsActiveProvider = () => IsActive },
                Content = Content,
                LogPrefix = LogPrefix
            });
            _session = _bootstrap.Session;

            // BF35 parity with the desktop host: the tracked manager shares the Game
            // content's service provider + root; the host owns it.
            var trackedContent = new TrackedContentManager(Content.ServiceProvider, Content.RootDirectory);
            var renderer = new KniAndroidFrameRenderer(GraphicsDevice, trackedContent);
            _host = _bootstrap.StartHost(renderer, trackedContent);

            // Same shutdown sequencing as the desktop host.
            Exiting += (_, _) =>
            {
                AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
                _host.Shutdown();
                _session.Dispose();
            };
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Log.Error($"{LogPrefix} Unhandled exception: {e.ExceptionObject}");
        }

        protected override void Update(GameTime gameTime)
        {
            if(GamePad.GetState(PlayerIndex.One).Buttons.Back == ButtonState.Pressed)
            {
                Exit();
            }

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
