using Engine.Core.Diagnostics;
using Engine.Core.ECS;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.Diagnostics;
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

        // Frame statistics recording (Profiler debug tool, opt-in). One pending
        // sample per frame: Update starts it (and the frame's update span),
        // TickUpdate extends the fixed-step count, Render flushes it into
        // FrameRecorder.Frames. Ticks scheduled inside Update's
        // beforeSceneUpdate callback are covered by the update span; only
        // standalone TickUpdate calls add their own tick span.
        private FrameSample _pendingFrameSample;
        private double _pendingUpdateMs;
        private double _pendingTickMs;
        private bool _insideUpdate;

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
            Runtime = new GameRuntime();
            Session.GlobalState = Runtime.GlobalState;
            // The host owns its session: wire the back-reference so gameplay
            // code can reach GameHost through SessionGlobals.Host (e.g. for
            // NetworkSession.Host/Connect, which require the host instance).
            Session.Host = this;
        }

        public IEngineContext Context { get; }
        public SessionGlobals Session { get; }
        public IFrameRenderer Renderer { get; }
        public SceneManager Scenes { get; }
        public GameSpace Space { get; } = new();

        /// <summary>
        /// BF35: the host's tracked content manager. The desktop host installs
        /// one wrapping the game's <c>Content</c> manager (same service provider
        /// and content root) so runtime <c>Load&lt;T&gt;</c> calls are recorded
        /// and scene boundaries can sweep unreferenced assets. Null on hosts
        /// without one (headless tests, editor renderers) — every sweep is a
        /// no-op then.
        /// </summary>
        public TrackedContentManager? TrackedContent { get; set; }

        /// <summary>
        /// Host-owned game-wide runtime (BF33): global managers and the global
        /// state store. Created with the host and driven next to the scene
        /// updates, so it survives every scene transition by construction.
        /// </summary>
        public GameRuntime Runtime { get; }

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
            SweepUnreferencedAssets("scene.switch");

            var name = Path.GetFileNameWithoutExtension(absoluteFilePath);
            var scene = LoadScene(name, absoluteFilePath, database, 0);
            ActivateScene(name);
            return scene;
        }

        /// <summary>
        /// Lenient scene open that also reports any recovery it performed. The
        /// reports (scene file, sibling map files, scene-loaded databases) carry
        /// each file's ORIGINAL bytes so the editor can back them up before a
        /// later save overwrites them. Null when nothing was recovered.
        /// </summary>
        public GameScene LoadScene(string absoluteFilePath, DatabaseManager? database, out List<LoadRecoveryReport>? recoveries)
        {
            Initialize();
            Scenes.Clear();
            SweepUnreferencedAssets("scene.switch");

            var name = Path.GetFileNameWithoutExtension(absoluteFilePath);
            var scene = LoadScene(name, absoluteFilePath, database, 0, out recoveries);
            ActivateScene(name);
            return scene;
        }

        /// <summary>
        /// Lenient load that also reports any recovery it performed (see the
        /// one-file overload). Null <paramref name="recoveries"/> when nothing
        /// was recovered.
        /// </summary>
        public GameScene LoadScene(
            string name,
            string absoluteFilePath,
            DatabaseManager? database,
            int loadOrder,
            out List<LoadRecoveryReport>? recoveries)
        {
            Initialize();

            if(Scenes.IsRegistered(name))
                throw new InvalidOperationException($"[GameHost] Scene '{name}' is already registered.");

            var scene = SceneSerializer.LoadScene(
                absoluteFilePath,
                strict: false,
                context: Context,
                database: database,
                session: Session,
                out recoveries);

            Scenes.Register(name, scene, loadOrder);
            Scenes.SetSourcePath(name, absoluteFilePath);
            Scenes.SetDatabase(name, database);
            SetHotReloadState(HotReloadState.UpToDate);
            RefreshPrimaryScene();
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
            SweepUnreferencedAssets("scene.switch");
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

        /// <summary>
        /// Switches play to another scene from the project manifest or scene
        /// registry. The target is loaded fresh from disk (so collected coins,
        /// win flags and physics state reset), all previously active scenes are
        /// deactivated first, and the target becomes the primary active scene.
        /// Returns false and logs instead of throwing when the scene cannot be
        /// resolved or loaded, so a gameplay script request never kills a frame.
        /// </summary>
        public bool TrySwitchScene(string sceneName)
        {
            Initialize();

            var requested = sceneName?.Trim();
            if(string.IsNullOrWhiteSpace(requested))
                return false;

            var manifest = Context.CurrentProjectManifest;
            var projectRoot = Context.CurrentProjectRoot;
            if(manifest == null && !string.IsNullOrWhiteSpace(projectRoot))
            {
                var manifestPath = ProjectLayout.GetManifestPath(projectRoot);
                if(File.Exists(manifestPath))
                {
                    try
                    {
                        manifest = ProjectManifestSerializer.Load(manifestPath);
                        Context.CurrentProjectManifest = manifest;
                    }
                    catch
                    {
                        manifest = null;
                    }
                }
            }

            string? targetName = null;
            string? targetPath = null;

            if(manifest != null && !string.IsNullOrWhiteSpace(projectRoot))
            {
                var requestedKey = NormalizeSceneKey(requested);
                var requestedStem = NormalizeSceneKey(Path.GetFileNameWithoutExtension(requested.Replace('\\', '/')));
                foreach(var entry in BuildManifestSceneEntries(manifest, projectRoot))
                {
                    var entryStem = NormalizeSceneKey(Path.GetFileNameWithoutExtension(entry.RelativePath));
                    if(string.Equals(entry.Name, requestedKey, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(NormalizeSceneKey(entry.RelativePath), requestedKey, StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(entryStem, requestedStem, StringComparison.OrdinalIgnoreCase))
                    {
                        targetName = entry.Name;
                        targetPath = entry.FullPath;
                        break;
                    }
                }
            }

            if(targetPath == null && Scenes.IsRegistered(requested))
            {
                targetName = Scenes.FindRegisteredName(requested);
                targetPath = targetName == null ? null : Scenes.GetSourcePath(targetName);
            }

            if(targetPath == null && !string.IsNullOrWhiteSpace(projectRoot))
            {
                var candidate = Path.Combine(Context.ScenesPath, requested + ".scene");
                if(File.Exists(candidate))
                {
                    targetName = Path.GetFileNameWithoutExtension(candidate);
                    targetPath = candidate;
                }
            }

            if(string.IsNullOrWhiteSpace(targetName) || string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath))
            {
                Log.Warning(
                    $"[GameHost] Cannot switch scene: '{requested}' is not a registered or manifest scene.",
                    source: "GameHost",
                    category: "Scene");
                return false;
            }

            var loadOrder = Scenes.IsRegistered(targetName)
                ? Scenes.GetLoadOrder(targetName)
                : Scenes.GetNextLoadOrder();
            var database = Scenes.IsRegistered(targetName)
                ? Scenes.GetDatabase(targetName)
                : null;

            Scenes.DeactivateAll();
            if(Scenes.IsRegistered(targetName))
                Scenes.Unload(targetName);
            SweepUnreferencedAssets("scene.switch");

            try
            {
                LoadScene(targetName, targetPath, database, loadOrder);
                ActivateScene(targetName);
                Log.Info(
                    $"[GameHost] Switched scene to '{targetName}'.",
                    source: "GameHost",
                    category: "Scene");
                return true;
            }
            catch(Exception exception)
            {
                Log.Error(
                    $"[GameHost] Failed to switch scene to '{requested}': {exception.Message}",
                    source: "GameHost",
                    category: "Scene");
                return false;
            }
        }

        public void DeactivateScene(string name)
        {
            Initialize();
            Scenes.Deactivate(name);
            RefreshPrimaryScene();
            SweepUnreferencedAssets("scene.deactivate");
        }

        public void UnloadScene(string name)
        {
            Initialize();
            Scenes.Unload(name);
            RefreshPrimaryScene();
            SweepUnreferencedAssets("scene.unload");
        }

        public void ClearScenes()
        {
            Initialize();
            Scenes.Clear();
            RefreshPrimaryScene();
            SweepUnreferencedAssets("scene.clear");
        }

        /// <summary>
        /// BF35 scene-boundary sweep: mark = every ACTIVE scene's asset keys
        /// (audio banks included — live clips stay pinned) plus engine-level
        /// pins; sweep the rest in the tracked ContentManager (dispose + evict);
        /// then drop dangling cached instances in registered-but-inactive scenes
        /// so a later re-activation reloads instead of serving disposed
        /// GPU/audio instances. Never sweeps mid-scene: only scene
        /// unload/switch paths call this.
        /// </summary>
        private void SweepUnreferencedAssets(string reason)
        {
            // Diagnostic bisect switch: with TESSERACT2D_ASSET_SWEEP=0 the
            // whole BF35 pass is skipped — the tracker keeps recording, but
            // nothing is swept/evicted and the inactive-scene
            // ReleaseAssetCaches pass below never runs.
            if (!DiagnosticSwitches.AssetSweep)
            {
                LogAssetSweepDisabledOnce();
                return;
            }

            var tracker = TrackedContent;
            if (tracker is null || !tracker.HasTrackedAssets)
                return;

            var activeScenes = Scenes.GetActiveScenes();
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var scene in activeScenes)
                scene.CollectAssetKeys(keep);

            tracker.SweepUnreferenced(keep, reason);

            var activeSet = new HashSet<GameScene>(activeScenes);
            foreach (var scene in Scenes.GetRegisteredScenes())
            {
                if (activeSet.Contains(scene))
                    continue;

                scene.ReleaseAssetCaches();
            }
        }

        // Diagnostic: logged once per session at the first skipped sweep so a
        // bisect run is self-documenting without spamming every scene boundary.
        private static bool _assetSweepDisabledLogged;

        private static void LogAssetSweepDisabledOnce()
        {
            if (_assetSweepDisabledLogged)
                return;

            _assetSweepDisabledLogged = true;
            Log.Info(
                "[Assets] sweep disabled (TESSERACT2D_ASSET_SWEEP=0); the tracker keeps recording, but nothing is swept or evicted at scene boundaries.",
                source: "GameHost",
                category: "assets");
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
            // Profiler/overlay tools (opt-in): one scope for the whole
            // variable-step pass plus a pending frame sample that Render
            // flushes. Begin/End stay balanced on both exits below. The
            // frame-sample recording also runs while the DebugOverlay tool is
            // on (its frame-time graph reads the shared ring); Profiler.Begin
            // no-ops on its own gate when only the overlay is enabled.
            var recording = Profiler.Enabled || DebugTools.IsEnabled(DebugTool.DebugOverlay);
            long updateStart = 0;
            if(recording)
            {
                _pendingFrameSample = new FrameSample { DeltaSeconds = deltaTime };
                _pendingTickMs = 0.0;
                _insideUpdate = true;
                updateStart = Stopwatch.GetTimestamp();
                Profiler.Begin("GameHost.Update");
            }

            Initialize();
            if(captureInput)
                Session.UpdateInput();

            // The update bucket now includes the game-wide (non-scene) global
            // manager tick below, so profiles account for global managers too.
            bool profiling = FrameProfiler.Enabled;
            if(profiling)
                FrameProfiler.BeginUpdate();

            // Game-wide (non-scene) managers tick before the scene updates and
            // keep ticking across scene transitions (and with zero scenes
            // active), because they are not scene-bound (BF33).
            Runtime.Update(deltaTime);

            var activeScenes = Scenes.GetActiveScenes();
            if(activeScenes.Count == 0)
            {
                // The window opened above must still close (zero scenes,
                // zero entities) or the bucket stopwatch never stops.
                if(profiling)
                    FrameProfiler.EndUpdate(0, 0);

                if(recording)
                {
                    Profiler.End();
                    _pendingUpdateMs = ElapsedMs(updateStart);
                    _insideUpdate = false;
                }

                return;
            }

            foreach(var scene in activeScenes)
            {
                Scenes.InitializeSceneManagers(scene);
                Scenes.UpdateSceneManagers(scene, deltaTime);
            }

            beforeSceneUpdate?.Invoke();

            foreach(var scene in activeScenes)
                scene.Update(deltaTime, Context.PlayState);

            ProcessSceneChangeRequests(activeScenes);

            if(profiling)
            {
                var entityCount = 0;
                foreach(var scene in activeScenes)
                    entityCount += scene.Entities?.EntityCount ?? 0;
                FrameProfiler.EndUpdate(activeScenes.Count, entityCount);
            }

            if(recording)
            {
                Profiler.End();
                _pendingUpdateMs = ElapsedMs(updateStart);
                _insideUpdate = false;
            }
        }

        public void TickUpdate(float fixedDeltaTime)
        {
            bool profiling = FrameProfiler.Enabled;
            if(profiling)
                FrameProfiler.BeginTick();

            // Profiler tool: standalone tick passes time their own span; ticks
            // scheduled inside Update's beforeSceneUpdate callback are already
            // covered by the update span (no double counting). The frame-sample
            // recording also runs for the DebugOverlay tool (see Update).
            var recording = Profiler.Enabled || DebugTools.IsEnabled(DebugTool.DebugOverlay);
            long tickStart = 0;
            if(recording)
            {
                tickStart = Stopwatch.GetTimestamp();
                Profiler.Begin("GameHost.TickUpdate");
            }

            foreach(var scene in Scenes.GetActiveScenes())
                scene.TickUpdate(fixedDeltaTime, Context.PlayState);

            if(recording)
            {
                Profiler.End();
                if(!_insideUpdate)
                    _pendingTickMs += ElapsedMs(tickStart);

                _pendingFrameSample.FixedStepsRun++;
            }

            if(profiling)
                FrameProfiler.EndTick();
        }

        public void Render()
        {
            bool profiling = FrameProfiler.Enabled;
            if(profiling)
                FrameProfiler.BeginDraw();

            // Profiler/overlay tools: one scope for the draw pass; the scope
            // closes by flushing the pending frame sample into
            // FrameRecorder.Frames. The DebugOverlay tool needs those samples
            // too (its frame-time graph), so the gate covers either tool.
            var recording = Profiler.Enabled || DebugTools.IsEnabled(DebugTool.DebugOverlay);
            long drawStart = 0;
            if(recording)
            {
                drawStart = Stopwatch.GetTimestamp();
                Profiler.Begin("GameHost.Render");
            }

            foreach(var scene in Scenes.GetActiveScenes())
                Renderer.Render(scene, Session);

            if(recording)
            {
                Profiler.End();
                RecordFrameSample(ElapsedMs(drawStart));
            }

            // Debug overlay (Tool 2): drawn once, after every scene's render
            // pass, and after the frame sample flush so the overlay's own
            // draw cost never lands in the sample it displays.
            DrawDebugOverlay();

            if(profiling)
                FrameProfiler.EndDraw();
        }

        /// <summary>
        /// Reports the fixed-step accumulator remainder the calling game loop
        /// was left with after its tick catch-up pass for the current frame
        /// (milliseconds). Persistently growing values are the spiral-of-death
        /// signal; no-op while the Profiler and DebugOverlay debug tools are
        /// both off (the overlay shows the accumulator alongside the profiler).
        /// </summary>
        public void ReportFixedStepAccumulator(double remainingMs)
        {
            if(!Profiler.Enabled && !DebugTools.IsEnabled(DebugTool.DebugOverlay))
                return;

            _pendingFrameSample.AccumulatorRemainingMs = Math.Max(0.0, remainingMs);
        }

        /// <summary>Milliseconds between <paramref name="startTicks"/> and now.</summary>
        private static double ElapsedMs(long startTicks)
            => (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;

        /// <summary>
        /// Flushes the pending frame sample into the shared frame ring. The
        /// frame spans this frame's update pass, its standalone fixed ticks,
        /// and this draw pass; entity/load counts are read at flush time.
        /// </summary>
        private void RecordFrameSample(double drawMs)
        {
            var sample = _pendingFrameSample;
            sample.FrameMs = _pendingUpdateMs + _pendingTickMs + drawMs;

            var entityCount = 0;
            foreach(var scene in Scenes.GetActiveScenes())
                entityCount += scene.Entities?.EntityCount ?? 0;
            sample.EntityCount = entityCount;

            FrameRecorder.Frames.Record(in sample);
        }

        /// <summary>
        /// Draws the debug overlay (Tool 2) when the DebugOverlay tool is on
        /// and the frame renderer can present one. The snapshot is a thin
        /// capture from the shared frame ring, the profiler, and GC counters;
        /// renderers without overlay support (headless, editor viewport) skip
        /// it silently.
        /// </summary>
        private void DrawDebugOverlay()
        {
            if(!DebugTools.IsEnabled(DebugTool.DebugOverlay))
                return;

            if(Renderer is not IFrameDebugOverlay overlayRenderer)
                return;

            var scene = Scenes.PrimaryActiveScene;
            var entityCount = scene?.Entities?.EntityCount ?? 0;
            overlayRenderer.DrawOverlay(DebugOverlay.Capture(Scenes.PrimaryActiveSceneName, entityCount));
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
            Runtime.Shutdown();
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

        private void ProcessSceneChangeRequests(IReadOnlyList<GameScene> updatedScenes)
        {
            string? requested = null;
            foreach(var scene in updatedScenes)
            {
                var candidate = scene.ConsumeSceneChangeRequest();
                if(requested == null && !string.IsNullOrWhiteSpace(candidate))
                    requested = candidate;
            }

            if(requested != null)
                TrySwitchScene(requested);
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
