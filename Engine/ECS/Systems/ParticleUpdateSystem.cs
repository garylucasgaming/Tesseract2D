using Engine.Core.ECS.Components;
using Engine.Core.Noise;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using Curve = Engine.Core.Runtime.Curve; // Disambiguate from MonoGame's Curve
// The bare identifier `Noise` binds to the *namespace* Engine.Core.Noise
// (enclosing-namespace member lookup from inside Engine.Core.* beats the
// using-imported class), so the static factory needs an explicit alias.
using NoiseFactory = Engine.Core.Noise.Noise;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Frame snapshot of one emitter's live particles, handed to the render
    /// system (doc 36 §3.3) through
    /// <see cref="ParticleUpdateSystem.TryGetParticleBatch"/>. The arrays are
    /// the update system's frame-REUSED output buffers — they are rewritten
    /// in place every update and must not be retained by consumers: finish
    /// drawing within the same frame, before the next
    /// <see cref="ParticleUpdateSystem.Update"/> pass.
    /// </summary>
    public readonly struct ParticleBatchData
    {
        public readonly Vector2[] Positions; // WORLD-space draw positions (SimulationSpace already resolved)
        public readonly float[] Sizes;       // uniform draw size in pixels
        public readonly float[] Rotations;   // radians
        public readonly Color[] Colors;      // final draw color (StartColor * color-over-lifetime)
        public readonly int Count;

        internal ParticleBatchData(Vector2[] positions, float[] sizes, float[] rotations, Color[] colors, int count)
        {
            Positions = positions;
            Sizes = sizes;
            Rotations = rotations;
            Colors = colors;
            Count = count;
        }
    }

    /// <summary>
    /// Simulates every enabled <see cref="ParticleEmitterComponent"/> (doc 36
    /// §3.2): emission (rate flow + burst schedule), spawn-property sampling
    /// with randomness, gravity integration, over-lifetime curve sampling and
    /// local/world simulation space. Live particle state lives in a pooled
    /// struct-of-arrays store keyed per emitter component — zero allocations
    /// per frame (arrays grow geometrically up to <c>MaxParticles</c>, death
    /// compaction is swap-with-tail); scene save/load never sees it.
    ///
    /// Documented design decisions (M2, extended in M5 below):
    /// - Loop period = max(last burst Time, StartLifetime) (StartLifetime
    ///   alone when there are no bursts). When <see cref="ParticleEmitterComponent.Looping"/>
    ///   playback wraps at the period and bursts replay each cycle; when not
    ///   looping, each burst fires exactly once and the rate flow stops once
    ///   playback passes the period (the emitter "plays once").
    /// - Start-property randomness: <c>value = base * (1 + randomness * (rand*2 - 1))</c>
    ///   with <c>rand</c> uniform in [0,1], so randomness 0 is exact and 1
    ///   spans ±100% of the base value. Color jitters per RGBA channel with
    ///   the same formula, clamped to [0,1]. Lifetime is clamped to a small
    ///   positive floor so a jittered 0 lifetime cannot produce a 0-division.
    /// - Velocity direction is the emitter's +X axis (transformed to world by
    ///   the entity rotation for World space); the emission shape affects the
    ///   spawn POSITION only.
    /// - Gravity direction: MonoGame screen coordinates are +Y down, so world
    ///   down is (0, +1); acceleration = down * GravityModifier *
    ///   GravityCurve(age/lifetime). In Local space the world-down vector is
    ///   rotated into the emitter's local frame so gravity stays world-down
    ///   for the drawn result.
    /// - Over-lifetime curves sample at t = age/lifetime (clamped 0..1):
    ///   SizeCurve MULTIPLIES the jittered start size; SpeedCurve defines the
    ///   velocity MAGNITUDE as jitteredStartSpeed * sample (recomputed from
    ///   the stored start speed, NOT a per-frame multiplier — that would
    ///   compound — preserving the current direction incl. gravity bend);
    ///   RotationCurve sample ADDS radians to the start rotation; ColorCurve
    ///   sample MULTIPLIES the start color per RGBA channel (fade-out is a
    ///   1→0 alpha curve). Curves load through the same lazy per-path
    ///   <see cref="Curve.TryLoad"/> pattern CurveTweenSystem uses (cache per
    ///   path; no file-stamp polling — a changed path reloads, mirroring
    ///   CurveTweenComponent.EnsureCurveLoaded).
    /// - Simulation space: World stores absolute world position/velocity;
    ///   Local stores the offset from the emitter origin and the velocity in
    ///   emitter-local axes and resolves position + rotation from
    ///   TransformComponent back to world each frame. The render system only
    ///   ever sees world-space positions via <see cref="ParticleBatchData"/>.
    ///   Scale and scene-hierarchy parent transforms stay ignored (M5
    ///   documented refusal): TransformComponent.WorldPosition is the raw
    ///   entity position (TransformComponent.cs:218-227) with no parent-chain
    ///   composition — the only hierarchy walk on the type,
    ///   GetScreenSpacePosition (TransformComponent.cs:172-199), is
    ///   UI-canvas-specific (stops at UICanvasComponent) and ignores
    ///   rotation/scale entirely, so there is no general world-matrix
    ///   accessor to build on. ScaleX/ScaleY default to 4
    ///   (TransformComponent.cs:34-35) while particle offsets, velocities
    ///   and draw sizes are all authored in the same world units, so
    ///   multiplying Local offsets by Scale would double-apply a scale the
    ///   rest of the pipeline does not use and change every existing Local
    ///   trajectory.
    /// - Turbulence (M5): when TurbulenceStrength > 0 the velocity is
    ///   perturbed per particle per frame by two independent seeded
    ///   OpenSimplex2 fields (one per velocity axis, seeds 0 and 1) sampled
    ///   through <see cref="Noise.Create"/> samplers at frequency 0.05 —
    ///   spatial wavelength ≈ 20 world units (FastNoiseLite feature size ≈
    ///   1/frequency). The sample coordinate is the particle's
    ///   simulation-space position (emitter-relative offset for Local,
    ///   world position for World), so the swirl pattern is fixed in the
    ///   space the particle simulates in. Kick semantics:
    ///   velocity += noise * TurbulenceStrength * deltaTime — acceleration
    ///   in units/second², frame-rate independent, compounding like
    ///   gravity. Strength 0 never touches the samplers (no sampling, no
    ///   allocation — behavior byte-identical to the M2/M3 pass). The pooled
    ///   one-off <c>Noise.Get</c> path is deliberately NOT used here: it
    ///   reconfigures a pooled generator (plus closure allocations) on
    ///   every call, while a reused <see cref="NoiseSampler"/> is stateless
    ///   per Sample call and keeps the no-per-frame-allocation invariant.
    ///   Fixed seeds make the field identical across runs and platforms.
    /// - Explicit control (M5): ParticleEmitterComponent.Play()/Stop() set
    ///   runtime request flags this system consumes on its next update
    ///   pass (pool state lives here, not on the component). Play() is a
    ///   full restart — playback 0, accumulator 0, pool cleared, bursts
    ///   re-fire from the top of the cycle; Stop() returns the emitter to
    ///   idle. PlayOnAwake=false emitters stay idle until Play(); a
    ///   disable/enable cycle still replays cleanly via pool pruning +
    ///   PlayOnAwake. T3 preview controls extend the same seam: Pause()
    ///   freezes the whole simulation pass (pool state held), and Scrub(t)
    ///   seeks the emitter clock + burst-schedule bookkeeping without
    ///   resimulating live particles.
    ///
    /// UsedInEditor is true: particles simulate in the editor viewport for
    /// live preview (SystemsManager's <c>!playModeActive && !UsedInEditor</c>
    /// gate), so there is no additional play-state check here. Registered in
    /// the gameplay band right after LifetimeSystem, before the UI band and
    /// ScriptComponentSystem.
    /// </summary>
    public class ParticleUpdateSystem : GameSystem
    {
        // A jittered lifetime below this floor is clamped up so t = age /
        // lifetime stays finite and a 0-lifetime particle still lives one
        // integration step.
        private const float MinLifetime = 1e-3f;

        private const float MinLoopPeriod = 1e-3f;

        private const float DegToRad = MathF.PI / 180f;

        // No shared Random helper exists in Engine/** yet (doc 36 §2); the
        // static instance here is the same "future shared-utility candidate"
        // pattern the noise pool uses.
        private static readonly Random Rng = new();

        // Pool per emitter component. Keys are pruned when the component is
        // disabled or its GameObject is destroyed, which also clears playback.
        private readonly Dictionary<ParticleEmitterComponent, EmitterPool> _pools = new();

        // Curve cache keyed by .curve asset path, mirroring CurveTweenSystem's
        // lazy per-path loading; missing files cache null (warn-and-skip).
        private readonly Dictionary<string, Curve?> _curveCache = new(StringComparer.Ordinal);

        // Turbulence samplers (M5, see class doc): created lazily on the
        // first strength > 0 pass, then reused forever — stateless per
        // Sample call, no per-frame allocation. Fixed seeds make the two
        // velocity-axis fields identical across runs.
        private NoiseSampler? _turbulenceX;
        private NoiseSampler? _turbulenceY;

        public override IComponentQuery RequiredComponents { get; set; }

        public ParticleUpdateSystem()
        {
            RequiredComponents = Query.Has<ParticleEmitterComponent>().And<TransformComponent>();
            UsedInEditor = true; // editor viewport preview (M3 render pairs with this)
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            PruneStalePools();

            foreach(var entity in gameObjects)
            {
                if(entity == null || !entity.isActive)
                    continue;

                var emitter = entity.GetComponent<ParticleEmitterComponent>();
                if(emitter == null || !emitter.isEnabled)
                    continue; // pruning already cleared its pool

                var transform = entity.GetComponent<TransformComponent>();
                if(transform == null)
                    continue;

                var pool = GetOrCreatePool(emitter);

                // M5 explicit control seam: Play()/Stop() requests set on
                // the component are consumed (and cleared) here because the
                // pool state lives in this system. A pending request only
                // takes effect while the component is enabled — pruning
                // clears stale flags.
                if(emitter.stopRequested)
                {
                    emitter.stopRequested = false;
                    StopPlayback(emitter, pool);
                }

                if(emitter.playRequested)
                {
                    emitter.playRequested = false;
                    StartPlayback(emitter, pool);
                }

                // Playback start: the first enabled frame (PlayOnAwake) — or
                // never for PlayOnAwake=false, which stays idle until
                // Play() is called (M5 explicit-control seam).
                if(!emitter.isPlaying)
                {
                    if(!emitter.PlayOnAwake)
                        continue;
                    StartPlayback(emitter, pool);
                }

                // T3 scrub seam: applies the requested clock position to the
                // emitter clock and the burst-schedule bookkeeping. Runs
                // after the playback-start gate (so a first-frame start does
                // not wipe the seek) and before the pause gate (so a paused
                // emitter can be scrubbed — the main preview use case). An
                // idle PlayOnAwake=false emitter keeps the request pending
                // until Play() starts it; pruning clears stale requests.
                if(emitter.scrubRequested)
                {
                    emitter.scrubRequested = false;
                    SeekPlayback(emitter, pool);
                }

                // T3 pause: the whole simulation pass holds — the clock,
                // emission and integration freeze while the pool keeps its
                // live particles, so the render system keeps drawing the
                // frozen frame (playback/pause/scrub controls, doc 37 T3).
                if(emitter.isPaused)
                    continue;

                var context = ContextScene?.Context;

                AdvancePlayback(emitter, pool, deltaTime, transform);
                SpawnFromRate(emitter, pool, deltaTime, transform);
                Integrate(emitter, pool, transform, deltaTime, context);
                BuildBatch(emitter, pool, transform, context);
            }
        }

        /// <summary>
        /// World-space draw batch for <paramref name="emitter"/>. Returns
        /// false when the emitter has no live particles (idle, disabled or
        /// destroyed). The arrays are frame-reused buffers owned by the
        /// update system — consumers must finish drawing within the same
        /// frame and must never mutate or retain them.
        /// </summary>
        public bool TryGetParticleBatch(ParticleEmitterComponent emitter, out ParticleBatchData batch)
        {
            batch = default;
            if(emitter == null || !_pools.TryGetValue(emitter, out var pool) || pool.OutputCount == 0)
                return false;

            batch = new ParticleBatchData(pool.OutPositions, pool.OutSizes, pool.OutRotations, pool.OutColors, pool.OutputCount);
            return true;
        }

        /// <summary>Live (not yet expired) particle count for the emitter; 0 when idle.</summary>
        public int GetLiveParticleCount(ParticleEmitterComponent emitter)
        {
            return emitter != null && _pools.TryGetValue(emitter, out var pool) ? pool.Count : 0;
        }

        // --- Curve plumbing -------------------------------------------------

        /// <summary>
        /// Test/diagnostic seam (Engine.Tests has InternalsVisibleTo): seed
        /// the per-path curve cache directly so curve-sampling tests do not
        /// need a mounted project with real .curve files.
        /// </summary>
        internal void SetCurveForTesting(string path, Curve? curve) => _curveCache[path] = curve;

        /// <summary>
        /// Internal test seam: samples an over-lifetime curve at
        /// <paramref name="t"/> (clamped 0..1), returning
        /// <paramref name="fallback"/> when the curve slot is disabled/empty.
        /// </summary>
        internal static float SampleCurve(Curve? curve, float t, float fallback)
        {
            if(curve == null || curve.Keyframes.Count == 0)
                return fallback;

            return curve.Evaluate(Math.Clamp(t, 0f, 1f));
        }

        private Curve? GetOrLoadCurve(string? path, IEngineContext? context)
        {
            if(string.IsNullOrWhiteSpace(path))
                return null;

            if(_curveCache.TryGetValue(path, out var cached))
                return cached;

            // Same warn-and-skip contract as CurveTweenComponent: a stale or
            // missing .curve reference disables that over-lifetime slot.
            var curve = Curve.TryLoad(path, context);
            _curveCache[path] = curve;
            return curve;
        }

        // --- Pool lifecycle ---------------------------------------------------

        private EmitterPool GetOrCreatePool(ParticleEmitterComponent emitter)
        {
            if(!_pools.TryGetValue(emitter, out var pool))
            {
                pool = new EmitterPool();
                _pools.Add(emitter, pool);
            }

            return pool;
        }

        /// <summary>
        /// Disable/destroy clears the emitter's pool and playback state; the
        /// next enable starts playback over (PlayOnAwake, or an explicit
        /// Play() request from the M5 seam). Pending Play()/Stop() requests
        /// are cleared too: they only take effect while the component is
        /// enabled. Destroyed GameObjects are detected with the same
        /// <c>_isDestroyed</c> flag LifetimeSystem uses.
        /// </summary>
        private void PruneStalePools()
        {
            foreach(var kvp in _pools)
            {
                var emitter = kvp.Key;
                var owner = emitter.gameObject;
                if(owner != null && !owner._isDestroyed && emitter.isEnabled)
                    continue;

                emitter.isPlaying = false;
                emitter.playbackTime = 0f;
                emitter.emissionAccumulator = 0f;
                emitter.playRequested = false;
                emitter.stopRequested = false;
                emitter.isPaused = false;
                emitter.scrubRequested = false;
                emitter.scrubTargetTime = 0f;
                _pools.Remove(emitter);
            }
        }

        private static void StartPlayback(ParticleEmitterComponent emitter, EmitterPool pool)
        {
            emitter.isPlaying = true;
            emitter.playbackTime = 0f;
            emitter.emissionAccumulator = 0f;
            pool.Count = 0; // playback restart is a full pool clear
            pool.OutputCount = 0;
            // -1 so a burst authored at Time=0 fires on the first frame.
            pool.PrevPlaybackTime = -1f;
        }

        /// <summary>
        /// M5 Stop() seam: back to idle — pool cleared, playback and burst
        /// schedule reset so the next Play()/enable replays from scratch.
        /// </summary>
        private static void StopPlayback(ParticleEmitterComponent emitter, EmitterPool pool)
        {
            emitter.isPlaying = false;
            emitter.playbackTime = 0f;
            emitter.emissionAccumulator = 0f;
            emitter.isPaused = false;
            emitter.scrubTargetTime = 0f;
            pool.Count = 0;
            pool.OutputCount = 0;
            pool.PrevPlaybackTime = -1f;
        }

        /// <summary>
        /// T3 scrub seam: moves the emitter clock to the requested time
        /// without touching the live pool. Looping emitters wrap the target
        /// into the current cycle; one-shots clamp at the period.
        /// PrevPlaybackTime follows the seek, so the next advance's burst
        /// window starts AT the scrub point: bursts between the old position
        /// and the target never fire, and resuming plays the schedule
        /// onward from there (no burst storm). The accumulator resets so
        /// the rate flow restarts cleanly at the new clock. Existing
        /// particles keep aging — scrub moves the emission clock, it does
        /// not resimulate per-particle state (doc 37 T3).
        /// </summary>
        private static void SeekPlayback(ParticleEmitterComponent emitter, EmitterPool pool)
        {
            float period = LoopPeriod(emitter);
            float target = emitter.scrubTargetTime;
            emitter.scrubTargetTime = 0f;
            if(emitter.Looping)
                target %= period;
            else
                target = MathF.Min(target, period);

            emitter.playbackTime = target;
            pool.PrevPlaybackTime = target;
            emitter.emissionAccumulator = 0f;
        }

        // --- Emission ---------------------------------------------------------

        /// <summary>
        /// Loop period (see class doc): max(last burst Time, StartLifetime).
        /// </summary>
        private static float LoopPeriod(ParticleEmitterComponent emitter)
        {
            float lastBurst = 0f;
            foreach(var burst in emitter.Bursts)
            {
                if(burst.Time > lastBurst)
                    lastBurst = burst.Time;
            }

            return MathF.Max(lastBurst, MathF.Max(emitter.StartLifetime, MinLoopPeriod));
        }

        /// <summary>
        /// Advances playback and fires bursts whose Time was crossed this
        /// frame. Burst detection compares the previous playback time against
        /// the new one on the PRE-wrap timeline of the current cycle, so a
        /// burst authored at Time == loop period fires exactly at the wrap.
        /// After detection, Looping wraps playback at the period (bursts
        /// replay each cycle) and non-looping clamps at it.
        /// </summary>
        private void AdvancePlayback(ParticleEmitterComponent emitter, EmitterPool pool, float deltaTime, TransformComponent transform)
        {
            float period = LoopPeriod(emitter);
            float previous = pool.PrevPlaybackTime;
            float current = emitter.playbackTime + deltaTime;

            foreach(var burst in emitter.Bursts)
            {
                if(burst.Count > 0 && burst.Time > previous && burst.Time <= current)
                    Spawn(emitter, pool, transform, burst.Count);
            }

            if(emitter.Looping && current >= period)
            {
                // New cycle: replay the burst schedule from the top.
                current %= period;
                previous = -1f;
            }
            else if(!emitter.Looping && current >= period)
            {
                // One-shot playback clamps at the period; bursts beyond it
                // never fire and the rate flow stops (see SpawnFromRate).
                current = period;
            }

            emitter.playbackTime = current;
            pool.PrevPlaybackTime = current;
        }

        private void SpawnFromRate(ParticleEmitterComponent emitter, EmitterPool pool, float deltaTime, TransformComponent transform)
        {
            // Non-looping rate flow stops once playback reaches the period.
            if(!emitter.Looping && emitter.playbackTime >= LoopPeriod(emitter) - MinLoopPeriod)
                return;

            emitter.emissionAccumulator += emitter.RateOverTime * deltaTime;
            int count = (int)emitter.emissionAccumulator;
            if(count <= 0)
                return;

            emitter.emissionAccumulator -= count;
            Spawn(emitter, pool, transform, count);
        }

        /// <summary>
        /// Spawns up to <paramref name="count"/> particles, dropping the
        /// remainder beyond <see cref="ParticleEmitterComponent.MaxParticles"/>.
        /// </summary>
        private void Spawn(ParticleEmitterComponent emitter, EmitterPool pool, TransformComponent transform, int count)
        {
            int cap = Math.Max(1, emitter.MaxParticles);
            count = Math.Min(count, cap - pool.Count);
            if(count <= 0)
                return; // MaxParticles hard cap reached: extra spawns are dropped

            pool.EnsureCapacity(pool.Count + count, cap);

            Vector2 origin = transform.WorldPosition;
            float emitterRotation = transform.Rotation;

            for(int i = 0; i < count; i++)
            {
                int index = pool.Count++;
                Vector2 localSpawn = SampleSpawnPosition(emitter);

                pool.Age[index] = 0f;
                pool.Lifetime[index] = MathF.Max(Jitter(emitter.StartLifetime, emitter.StartLifetimeRandomness), MinLifetime);
                pool.StartSpeed[index] = MathF.Max(0f, Jitter(emitter.StartSpeed, emitter.StartSpeedRandomness));
                pool.Size[index] = MathF.Max(0f, Jitter(emitter.StartSize, emitter.StartSizeRandomness));
                // StartRotation is authored in degrees; particles carry radians.
                pool.Rotation[index] = Jitter(emitter.StartRotation, emitter.StartRotationRandomness) * DegToRad;
                pool.Color[index] = JitterColor(emitter.StartColor, emitter.StartColorRandomness);

                // Velocity direction = emitter +X axis; the emission shape
                // affects the spawn position only.
                Vector2 direction = new Vector2(pool.StartSpeed[index], 0f);
                if(emitter.SimulationSpace == ParticleSimulationSpace.World)
                {
                    pool.Position[index] = origin + Rotate(localSpawn, emitterRotation);
                    pool.Velocity[index] = Rotate(direction, emitterRotation);
                }
                else
                {
                    // Local: store the offset from the emitter origin and the
                    // velocity in emitter-local axes.
                    pool.Position[index] = localSpawn;
                    pool.Velocity[index] = direction;
                }
            }
        }

        /// <summary>
        /// Spawn position in emitter-local axes (documented per shape in the
        /// enum). Circle is uniform over the disc area (sqrt radius sample).
        /// </summary>
        private Vector2 SampleSpawnPosition(ParticleEmitterComponent emitter)
        {
            Vector2 extents = emitter.ShapeExtents;
            switch(emitter.EmissionShape)
            {
                case ParticleEmissionShape.Box:
                    return new Vector2(RandSigned() * extents.X, RandSigned() * extents.Y);

                case ParticleEmissionShape.Circle:
                {
                    float radius = MathF.Sqrt(Math.Abs(RandSigned())) * extents.X;
                    float angle = (float)(Rng.NextDouble() * Math.PI * 2.0);
                    return new Vector2(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
                }

                case ParticleEmissionShape.Edge:
                    return new Vector2(RandSigned() * extents.X, 0f);

                default: // Point
                    return Vector2.Zero;
            }
        }

        // --- Integration + per-particle curves ---------------------------------

        private void Integrate(ParticleEmitterComponent emitter, EmitterPool pool, TransformComponent transform, float deltaTime, IEngineContext? context)
        {
            Curve? speedCurve = GetOrLoadCurve(emitter.SpeedCurvePath, context);
            Curve? gravityCurve = GetOrLoadCurve(emitter.GravityCurvePath, context);

            float gravityModifier = emitter.GravityModifier;
            bool world = emitter.SimulationSpace == ParticleSimulationSpace.World;
            float emitterRotation = transform.Rotation;

            // Turbulence (M5): strength 0 skips the samplers entirely —
            // exactly the pre-M5 pass (no sampling, no allocation). The
            // samplers are created once and reused (class doc).
            float turbulenceStrength = emitter.TurbulenceStrength;
            NoiseSampler? turbulenceX = null;
            NoiseSampler? turbulenceY = null;
            if(turbulenceStrength > 0f)
            {
                if(_turbulenceX == null)
                {
                    _turbulenceX = NoiseFactory.Create(NoiseType.OpenSimplex2, seed: 0, frequency: 0.05f);
                    _turbulenceY = NoiseFactory.Create(NoiseType.OpenSimplex2, seed: 1, frequency: 0.05f);
                }

                turbulenceX = _turbulenceX;
                turbulenceY = _turbulenceY;
            }

            // MonoGame screen coordinates are +Y down, so world down is +Y.
            // In Local space gravity is rotated into the emitter's local frame.
            Vector2 down = world ? new Vector2(0f, 1f) : Rotate(new Vector2(0f, 1f), -emitterRotation);

            int i = 0;
            while(i < pool.Count)
            {
                float age = pool.Age[i] + deltaTime;
                if(age >= pool.Lifetime[i])
                {
                    // Death compaction: swap the tail into this slot and
                    // re-process it (the tail has not been integrated yet).
                    pool.Count--;
                    pool.SwapWithTail(i);
                    continue;
                }

                pool.Age[i] = age;
                float t = age / pool.Lifetime[i]; // 0..1 by construction

                if(gravityModifier != 0f)
                    pool.Velocity[i] += down * (gravityModifier * SampleCurve(gravityCurve, t, 1f) * deltaTime);

                if(speedCurve != null)
                {
                    // Speed-over-lifetime defines the magnitude from the
                    // stored (jittered) start speed; the current direction —
                    // gravity bend included — is preserved.
                    float speed = pool.StartSpeed[i] * SampleCurve(speedCurve, t, 1f);
                    Vector2 velocity = pool.Velocity[i];
                    float lengthSq = velocity.LengthSquared();
                    if(lengthSq > 1e-8f)
                        pool.Velocity[i] = velocity * (speed / MathF.Sqrt(lengthSq));
                }

                if(turbulenceX != null && turbulenceY != null)
                {
                    // Turbulence is applied AFTER the speed curve on
                    // purpose: the curve pins the authored magnitude, so a
                    // perturbation before it would be renormalized away.
                    // Two independent seeded fields drive the X/Y velocity
                    // components, sampled at the particle's simulation-space
                    // position (Local: emitter-relative offset; World: world
                    // position) so the swirl pattern is fixed in that space.
                    // Acceleration semantics (class doc): the kick scales
                    // with deltaTime and compounds like gravity. With
                    // strength 0 this branch is never reached, keeping the
                    // trajectory byte-identical to the pre-M5 pass.
                    Vector2 kick = new(
                        turbulenceX.Sample(pool.Position[i].X, pool.Position[i].Y),
                        turbulenceY.Sample(pool.Position[i].X, pool.Position[i].Y));
                    pool.Velocity[i] += kick * (turbulenceStrength * deltaTime);
                }

                pool.Position[i] += pool.Velocity[i] * deltaTime;
                i++;
            }
        }

        // --- Batch output (world space for the render system) -------------------

        private void BuildBatch(ParticleEmitterComponent emitter, EmitterPool pool, TransformComponent transform, IEngineContext? context)
        {
            if(pool.Count == 0)
            {
                pool.OutputCount = 0;
                return;
            }

            pool.EnsureOutputCapacity(pool.Count);

            Curve? sizeCurve = GetOrLoadCurve(emitter.SizeCurvePath, context);
            Curve? rotationCurve = GetOrLoadCurve(emitter.RotationCurvePath, context);
            Curve? colorCurve = GetOrLoadCurve(emitter.ColorCurvePath, context);

            bool local = emitter.SimulationSpace == ParticleSimulationSpace.Local;
            Vector2 origin = transform.WorldPosition;
            float emitterRotation = transform.Rotation;

            for(int i = 0; i < pool.Count; i++)
            {
                float t = pool.Age[i] / pool.Lifetime[i]; // 0..1 by construction

                // The render system only ever sees world-space positions:
                // Local resolves the stored offset through the emitter
                // transform (position + rotation; scale/hierarchy ignored in M2).
                pool.OutPositions[i] = local
                    ? origin + Rotate(pool.Position[i], emitterRotation)
                    : pool.Position[i];

                // Size curve MULTIPLIES the start size.
                pool.OutSizes[i] = pool.Size[i] * SampleCurve(sizeCurve, t, 1f);

                // Rotation curve sample ADDS radians to the start rotation.
                pool.OutRotations[i] = pool.Rotation[i] + SampleCurve(rotationCurve, t, 0f);

                // Color curve sample MULTIPLIES the start color per RGBA
                // channel (a 1→0 alpha curve is fade-out).
                float colorScale = SampleCurve(colorCurve, t, 1f);
                Vector4 color = pool.Color[i] * colorScale;
                pool.OutColors[i] = new Color(
                    Math.Clamp(color.X, 0f, 1f),
                    Math.Clamp(color.Y, 0f, 1f),
                    Math.Clamp(color.Z, 0f, 1f),
                    Math.Clamp(color.W, 0f, 1f));
            }

            pool.OutputCount = pool.Count;
        }

        // --- Randomness + math helpers ------------------------------------------

        /// <summary>Uniform float in [-1, 1].</summary>
        private float RandSigned() => (float)(Rng.NextDouble() * 2.0 - 1.0);

        /// <summary>
        /// Start-property randomness (documented in the class doc):
        /// <c>value = base * (1 + randomness * (rand*2 - 1))</c>; randomness
        /// 0 is exact (no RNG cost).
        /// </summary>
        private float Jitter(float baseValue, float randomness)
        {
            if(randomness <= 0f)
                return baseValue;

            return baseValue * (1f + randomness * RandSigned());
        }

        /// <summary>Per-channel RGBA jitter of the same formula, clamped to 0..1.</summary>
        private Vector4 JitterColor(Vector4 color, float randomness)
        {
            if(randomness <= 0f)
                return color;

            return new Vector4(
                Math.Clamp(color.X * (1f + randomness * RandSigned()), 0f, 1f),
                Math.Clamp(color.Y * (1f + randomness * RandSigned()), 0f, 1f),
                Math.Clamp(color.Z * (1f + randomness * RandSigned()), 0f, 1f),
                Math.Clamp(color.W * (1f + randomness * RandSigned()), 0f, 1f));
        }

        /// <summary>2D rotation by <paramref name="radians"/> (screen coords: positive is clockwise visually).</summary>
        private static Vector2 Rotate(Vector2 value, float radians)
        {
            float sin = MathF.Sin(radians);
            float cos = MathF.Cos(radians);
            return new Vector2(
                value.X * cos - value.Y * sin,
                value.X * sin + value.Y * cos);
        }

        /// <summary>
        /// Pooled struct-of-arrays store for one emitter. Arrays grow
        /// geometrically up to MaxParticles; death compaction swaps the tail
        /// into freed slots, so no per-frame allocation ever happens.
        /// </summary>
        private sealed class EmitterPool
        {
            // Simulation-space state: World stores absolute world position /
            // velocity; Local stores the offset from the emitter origin and
            // the velocity in emitter-local axes.
            public Vector2[] Position = Array.Empty<Vector2>();
            public Vector2[] Velocity = Array.Empty<Vector2>();
            public float[] Age = Array.Empty<float>();
            public float[] Lifetime = Array.Empty<float>();

            // Jittered start values the over-lifetime curves recompute from.
            public float[] StartSpeed = Array.Empty<float>();
            public float[] Size = Array.Empty<float>();
            public float[] Rotation = Array.Empty<float>(); // radians
            public Vector4[] Color = Array.Empty<Vector4>(); // 0..1 RGBA

            public int Count;

            // Frame-reused batch output (ParticleBatchData backing buffers).
            public Vector2[] OutPositions = Array.Empty<Vector2>();
            public float[] OutSizes = Array.Empty<float>();
            public float[] OutRotations = Array.Empty<float>();
            public Color[] OutColors = Array.Empty<Color>();
            public int OutputCount;

            // Playback bookkeeping for the burst schedule (previous playback
            // time inside the current cycle; -1 = fresh cycle).
            public float PrevPlaybackTime = -1f;

            public void EnsureCapacity(int minimum, int hardCap)
            {
                minimum = Math.Min(minimum, hardCap);
                if(Position.Length >= minimum)
                    return;

                int next = Math.Min(Math.Max(Position.Length == 0 ? 32 : Position.Length * 2, minimum), hardCap);
                Array.Resize(ref Position, next);
                Array.Resize(ref Velocity, next);
                Array.Resize(ref Age, next);
                Array.Resize(ref Lifetime, next);
                Array.Resize(ref StartSpeed, next);
                Array.Resize(ref Size, next);
                Array.Resize(ref Rotation, next);
                Array.Resize(ref Color, next);
            }

            public void EnsureOutputCapacity(int minimum)
            {
                if(OutPositions.Length >= minimum)
                    return;

                int next = Math.Max(OutPositions.Length == 0 ? 32 : OutPositions.Length * 2, minimum);
                Array.Resize(ref OutPositions, next);
                Array.Resize(ref OutSizes, next);
                Array.Resize(ref OutRotations, next);
                Array.Resize(ref OutColors, next);
            }

            /// <summary>Moves the tail element into <paramref name="index"/>; the caller owns the Count decrement.</summary>
            public void SwapWithTail(int index)
            {
                int tail = Count;
                if(tail == index)
                    return;

                Position[index] = Position[tail];
                Velocity[index] = Velocity[tail];
                Age[index] = Age[tail];
                Lifetime[index] = Lifetime[tail];
                StartSpeed[index] = StartSpeed[tail];
                Size[index] = Size[tail];
                Rotation[index] = Rotation[tail];
                Color[index] = Color[tail];
            }
        }
    }
}
