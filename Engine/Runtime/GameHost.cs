using Engine.Core.ECS;
using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Host-level response to an assembly swap. Live component instances are
    /// not rehydrated; the host requires a scene reload instead.
    /// </summary>
    public enum HotReloadState
    {
        UpToDate,
        ReloadRequired
    }

    public sealed class HotReloadStateChangedEventArgs : EventArgs
    {
        public HotReloadStateChangedEventArgs(HotReloadState state)
        {
            State = state;
        }

        public HotReloadState State { get; }
    }

    /// <summary>
    /// Shared, host-owned frame loop. DesktopGL, headless tests, and the editor
    /// delegate the common update/render sequence to this type instead of each
    /// reimplementing manager and system lifecycle calls.
    /// </summary>
    public sealed class GameHost
    {
        private const string AttachedSceneName = "Attached";

        private bool _initialized;
        private bool _shutdown;

        private sealed record ManifestSceneEntry(string Name, string RelativePath, string FullPath);

        public GameHost(
            IEngineContext? context = null,
            SessionGlobals? session = null,
            IFrameRenderer? renderer = null,
            SceneManager? sceneManager = null)
        {
            Context = context ?? session?.Context ?? EngineContext.Current;
            Session = session ?? new SessionGlobals(Context);
            Renderer = renderer ?? new NullFrameRenderer();
            Scenes = sceneManager ?? new SceneManager(Context, Session);
        }

        public IEngineContext Context { get; }
        public SessionGlobals Session { get; }
        public IFrameRenderer Renderer { get; }
        public SceneManager Scenes { get; }
        public GameSpace Space { get; } = new();

        /// <summary>
        /// Primary active scene: the lowest load order among active scenes.
        /// Retained for frozen single-scene callers.
        /// </summary>
        public GameScene? Scene => Scenes.PrimaryActiveScene;

        public HotReloadState HotReloadState { get; private set; } = HotReloadState.UpToDate;

        public event EventHandler<HotReloadStateChangedEventArgs>? HotReloadStateChanged;

        public void Initialize()
        {
            if(_initialized)
                return;

            Renderer.Initialize(Session);
            _initialized = true;
            _shutdown = false;
        }

        /// <summary>
        /// Compatibility overload: replaces the scene set with one loaded scene.
        /// </summary>
        public GameScene LoadScene(string absoluteFilePath, DatabaseManager? database = null)
        {
            Initialize();
            Scenes.Clear();

            var name = Path.GetFileNameWithoutExtension(absoluteFilePath);
            var scene = LoadScene(name, absoluteFilePath, database, 0);
            ActivateScene(name);
            return scene;
        }

        /// <summary>
        /// Loads and registers a scene without activating it. Disk loading stays
        /// with the host so the scene registry never depends on file I/O.
        /// </summary>
        public GameScene LoadScene(
            string name,
            string absoluteFilePath,
            DatabaseManager? database = null,
            int loadOrder = 0)
        {
            Initialize();

            if(Scenes.IsRegistered(name))
                throw new InvalidOperationException($"[GameHost] Scene '{name}' is already registered.");

            var scene = SceneSerializer.LoadScene(
                absoluteFilePath,
                context: Context,
                database: database,
                session: Session);

            Scenes.Register(name, scene, loadOrder);
            Scenes.SetSourcePath(name, absoluteFilePath);
            Scenes.SetDatabase(name, database);
            SetHotReloadState(HotReloadState.UpToDate);
            RefreshPrimaryScene();
            return scene;
        }

        /// <summary>
        /// Replaces the scene set with the scenes declared by a project manifest.
        /// Registered scenes keep manifest order; only the startup scene is
        /// activated. Legacy manifests with no scene list fall back to the last
        /// used scene and then <c>Main.scene</c> under the configured scenes root.
        /// </summary>
        public IReadOnlyList<GameScene> LoadManifestScenes(
            ProjectManifest? manifest = null,
            string? projectRoot = null)
        {
            Initialize();

            var root = string.IsNullOrWhiteSpace(projectRoot)
                ? Context.CurrentProjectRoot
                : projectRoot;

            if(string.IsNullOrWhiteSpace(root))
                throw new InvalidOperationException(
                    "[GameHost] A project root is required to load manifest scenes.");

            manifest ??= ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
            manifest.Normalize();

            Context.CurrentProjectRoot = root;
            Context.CurrentProjectManifest = manifest;
            if(string.IsNullOrWhiteSpace(Context.CurrentProjectName))
            {
                Context.CurrentProjectName = Path.GetFileName(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
            }

            var entries = BuildManifestSceneEntries(manifest, root);
            foreach(var entry in entries)
            {
                if(!File.Exists(entry.FullPath))
                    throw new FileNotFoundException(
                        $"[GameHost] Manifest scene '{entry.RelativePath}' was not found.",
                        entry.FullPath);
            }

            // Validate startup selection before replacing the current scene set.
            _ = ResolveManifestStartupName(manifest, entries);

            Scenes.Clear();
            var loaded = new List<GameScene>();
            try
            {
                for(var index = 0; index < entries.Count; index++)
                {
                    var entry = entries[index];
                    loaded.Add(LoadScene(entry.Name, entry.FullPath, loadOrder: index));
                }

                ActivateManifestStartupScene(manifest, entries);
            }
            catch
            {
                Scenes.Clear();
                RefreshPrimaryScene();
                throw;
            }

            SetHotReloadState(HotReloadState.UpToDate);
            RefreshPrimaryScene();
            return loaded;
        }

        public void RegisterScene(string name, GameScene scene, int loadOrder = 0)
        {
            Initialize();
            Scenes.Register(name, scene, loadOrder);
            RefreshPrimaryScene();
        }

        public void ActivateScene(string name)
        {
            Initialize();
            Scenes.Activate(name);
            RefreshPrimaryScene();
            SetHotReloadState(HotReloadState.UpToDate);
        }

        public void DeactivateScene(string name)
        {
            Initialize();
            Scenes.Deactivate(name);
            RefreshPrimaryScene();
        }

        public void UnloadScene(string name)
        {
            Initialize();
            Scenes.Unload(name);
            RefreshPrimaryScene();
        }

        public void ClearScenes()
        {
            Initialize();
            Scenes.Clear();
            RefreshPrimaryScene();
        }

        /// <summary>
        /// Compatibility overload: replaces the scene set with one attached scene
        /// that has no source path and therefore cannot be reloaded.
        /// </summary>
        public void AttachScene(GameScene scene)
        {
            Initialize();
            Scenes.Clear();

            if(scene == null)
                throw new ArgumentNullException(nameof(scene));

            Scenes.Register(AttachedSceneName, scene, 0);
            Scenes.Activate(AttachedSceneName);
            RefreshPrimaryScene();
            SetHotReloadState(HotReloadState.UpToDate);
        }

        /// <summary>
        /// Records an assembly swap. Components already present in the scene are
        /// not rehydrated, so consumers must run <c>scene.reload</c>.
        /// </summary>
        public void NotifyAssemblyReloaded()
        {
            SetHotReloadState(HotReloadState.ReloadRequired);
        }

        /// <summary>
        /// Host command path for editor/UI callers. Unknown commands are ignored.
        /// </summary>
        public bool TryExecuteCommand(string command)
        {
            if(!string.Equals(command, "scene.reload", StringComparison.OrdinalIgnoreCase))
                return false;

            var name = Scenes.PrimaryActiveSceneName;
            if(name == null || string.IsNullOrWhiteSpace(Scenes.GetSourcePath(name)))
                return false;

            ReloadScene();
            return true;
        }

        public GameScene ReloadScene()
        {
            var name = Scenes.PrimaryActiveSceneName;
            var sourcePath = name == null ? null : Scenes.GetSourcePath(name);

            if(name == null || string.IsNullOrWhiteSpace(sourcePath))
            {
                throw new InvalidOperationException(
                    "[GameHost] Cannot reload a scene that was attached without a file path.");
            }

            var database = Scenes.GetDatabase(name);
            var loadOrder = Scenes.GetLoadOrder(name);
            Scenes.Unload(name);

            var scene = LoadScene(name, sourcePath, database, loadOrder);
            ActivateScene(name);
            return scene;
        }

        /// <summary>
        /// Runs one variable-step frame. <paramref name="beforeSceneUpdate"/> is
        /// the host-specific slot between input/manager updates and the engine's
        /// system update (the editor uses it for gizmo and fixed-tick work).
        /// Hosts that already captured input for the frame pass
        /// <paramref name="captureInput"/> false so no device is read twice.
        /// </summary>
        public void Update(float deltaTime, Action? beforeSceneUpdate = null, bool captureInput = true)
        {
            Initialize();
            if(captureInput)
                Session.UpdateInput();

            var activeScenes = Scenes.GetActiveScenes();
            if(activeScenes.Count == 0)
                return;

            foreach(var scene in activeScenes)
            {
                Scenes.InitializeSceneManagers(scene);
                Scenes.UpdateSceneManagers(scene, deltaTime);
            }

            beforeSceneUpdate?.Invoke();

            foreach(var scene in activeScenes)
                scene.Update(deltaTime, Context.PlayState);
        }

        public void TickUpdate(float fixedDeltaTime)
        {
            foreach(var scene in Scenes.GetActiveScenes())
                scene.TickUpdate(fixedDeltaTime, Context.PlayState);
        }

        public void Render()
        {
            foreach(var scene in Scenes.GetActiveScenes())
                Renderer.Render(scene, Session);
        }

        public void RunFrames(int frameCount, float deltaTime, float fixedDeltaTime = 1f / 60f)
        {
            Initialize();

            for(var frame = 0; frame < frameCount; frame++)
            {
                Update(deltaTime);
                TickUpdate(fixedDeltaTime);
                Render();
            }
        }

        public void Shutdown()
        {
            if(_shutdown)
                return;

            Scenes.ShutdownAllSceneManagers();
            Renderer.Shutdown();
            _initialized = false;
            _shutdown = true;
        }

        private static List<ManifestSceneEntry> BuildManifestSceneEntries(
            ProjectManifest manifest,
            string projectRoot)
        {
            var registered = manifest.RegisteredScenes
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => CreateManifestSceneEntry(projectRoot, manifest, path))
                .ToList();

            if(registered.Count > 0)
                return registered;

            var entries = new List<ManifestSceneEntry>();
            foreach(var candidate in LegacySceneCandidates(manifest))
            {
                var fullPath = ProjectLayout.ResolveScenePath(projectRoot, manifest, candidate);
                if(!File.Exists(fullPath))
                    continue;

                entries.Add(new ManifestSceneEntry(
                    SceneNameFromPath(candidate),
                    candidate,
                    fullPath));
                break;
            }

            return entries;
        }

        private static ManifestSceneEntry CreateManifestSceneEntry(
            string projectRoot,
            ProjectManifest manifest,
            string relativePath)
        {
            var fullPath = ProjectLayout.ResolveScenePath(projectRoot, manifest, relativePath);
            return new ManifestSceneEntry(SceneNameFromPath(relativePath), relativePath, fullPath);
        }

        private static IEnumerable<string> LegacySceneCandidates(ProjectManifest manifest)
        {
            var lastUsed = (manifest.LastUsedScene ?? string.Empty).Replace('\\', '/').Trim();
            if(!string.IsNullOrWhiteSpace(lastUsed))
            {
                if(!lastUsed.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
                    lastUsed += ".scene";

                yield return lastUsed;
            }

            yield return "Content/Assets/Scenes/Main.scene";
        }

        private static string SceneNameFromPath(string path)
        {
            var normalized = path.Replace('\\', '/').Trim();
            return Path.GetFileNameWithoutExtension(normalized);
        }

        private void ActivateManifestStartupScene(
            ProjectManifest manifest,
            IReadOnlyList<ManifestSceneEntry> entries)
        {
            var startupName = ResolveManifestStartupName(manifest, entries);
            if(startupName != null)
                Scenes.Activate(startupName);
        }

        private static string? ResolveManifestStartupName(
            ProjectManifest manifest,
            IReadOnlyList<ManifestSceneEntry> entries)
        {
            if(entries.Count == 0)
                return null;

            var startup = manifest.StartupScene;
            if(string.IsNullOrWhiteSpace(startup))
                return entries[0].Name;

            var startupKey = NormalizeSceneKey(startup);
            var startupFileName = NormalizeSceneKey(Path.GetFileNameWithoutExtension(startup.Replace('\\', '/')));

            var match = entries.FirstOrDefault(entry =>
                string.Equals(entry.Name, startupKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeSceneKey(entry.RelativePath), startupKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeSceneKey(entry.FullPath), startupKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeSceneKey(entry.Name), startupFileName, StringComparison.OrdinalIgnoreCase));

            if(match == null)
                throw new InvalidOperationException(
                    $"[GameHost] Startup scene '{manifest.StartupScene}' is not registered by the project manifest.");

            return match.Name;
        }

        private static string NormalizeSceneKey(string value)
        {
            return value.Replace('\\', '/').Trim().TrimStart('/');
        }

        private void RefreshPrimaryScene()
        {
            Context.ActiveScene = Scenes.PrimaryActiveScene;
            Space.ActiveScene = Scenes.PrimaryActiveScene;
        }

        private void SetHotReloadState(HotReloadState state)
        {
            if(HotReloadState == state)
                return;

            HotReloadState = state;
            HotReloadStateChanged?.Invoke(this, new HotReloadStateChangedEventArgs(state));
        }
    }
}
