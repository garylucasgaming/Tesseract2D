using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Engine.Core.ECS;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework.Content;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Launch parameters for the shared <see cref="GameBootstrap"/>. Platform hosts
    /// (DesktopGL, KNI Android, KNI Web) fill these from their own entry points —
    /// command-line parsing, environment discovery, and asset extraction stay
    /// host-side.
    /// </summary>
    public sealed class GameBootstrapOptions
    {
        /// <summary>Absolute project root, or null for a manifest-less run.</summary>
        public string? ProjectRoot { get; set; }

        /// <summary>Absolute scene file path that overrides the manifest scene set.</summary>
        public string? ScenePath { get; set; }

        /// <summary>
        /// Gameplay assembly to force-load before scene deserialization so custom
        /// script types resolve. Null (or a static project reference) skips the load.
        /// </summary>
        public string? GameplayAssemblyName { get; set; }

        /// <summary>Platform input source wrapped into the session globals.</summary>
        public IInputSource? Input { get; set; }

        /// <summary>
        /// Content manager whose root is repointed at the project's built content
        /// and whose service provider backs <see cref="TrackedContentManager"/>.
        /// Optional: manifest-less hosts without a ContentManager may omit it.
        /// </summary>
        public ContentManager? Content { get; set; }

        /// <summary>Fixed physics tick length in seconds.</summary>
        public float TargetTickTime { get; set; } = 1f / 60f;

        /// <summary>
        /// Log line prefix so each host keeps its own diagnostics identity
        /// (e.g. "[DesktopGL]", "[Android]").
        /// </summary>
        public string LogPrefix { get; set; } = "[Engine]";
    }

    /// <summary>
    /// Platform-neutral host bootstrap: the sequencing every standalone host
    /// repeats — project context, manifest load, content root, gameplay assembly
    /// registration, scene load, play state, and the fixed-step frame loop.
    /// <para>
    /// Window/input/renderer creation stays host-side: the host builds its
    /// <see cref="IFrameRenderer"/> (and the <see cref="TrackedContentManager"/> it
    /// shares) and hands both to <see cref="StartHost"/>. Call
    /// <see cref="Initialize"/> first, apply any platform presentation settings that
    /// depend on the manifest (window size, title), then <see cref="StartHost"/>.
    /// </para>
    /// </summary>
    public sealed class GameBootstrap
    {
        private readonly GameBootstrapOptions _options;
        private readonly float _targetTickTime;
        private float _physicsAccumulator;

        private GameHost? _host;

        public EngineContext Context { get; }
        public SessionGlobals Session { get; }
        public ProjectManifest? Manifest { get; }
        public string? ProjectName { get; }
        public string? ContentRoot { get; }

        /// <summary>The host created by <see cref="StartHost"/>; null before that.</summary>
        public GameHost Host => _host ?? throw new InvalidOperationException(
            $"{nameof(StartHost)} must be called before the host is used.");

        public bool HasHost => _host is not null;

        private GameBootstrap(GameBootstrapOptions options)
        {
            _options = options;
            _targetTickTime = options.TargetTickTime;

            var projectRoot = options.ProjectRoot;

            Context = new EngineContext
            {
                CurrentProjectRoot = string.IsNullOrWhiteSpace(projectRoot) ? null : projectRoot
            };
            // Ambient engine consumers (AssetManager, Spritesheet fallbacks) read the
            // static current context; this process is the current project.
            EngineContext.Current = Context;

            Manifest = LoadManifest(projectRoot, options.LogPrefix);
            Context.CurrentProjectManifest = Manifest;
            ProjectName = ResolveProjectName(projectRoot, Manifest);
            Context.CurrentProjectName = ProjectName;

            Session = new SessionGlobals(Context, options.Input);
            Globals.Current = Session;

            ContentRoot = null;
            if(!string.IsNullOrWhiteSpace(projectRoot) && options.Content is not null)
            {
                ContentRoot = ConfigureContentRoot(projectRoot, Manifest, options.Content);
            }

            LoadGameplayAssembly(options.GameplayAssemblyName);
        }

        /// <summary>
        /// Phase A: build the project context, manifest, session globals, content
        /// root, and gameplay assembly registration. Presentation-dependent work
        /// (window sizing/title) happens between this and <see cref="StartHost"/>.
        /// </summary>
        public static GameBootstrap Initialize(GameBootstrapOptions options)
            => new(options);

        /// <summary>
        /// Phase B: create the <see cref="GameHost"/> over the platform renderer,
        /// load the scene set (explicit override, else manifest scenes, else an
        /// empty scene), enable play state, and prime one render pass so systems
        /// that grab the ContentManager during a render pass are wired.
        /// </summary>
        /// <param name="renderer">Platform frame renderer built by the host.</param>
        /// <param name="trackedContent">
        /// Tracked content manager shared with the renderer; the host owns it.
        /// Null only when the host has no content manager at all.
        /// </param>
        public GameHost StartHost(IFrameRenderer renderer, TrackedContentManager? trackedContent)
        {
            _host = new GameHost(Context, Session, renderer);
            if(trackedContent is not null)
            {
                _host.TrackedContent = trackedContent;
            }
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
                        $"{_options.LogPrefix} Scene override '{scenePath}' does not exist; falling back to the manifest scene set.");
                }

                LoadProjectScenes(Manifest, _options.ProjectRoot);
            }

            Context.PlayState = true;

            // SystemsManager wires the ContentManager into audio and animation during a
            // render pass. Play state is already on here, so prime one frame before the
            // loop's first Update or a play-on-start audio component would load against
            // a bank that has no ContentManager yet.
            _host.Render();

            return _host;
        }

        /// <summary>
        /// Platform-neutral frame update: scene update with the fixed-step physics
        /// accumulator inside <paramref name="deltaTime"/>, plus the profiler
        /// spiral-of-death signal per frame.
        /// </summary>
        public void RunFrame(float deltaTime)
        {
            Host.Update(deltaTime, () =>
            {
                _physicsAccumulator += deltaTime;
                while(_physicsAccumulator >= _targetTickTime)
                {
                    Host.TickUpdate(_targetTickTime);
                    _physicsAccumulator -= _targetTickTime;
                }

                // Profiler tool: feed the spiral-of-death signal per frame.
                Host.ReportFixedStepAccumulator(_physicsAccumulator * 1000.0);
            });
        }

        private static ProjectManifest? LoadManifest(string? projectRoot, string logPrefix)
        {
            if(string.IsNullOrWhiteSpace(projectRoot))
            {
                return null;
            }

            var manifestPath = ProjectLayout.GetManifestPath(projectRoot);
            if(!File.Exists(manifestPath))
            {
                Log.Warning(
                    $"{logPrefix} No project manifest at '{manifestPath}'. Running without project scenes, databases, or target resolution.");
                return null;
            }

            try
            {
                return ProjectManifestSerializer.Load(manifestPath);
            }
            catch(Exception ex)
            {
                Log.Warning($"{logPrefix} Could not read project manifest at '{manifestPath}': {ex.Message}");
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

        private string? ConfigureContentRoot(string projectRoot, ProjectManifest? manifest, ContentManager content)
        {
            // Derives from ProjectPaths so the runtime loads from exactly the
            // folder the content builder wrote (<contentRoot>/Bin/Content).
            var contentRoot = ProjectPaths.GetContentRuntimeRoot(projectRoot, manifest);

            if(Directory.Exists(contentRoot))
            {
                content.RootDirectory = contentRoot;
                Log.Info($"{_options.LogPrefix} Content root: {contentRoot}");
                return contentRoot;
            }

            Log.Warning(
                $"{_options.LogPrefix} Built content not found at '{contentRoot}'. Open this project in the editor once to build content; asset loads will fail.");
            return null;
        }

        private void LoadGameplayAssembly(string? assemblyName)
        {
            string? projectRoot = _options.ProjectRoot;
            if(string.IsNullOrWhiteSpace(assemblyName))
            {
                Log.Info($"{_options.LogPrefix} No gameplay assembly configured; custom script types will not resolve.");
                return;
            }

            try
            {
                // Referencing the gameplay project copies the DLL next to this exe, but
                // assembly loading is lazy. Force the load before scene deserialization
                // so TypeResolver can see the project's components, managers, and systems.
                var assembly = Assembly.Load(new AssemblyName(assemblyName));
                TypeResolver.SetPreferredAssembly(assembly);
                // Also pin the assembly to this project root: a host process can
                // load several projects' files (and their gameplay assemblies),
                // and file-based serialization must resolve same-named types
                // against the file's own project (see TypeResolver context docs).
                if(!string.IsNullOrWhiteSpace(projectRoot))
                    TypeResolver.RegisterContextAssembly(projectRoot, assembly);
                Log.Info($"{_options.LogPrefix} Gameplay assembly loaded: {assembly.GetName().Name} ({assembly.Location})");
            }
            catch(Exception ex)
            {
                // Error, not warning: the package boots and scenes load, but every
                // user script component is skipped at import ("Skipped component"
                // warnings) and the scene then saves without them — a silent data
                // loss must be visible in the game log, not buried at warning level.
                Log.Error(
                    $"{_options.LogPrefix} Gameplay assembly '{assemblyName}' could not be loaded; custom script types will not resolve and script components will be dropped from scenes. {ex.Message}");
            }
        }

        private void LoadProjectScenes(ProjectManifest? manifest, string? projectRoot)
        {
            if(manifest is null || string.IsNullOrWhiteSpace(projectRoot))
            {
                _host!.AttachScene(new GameScene(Context, session: Session));
                return;
            }

            try
            {
                var scenes = _host!.LoadManifestScenes(manifest, projectRoot);
                Log.Info(
                    $"{_options.LogPrefix} Loaded {scenes.Count} manifest scene(s): {string.Join(", ", scenes.Select(scene => scene.SceneName))}");
            }
            catch(Exception ex)
            {
                Log.Error($"{_options.LogPrefix} Could not load manifest scenes: {ex.Message}");
                _host!.AttachScene(new GameScene(Context, session: Session));
            }
        }
    }
}
