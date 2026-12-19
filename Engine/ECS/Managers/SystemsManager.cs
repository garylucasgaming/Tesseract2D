using Engine.Core.Diagnostics;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.ECS.Managers
{
    public class SystemsManager
    {
        // 1. Category Buckets: Policy Type -> List of matching systems
        private readonly Dictionary<SystemUpdatePolicy, List<GameSystem>> _policyBuckets = new();

        // 2. The Golden Nugget: A warm entity bucket mapped explicitly to each active system
        public readonly Dictionary<GameSystem, HashSet<GameObject>> _systemEntityCache = new();

        // Stop a very small interval or a long frame from generating an unbounded catch-up burst.
        private const int MaxFixedUpdateCatchUpTicks = 8;

        // Most recent loop delta seen by Update/TickUpdate. EntityUpdate systems
        // fire from inline mutation events that carry no frame time, so they use
        // this instead of a hardcoded 0.
        private float _lastFrameDeltaTime = 0.0f;

        public GameScene ContextScene { get; set; } = null!;

        // Load-pass gating: bumped whenever content a load pass may need to
        // pick up changes — a component was added or removed (GameObject
        // AddComponent/DetachComponent), a sprite/shader asset key changed or
        // a loaded asset set was released (SpriteComponent / ShaderComponent
        // setters), or a sprite component (re)enabled. Consumers (currently
        // SpriteRenderSystem.LoadSprites) compare this version against the
        // one they last swept, so a steady-state frame skips the whole pass
        // instead of re-checking every hooked sprite's load state.
        public int ContentLoadVersion { get; private set; }

        public void MarkContentLoadDirty() => ContentLoadVersion++;

        public SessionGlobals Session { get; }

        public  TransformSystem transformSystem { get; private set; } = null!;
        public  InputActionSystem inputActionSystem { get; private set; } = null!;
        public  PlayerControllerSystem playerControllerSystem { get; private set; } = null!;

        public InteractionSystem interactionSystem { get; private set; } = null!;

        public  CharacterControllerSystem characterControllerSystem { get; private set; } = null!;
        public  AudioSystem audioSystem { get; private set; } = null!;
        public  CameraSystem cameraSystem { get; private set; } = null!;
        public  AnimationSystem animationSystem { get; private set; } = null!;
        public  SpriteRenderSystem spriteRenderSystem { get; private set; } = null!;

        // Lighting composites over finished sprite output, so it must register
        // after SpriteRenderSystem (the render pass iterates registration order).
        public  LightingSystem lightingSystem { get; private set; } = null!;

        // Particles draw right after the sprite/lighting band so they share
        // the same SpriteBatch session and layer ordering (doc 36 §3.3).
        public  ParticleRenderSystem particleRenderSystem { get; private set; } = null!;

        // Doc 29 §3: the doom-like column caster. Registered after the lighting
        // composite so its wall strips draw into the sprite session un-multiplied
        // (distance shading is its own); the render pass skips the flat tile +
        // sprite composite when its frame override is active (play mode only).
        public  RaycastRenderSystem raycastRenderSystem { get; private set; } = null!;

        /// <summary>
        /// True when the play-mode raycast pass (doc 29 §3) is replacing the
        /// flat tile/sprite 2D passes this frame — GameScene.Render gates the
        /// tile pass on this, SystemsManager.Render gates the sprite/lighting
        /// composite. Cheap: one play-state check plus an insertion-ordered
        /// scan over the scene's camera-entity bucket.
        /// </summary>
        public bool RaycastRenderOverrideActive
            => raycastRenderSystem is { IsEnabled: true } && raycastRenderSystem.IsFrameOverrideActive;

        public PhysicsSystem physicsSystem { get; private set; } = null!;

        public TileMapColliderSystem tileMapColliderSystem { get; private set; } = null!;

        public KinematicPathfindingSystem kinematicPathfindingSystem { get; private set; } = null!;

        public PhysicsPathfindingSystem physicsPathfindingSystem { get; private set; } = null!;

        public PathFollowerSystem pathFollowerSystem { get; private set; } = null!;

        public FlowFieldPathfindingSystem flowFieldPathfindingSystem { get; private set; } = null!;

        public AgentAvoidanceSystem agentAvoidanceSystem { get; private set; } = null!;

        // Shared gameplay primitives (doc 35 §4.2/§4.4/§4.5). Framework-owned,
        // recreated on load (BuiltInSystemTypes), no per-scene config.
        public GridFootprintOccupancySystem gridFootprintOccupancySystem { get; private set; } = null!;

        public TriggerVolumeSystem triggerVolumeSystem { get; private set; } = null!;

        public LifetimeSystem lifetimeSystem { get; private set; } = null!;

        // Particle plan M2 (doc 36 §3.2): pooled particle simulation next to
        // LifetimeSystem, still in the gameplay band before the UI/script bands.
        public ParticleUpdateSystem particleUpdateSystem { get; private set; } = null!;

        public CurveTweenSystem curveTweenSystem { get; private set; } = null!;
        public ScriptComponentSystem scriptComponentSystem { get; private set; } = null!;

        public TimelineSystem timelineSystem { get; private set; } = null!;

        public AnimTreeSystem animTreeSystem { get; private set; } = null!;

        public GraphSystem graphSystem { get; private set; } = null!;

        public UIRenderSystem uiRenderSystem { get; private set; } = null!;

        public UILayoutSystem uiLayoutSystem { get; private set; } = null!;

        public UIInputSystem uiInputSystem { get; private set; } = null!;



        public SystemsManager(SessionGlobals? session = null)
        {
            Session = session ?? SessionGlobals.Current;

            // Automatically initialize a bucket list for every single policy enum type
            foreach(SystemUpdatePolicy policy in Enum.GetValues(typeof(SystemUpdatePolicy)))
            {
                _policyBuckets[policy] = new List<GameSystem>();
            }

            if(transformSystem == null)
            {
                transformSystem = new TransformSystem() { ContextScene = ContextScene};
                AddSystem(transformSystem);
            }
            if(inputActionSystem == null)
            {
                inputActionSystem = new InputActionSystem(Session.InputManager) { ContextScene = ContextScene };
                AddSystem(inputActionSystem);
            }
            if(playerControllerSystem == null)
            {
                playerControllerSystem = new PlayerControllerSystem(Session.InputManager) { ContextScene = ContextScene };
                AddSystem(playerControllerSystem);
            }
            if(interactionSystem == null)
            {
                // Same input-consuming band as PlayerControllerSystem: resolves
                // InteractionComponent targets (proximity + interact press edge
                // → GameEvent) for the RPG/tactical/doom templates.
                interactionSystem = new InteractionSystem(Session.InputManager) { ContextScene = ContextScene };
                AddSystem(interactionSystem);
            }
            if(characterControllerSystem == null)
            {
                characterControllerSystem = new CharacterControllerSystem() { ContextScene = ContextScene };
                AddSystem(characterControllerSystem);
            }
            if(audioSystem == null)
            {
                audioSystem = new AudioSystem() { ContextScene = ContextScene };
                AddSystem(audioSystem);
            }
            if(cameraSystem == null)
            {
                cameraSystem = new CameraSystem() { ContextScene = ContextScene };
                AddSystem(cameraSystem);
            }
            if(animationSystem == null)
            {
                animationSystem = new AnimationSystem() { ContextScene = ContextScene };
                AddSystem(animationSystem);
            }
            if(animTreeSystem == null)
            {
                // Registered directly after AnimationSystem so state entry runs
                // behind this tick's animation step.
                animTreeSystem = new AnimTreeSystem() { ContextScene = ContextScene };
                AddSystem(animTreeSystem);
            }
            if(spriteRenderSystem == null)
            {
                spriteRenderSystem = new SpriteRenderSystem() { ContextScene = ContextScene };
                AddSystem(spriteRenderSystem);
            }

            if(lightingSystem == null)
            {
                lightingSystem = new LightingSystem() { ContextScene = ContextScene };
                AddSystem(lightingSystem);
            }

            if(particleRenderSystem == null)
            {
                particleRenderSystem = new ParticleRenderSystem() { ContextScene = ContextScene };
                AddSystem(particleRenderSystem);
            }

            if(raycastRenderSystem == null)
            {
                raycastRenderSystem = new RaycastRenderSystem() { ContextScene = ContextScene };
                AddSystem(raycastRenderSystem);
            }

            if(physicsSystem == null)
            {
                // Phase 6b: the tilemap collider system syncs its static
                // fixtures into the physics world in the TickUpdate bucket
                // BEFORE PhysicsSystem steps it, so it must register first.
                tileMapColliderSystem = new TileMapColliderSystem() { ContextScene = ContextScene };
                AddSystem(tileMapColliderSystem);

                physicsSystem = new PhysicsSystem() { ContextScene = ContextScene };
                AddSystem(physicsSystem);
            }

            // Pathfinding: kinematic transform movement first, then physics
            // velocity steering — both AFTER PhysicsSystem (world stepped,
            // poses synced) and BEFORE ScriptComponentSystem, so a script's
            // RequestPath in frame N is enacted frame N+1 (decision 11).
            if(kinematicPathfindingSystem == null)
            {
                kinematicPathfindingSystem = new KinematicPathfindingSystem() { ContextScene = ContextScene };
                AddSystem(kinematicPathfindingSystem);

                physicsPathfindingSystem = new PhysicsPathfindingSystem() { ContextScene = ContextScene };
                AddSystem(physicsPathfindingSystem);

                // Waypoint follower (moving platforms / patrols / elevators):
                // same kinematic-transform band as the pathfinding pair, so
                // transform writes land before ScriptComponentSystem reads.
                pathFollowerSystem = new PathFollowerSystem() { ContextScene = ContextScene };
                AddSystem(pathFollowerSystem);

                // Shared flow-field group movement + kinematic separation:
                // same band as the pathfinding pair, so group movement and
                // de-clumping land before ScriptComponentSystem reads.
                flowFieldPathfindingSystem = new FlowFieldPathfindingSystem() { ContextScene = ContextScene };
                AddSystem(flowFieldPathfindingSystem);

                agentAvoidanceSystem = new AgentAvoidanceSystem() { ContextScene = ContextScene };
                AddSystem(agentAvoidanceSystem);
            }

            // Shared gameplay primitives (doc 35 §4.2/§4.4/§4.5): registered
            // AFTER the pathfinding band (footprint register/restore edits
            // tiles and bumps Map.Version, so the next frame's navigation
            // snapshot rebuild sees them) and BEFORE the UI band and
            // ScriptComponentSystem, so trigger enter/stay/exit and lifetime
            // expiry events land in the same frame gameplay scripts read them.
            if(gridFootprintOccupancySystem == null)
            {
                gridFootprintOccupancySystem = new GridFootprintOccupancySystem() { ContextScene = ContextScene };
                AddSystem(gridFootprintOccupancySystem);
            }
            if(triggerVolumeSystem == null)
            {
                triggerVolumeSystem = new TriggerVolumeSystem() { ContextScene = ContextScene };
                AddSystem(triggerVolumeSystem);
            }
            if(lifetimeSystem == null)
            {
                lifetimeSystem = new LifetimeSystem() { ContextScene = ContextScene };
                AddSystem(lifetimeSystem);
            }
            if(particleUpdateSystem == null)
            {
                // Particle plan M2 (doc 36 §3.2): simulates in play mode AND the
                // editor viewport (UsedInEditor), owns the per-emitter pools.
                particleUpdateSystem = new ParticleUpdateSystem() { ContextScene = ContextScene };
                AddSystem(particleUpdateSystem);
            }

            // UI band BEFORE the script band (doc 35 §2.5): UIInputSystem must
            // hit-test pointer presses and mark them consumed in the same frame
            // gameplay scripts read clicks, so a press over UI is consumed
            // before ScriptComponentSystem runs. Layout stays ahead of input so
            // hit-test rects reflect this frame's layout pass.
            if(uiLayoutSystem == null)
            {
                uiLayoutSystem = new UILayoutSystem() { ContextScene = ContextScene };
                AddSystem(uiLayoutSystem);
            }
            if(uiInputSystem == null)
            {
                uiInputSystem = new UIInputSystem(Session.InputManager, Session.EditorCamera, Session.Viewport) { ContextScene = ContextScene };
                AddSystem(uiInputSystem);
            }
            if(curveTweenSystem == null)
            {
                // Curve tweens advance before scripts so a script reading
                // CurveTweenComponent.Value observes this frame's sample.
                curveTweenSystem = new CurveTweenSystem() { ContextScene = ContextScene };
                AddSystem(curveTweenSystem);
            }
            if(scriptComponentSystem == null)
            {
                scriptComponentSystem = new ScriptComponentSystem() { ContextScene = ContextScene };
                AddSystem(scriptComponentSystem);
            }
            if(timelineSystem == null)
            {
                timelineSystem = new TimelineSystem() { ContextScene = ContextScene };
                AddSystem(timelineSystem);
            }
            if(graphSystem == null)
            {
                graphSystem = new GraphSystem() { ContextScene = ContextScene };
                AddSystem(graphSystem);
            }
            if(uiRenderSystem == null)
            {
                // UI render stays AFTER the script band so UI elements created
                // by scripts this frame are collected for the same frame's draw.
                uiRenderSystem = new UIRenderSystem() { ContextScene = ContextScene };
                AddSystem(uiRenderSystem);
            }


        }

        /// Registers a system, assigns it to its timing bucket, and builds its initial matching cache.
        public void AddSystem(GameSystem system)
        {
            if(system == null)
                return;

            // Prevent duplicate system types from running in the same scene context
            Type systemType = system.GetType();
            if(_systemEntityCache.Keys.Any(s => s.GetType() == systemType))
                return;

            system.ContextScene = ContextScene;

            // Route directly into its corresponding enum dictionary bucket
            _policyBuckets[system.UpdatePolicy].Add(system);

            // Allocate the dedicated warm cache pool for this system
            var matchingSet = new HashSet<GameObject>();
            _systemEntityCache[system] = matchingSet;

            // Ingest any pre-existing entities in the scene that match this query immediately.
            // A system without a query is a legitimate mid-authoring state for user systems: register
            // it with an empty warm cache and let it start receiving entities once a query is assigned
            // and the caches rebuild. Infrastructure systems (tilemaps, pathfinding) declare a null
            // query by design (GameSystem.RequiresComponentQuery) and must not produce authoring noise.
            if(system.RequiredComponents == null)
            {
                if(system.RequiresComponentQuery)
                {
                    Log.Warning($"[SystemsManager] System '{systemType.Name}' has no RequiredComponents query; it will receive no entities until one is assigned.");
                }

                return;
            }

            if(ContextScene?.Entities != null)
            {
                var matchedList = ContextScene.Entities.GetQuery(system.RequiredComponents);
                foreach(var entity in matchedList)
                {                    matchingSet.Add(entity);
                }
            }
        }

        /// <summary>Rebinds this manager and every registered system to the owning scene,
        /// then rebuilds each warm entity bucket from current entities.</summary>
        public void SetContextScene(GameScene scene)
        {
            ContextScene = scene;
            foreach(var system in _systemEntityCache.Keys)
            {
                system.ContextScene = scene;
            }

            RebuildCaches();
        }

        /// <summary>
        /// Returns the currently registered systems (built-ins included), in the
        /// order the registry currently holds them. Read-only snapshot for
        /// editors and serializers; the returned list is a copy and does not
        /// track later registrations, and the order is an implementation detail
        /// (callers sort for display).
        /// </summary>
        public IReadOnlyList<GameSystem> GetRegisteredSystems()
        {
            return _systemEntityCache.Keys.ToList();
        }

        public void RebuildCaches()
        {
            foreach(var kvp in _systemEntityCache)
            {
                var cache = kvp.Value;
                cache.Clear();

                if(ContextScene?.Entities == null)
                    continue;

                // Systems without a query keep an empty warm cache until one is assigned.
                if(kvp.Key.RequiredComponents == null)
                    continue;

                foreach(var entity in ContextScene.Entities.GetQuery(kvp.Key.RequiredComponents))
                {
                    cache.Add(entity);
                }
            }
        }

        /// Global execution ticks called by your core engine loop.
        /// Handles FrameUpdate and processes individual FixedUpdate custom interval clocks.
        public void Update(float deltaTime, bool playModeActive)
        {
            _lastFrameDeltaTime = deltaTime;

            // FrameProfiler OFF cost: one bool check per Update, zero allocations.
            bool profiling = FrameProfiler.Enabled;

            // FrameUpdate: Variable frame rate execution
            ExecuteSystemBucket(SystemUpdatePolicy.FrameUpdate, deltaTime, playModeActive);

            // FixedUpdate: Custom intervals (clocks ticked behind the scenes)
            var customIntervalSystems = _policyBuckets[SystemUpdatePolicy.FixedUpdate];
            for(int i = 0; i < customIntervalSystems.Count; i++)
            {
                var system = customIntervalSystems[i];
                if(!system.IsEnabled)
                    continue;

                // Filter FixedUpdate execution based on playMode status vs Editor rules
                if(!playModeActive && !system.UsedInEditor)
                    continue;

                float interval = system.UpdateInterval;
                if(interval <= 0f)
                {
                    // A non-positive interval cannot accumulate; run once per frame instead.
                    system.timer = 0.0f;
                    if(profiling)
                        UpdateSystemSampled(system, deltaTime);
                    else
                        system.Update(_systemEntityCache[system], deltaTime);
                    continue;
                }

                system.timer += deltaTime;
                int catchUpTicks = 0;
                while(system.timer >= interval && catchUpTicks < MaxFixedUpdateCatchUpTicks)
                {
                    system.timer -= interval;
                    if(profiling)
                        UpdateSystemSampled(system, interval);
                    else
                        system.Update(_systemEntityCache[system], interval);
                    catchUpTicks++;
                }

                if(catchUpTicks == MaxFixedUpdateCatchUpTicks && system.timer >= interval)
                {
                    // Drop whole-interval backlog beyond the cap but keep the sub-interval remainder.
                    system.timer %= interval;
                }
            }
        }

        /// <summary>
        /// Sweeps through all enabled systems and gives them an opportunity to draw via SpriteBatch.
        /// </summary>
        public void Render(SpriteBatch spriteBatch, ContentManager cm, SpriteBatchState? batchState = null)
        {
            // EngineLightMap contract (locked lighting decision 16): effect
            // groups sample the most recent light accumulation. The lighting
            // system renders after the sprite pass, so this is the previous
            // frame's lightmap (one frame of latency, same as the composite).
            // Null (nothing accumulated yet, or no lights → white) keeps the
            // binder's white fallback.
            spriteRenderSystem.SetEngineLightMap(lightingSystem?.LightMapTexture);

            // Particles consume the update system's pooled state (doc 36 §3.3).
            // Per-frame wiring keeps ordering safe — the render pass is a
            // documented no-op until the source is set.
            particleRenderSystem?.SetParticleUpdateSystem(particleUpdateSystem);

            // Directly iterate through your pre-existing warm cache dictionary!
            // Raycast override (doc 29 §3): when the play-mode doom-like pass
            // drives the frame, the standard tile/sprite composite — the
            // SpriteRenderSystem draws AND the LightingSystem composite over
            // them — is skipped so the projected view does not stack on the
            // flat passes. Sprite content loading below still ran, so
            // billboard textures stay resident for the raycast billboards.
            bool raycastOverride = raycastRenderSystem is { IsEnabled: true } && raycastRenderSystem.IsFrameOverrideActive;

            foreach(var kvp in _systemEntityCache)
            {
                var system = kvp.Key;
                HashSet<GameObject> cachedEntities = kvp.Value;

                if(!system.IsEnabled || !system.shouldUpdate)
                    continue;

                if(system is SpriteRenderSystem srs && (ContextScene?.Context.IsProjectLoaded ?? false))
                {
                    srs.LoadSprites(cm);

                }

                if(system is ParticleRenderSystem prs && (ContextScene?.Context.IsProjectLoaded ?? false))
                {
                    prs.LoadParticles(cm);
                }

                // Call the generic render pass safely (Render always runs so editor previews display)
                if (system is AudioSystem audioSystem)
                    audioSystem.SetContentManager(cm);

                if (system is AnimationSystem animationSystem)
                    animationSystem.SetContentManager(cm);

                // Tier 2: the lighting .fx (Effects/lighting) loads from the
                // same project content root as every other effect asset.
                if (system is LightingSystem lightingSystemPass)
                {
                    lightingSystemPass.SetContentManager(cm);

                    // Texture-light masks load in the same project-content
                    // pass as the sprite textures (project loaded only, like
                    // SpriteRenderSystem.LoadSprites above).
                    if(ContextScene?.Context.IsProjectLoaded ?? false)
                        lightingSystemPass.LoadTextureLights(cm, cachedEntities);
                }

                if (system is AnimTreeSystem animTreeSystem)
                    animTreeSystem.SetContentManager(cm);

                // The raycast pass loads its wall tileset through the project
                // content root (same pass as the sprite textures).
                if (system is RaycastRenderSystem raycastPass)
                    raycastPass.SetContentManager(cm);

                if(raycastOverride && (system is SpriteRenderSystem || system is LightingSystem))
                {
                    // Flat 2D composite replaced by the raycast pass (above).
                }
                else if(Profiler.Enabled)
                {
                    // Profiler tool (opt-in): per-system render scope.
                    using var profilerScope = Profiler.Scope(system.GetType().Name + ".Render");
                    system.Render(cachedEntities, spriteBatch, batchState);
                }
                else
                    system.Render(cachedEntities, spriteBatch, batchState);
            }
        }

        public void ResetSimulationStates()
        {
            // Phase 6b: simulation stop drops the tilemap collider bodies so
            // edit mode does not keep stale fixtures around for the next run.
            tileMapColliderSystem?.ResetColliders();
            curveTweenSystem?.ResetPlayback();

            if(_systemEntityCache.TryGetValue(scriptComponentSystem, out var entities))
            {
                foreach(var entity in entities)
                {
                    var scriptComp = entity.GetComponent<ScriptComponent>();
                    if(scriptComp != null)
                    {
                        Log.Info("resetting script component state for entity: " + entity.Name);
                        scriptComp.hasStarted = false; //[cite: 20]
                    }
                }
            }
        }
        public void RenderUI(SpriteBatch sb, ContentManager cm, UISpace space)
        {
            uiRenderSystem.Initialize(cm);

            uiRenderSystem.Render(sb,cm, space);
 
        }

        /// Runs TickUpdate systems on your locked, rigid simulation step ticker.
        public void TickUpdate(float fixedDeltaTime, bool playModeActive)
        {
            _lastFrameDeltaTime = fixedDeltaTime;

            ExecuteSystemBucket(SystemUpdatePolicy.TickUpdate, fixedDeltaTime, playModeActive);
        }

        /// <summary>
        /// Disposes every registered system that implements <see cref="IDisposable"/>
        /// and empties the registry. Called from
        /// <c>SceneManager.ShutdownSceneManagers</c> on scene deactivate/unload and
        /// host shutdown so unmanaged per-scene resources (audio voices) are
        /// released. Idempotent; a shut-down scene's systems are not re-armed —
        /// reload the scene instead.
        /// </summary>
        public void ShutdownAll()
        {
            if (_systemsShutdown)
                return;

            _systemsShutdown = true;
            foreach(var system in _systemEntityCache.Keys.ToList())
            {
                (system as IDisposable)?.Dispose();
            }

            foreach(var bucket in _policyBuckets.Values)
                bucket.Clear();

            _systemEntityCache.Clear();
        }

        private bool _systemsShutdown;

        /// Drives Manual systems. Call this explicitly to trigger a manual system by type.
        public void TriggerManualSystem<T>(float deltaTime) where T : GameSystem
        {
            var system = GetSystem<T>();
            if(system == null || !system.IsEnabled || system.UpdatePolicy != SystemUpdatePolicy.Manual)
                return;

            system.Update(_systemEntityCache[system], deltaTime);
        }

        /// Helper to sweep through standard execution pipelines cleanly.
        private void ExecuteSystemBucket(SystemUpdatePolicy policy, float deltaTime, bool playModeActive)
        {
            // FrameProfiler OFF cost: one bool check per bucket, zero allocations.
            bool profiling = FrameProfiler.Enabled;

            var systems = _policyBuckets[policy];
            for(int i = 0; i < systems.Count; i++)
            {
                var system = systems[i];
                if(!system.IsEnabled || !system.shouldUpdate)
                    continue;

                // 💡 FIX: Drop out early if simulation is paused/stopped and the system isn't allowed in the editor
                if(!playModeActive && !system.UsedInEditor)
                    continue;

                if(profiling)
                    UpdateSystemSampled(system, deltaTime);
                else if(Profiler.Enabled)
                {
                    // Profiler tool (opt-in): per-system scope, named so update
                    // and render samples of the same system type stay distinct.
                    using var profilerScope = Profiler.Scope(system.GetType().Name + ".Update");
                    system.Update(_systemEntityCache[system], deltaTime);
                }
                else
                    system.Update(_systemEntityCache[system], deltaTime);
            }
        }

        /// <summary>
        /// Runs one system Update wrapped in the shared frame-profiler
        /// stopwatch. Only called when <see cref="FrameProfiler.Enabled"/> is
        /// true (samples must not nest); the off-path Update stays at its
        /// original call site.
        /// </summary>
        private void UpdateSystemSampled(GameSystem system, float deltaTime)
        {
            var entities = _systemEntityCache[system];
            FrameProfiler.SampleStopwatch.Restart();
            system.Update(entities, deltaTime);
            FrameProfiler.SampleStopwatch.Stop();
            FrameProfiler.RecordSystem(system.GetType().Name, FrameProfiler.SampleStopwatch.Elapsed.TotalMilliseconds);
        }

        // --- Reactive Engine Listeners: Hooked to your scene spawn/component change events ---

        /// Call this whenever an entity spawns, gets activated/deactivated, or gains/loses a component.
        public void OnEntityChanged(GameObject entity, float deltaTime = 0.0f, bool playModeActive = true)
        {
            foreach(var kvp in _systemEntityCache)
            {
                var system = kvp.Key;
                var cache = kvp.Value;

                bool wasInCache = cache.Contains(entity);
                // Systems without a query match nothing until one is assigned.
                bool matches = entity.isActive &&
                               system.RequiredComponents != null &&
                               system.RequiredComponents.IsMatched(entity);

                // The cache is derived state: reconcile it on every mutation, including removal.
                if(matches)
                {
                    cache.Add(entity);
                }
                else
                {
                    cache.Remove(entity);
                }

                // EntityUpdate Policy: fire only on a non-match -> match transition.
                if(!matches || wasInCache)
                    continue;

                if(system.UpdatePolicy != SystemUpdatePolicy.EntityUpdate || !system.IsEnabled)
                    continue;

                // Respect playModeActive context state during inline mutations
                if(!playModeActive && !system.UsedInEditor)
                    continue;

                float effectiveDeltaTime = deltaTime != 0.0f ? deltaTime : _lastFrameDeltaTime;
                var singleEntityBatch = new HashSet<GameObject> { entity };
                if(FrameProfiler.Enabled)
                {
                    FrameProfiler.SampleStopwatch.Restart();
                    system.Update(singleEntityBatch, effectiveDeltaTime);
                    FrameProfiler.SampleStopwatch.Stop();
                    FrameProfiler.RecordSystem(system.GetType().Name, FrameProfiler.SampleStopwatch.Elapsed.TotalMilliseconds);
                }
                else
                {
                    system.Update(singleEntityBatch, effectiveDeltaTime);
                }
            }

            // BF29: component add/remove or activation on a UI element changes
            // what its canvas's build pass must load (sprites, fonts, layer
            // assignment), so invalidate the owning canvas. Structural child
            // changes (add/remove/reparent/destroy) are caught by the canvas's
            // own per-frame hierarchy signature instead.
            MarkUICanvasDirty(entity);
        }

        /// <summary>Bumps the build version of every canvas in the changed
        /// entity's ancestry when the entity carries a UI element component.</summary>
        private void MarkUICanvasDirty(GameObject entity)
        {
            if(entity.GetComponent<UIElementComponent>() == null)
                return;

            var canvas = entity.GetComponent<UICanvasComponent>();
            if(canvas != null)
            {
                canvas.MarkHierarchyDirty();
                return;
            }

            for(var ancestor = entity.Parent; ancestor != null; ancestor = ancestor.Parent)
            {
                var owner = ancestor.GetComponent<UICanvasComponent>();
                if(owner != null)
                {
                    owner.MarkHierarchyDirty();
                }
            }
        }

        

        /// Call this whenever an entity is explicitly destroyed or removed from the active scene tree.
        public void OnEntityDestroyed(GameObject entity)
        {
            foreach(var cache in _systemEntityCache.Values)
            {
                cache.Remove(entity);
            }
        }

        // --- Utilities ---

        public T? GetSystem<T>() where T : GameSystem
        {
            return _systemEntityCache.Keys.OfType<T>().FirstOrDefault();
        }

        /// <summary>
        /// Non-generic lookup for serializer/host code that only knows a type at
        /// runtime. Returns the first registered system assignable to the type.
        /// </summary>
        public GameSystem? GetSystem(Type systemType)
        {
            ArgumentNullException.ThrowIfNull(systemType);
            return _systemEntityCache.Keys.FirstOrDefault(systemType.IsInstanceOfType);
        }

        public void RemoveSystem(GameSystem system)
        {
            _policyBuckets[system.UpdatePolicy].Remove(system);
            _systemEntityCache.Remove(system);
        }
    }
}