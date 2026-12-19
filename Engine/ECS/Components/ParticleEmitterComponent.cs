using Engine.Core.ECS.Attributes;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using Curve = Engine.Core.Runtime.Curve; // Disambiguate from MonoGame's Curve

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Shape the particle update system samples spawn positions from.
    /// <see cref="ShapeExtents"/> scales the non-point shapes (box/circle
    /// radius, edge half-length) in local space.
    /// </summary>
    public enum ParticleEmissionShape
    {
        /// <summary>All particles spawn at the entity origin.</summary>
        Point,

        /// <summary>Particles spawn in an axis-aligned area of ShapeExtents size.</summary>
        Box,

        /// <summary>Particles spawn on/in a disc of ShapeExtents.X radius.</summary>
        Circle,

        /// <summary>Particles spawn along a segment of ShapeExtents.X half-length.</summary>
        Edge
    }

    /// <summary>Coordinate space particles simulate in.</summary>
    public enum ParticleSimulationSpace
    {
        /// <summary>Particles follow the emitter when the entity moves.</summary>
        Local,

        /// <summary>Particles stay where they spawned in world space.</summary>
        World
    }

    /// <summary>Blend state the particle render batch groups emitters by.</summary>
    public enum ParticleBlendMode
    {
        /// <summary>Standard alpha blending (smoke, debris).</summary>
        Alpha,

        /// <summary>Additive blending (sparks, glows).</summary>
        Additive
    }

    /// <summary>
    /// One scheduled emission burst: <see cref="Count"/> particles spawn at
    /// <see cref="Time"/> seconds into playback (on top of the rate flow).
    /// Plain public fields so inspector entries render as two named slots.
    /// </summary>
    public struct ParticleBurst
    {
        /// <summary>Seconds into playback when the burst fires.</summary>
        public float Time;

        /// <summary>Number of particles the burst spawns.</summary>
        public int Count;

        public ParticleBurst(float time, int count)
        {
            Time = time;
            Count = count;
        }
    }

    /// <summary>
    /// CPU particle emitter: pure authoring data following the SpriteComponent
    /// conventions. Live particle state is NEVER on the component — the update
    /// system owns the pooled simulation, so scene save/load never sees
    /// simulation state and enable/disable/stop is pool clearing. Over-lifetime
    /// behavior references <c>.curve</c> assets (empty path = disabled), the
    /// renderer mirrors the sprite draw-layer contract, and runtime-only GPU /
    /// playback fields are <c>[HideInInspector]</c> + <c>[IgnoreAttribute]</c>
    /// so the serializer never touches them.
    /// </summary>
    public class ParticleEmitterComponent : GameComponent
    {
        private string? _texturePath;
        private string? _sizeCurvePath;
        private string? _speedCurvePath;
        private string? _rotationCurvePath;
        private string? _colorCurvePath;
        private string? _gravityCurvePath;

        // TRAP: same GPU-resource rule as SpriteComponent.Texture — Texture2D
        // is a volatile GPU resource and must never be serialized. Ignored
        // completely; TexturePath reconstructs it during asset loading (the
        // render system's load pass, M3). Unset path draws the shared 1x1
        // white fallback.
        [HideInInspector]
        [IgnoreAttribute]
        public Texture2D? Texture { get; set; }

        [Header("Emission")]
        // Particles per second spawned continuously by the update system.
        [Range(0f, 10000f, 1f)]
        public float RateOverTime { get; set; } = 10f;

        // Scheduled bursts on top of the rate flow; fires once per playback.
        public List<ParticleBurst> Bursts { get; set; } = new();

        [EnumButtons]
        public ParticleEmissionShape EmissionShape { get; set; } = ParticleEmissionShape.Point;

        // Box size / circle radius / edge half-length in local units.
        [VectorLabels("X", "Y")]
        public Vector2 ShapeExtents { get; set; } = Vector2.One;

        // Hard cap per emitter: the update system's pool never grows past it.
        [Range(1, 100000, 1)]
        public int MaxParticles { get; set; } = 1000;

        [Header("Start Properties")]
        // Lifetime in seconds; below the Min the particle dies on spawn.
        [Range(0.01f, 600f, 0.05f)]
        [Precision(2)]
        public float StartLifetime { get; set; } = 5f;

        // Initial speed in units/second along the spawn direction.
        [Range(0f, 10000f, 0.1f)]
        [Precision(2)]
        public float StartSpeed { get; set; } = 5f;

        // Uniform render size in units (squared scale at draw time).
        [Range(0.01f, 512f, 0.01f)]
        [Precision(2)]
        public float StartSize { get; set; } = 1f;

        // Initial rotation in degrees.
        [Range(-3600f, 3600f, 1f)]
        public float StartRotation { get; set; } = 0f;

        /// <summary>Start tint (0-1 RGBA; A is the start opacity).</summary>
        [ColorPicker]
        public Vector4 StartColor { get; set; } = Vector4.One;

        // 0-1 scalars: a value of 1 re-rolls each start property uniformly
        // across its full range per particle; 0 disables the variation.
        [Header("Randomness")]
        [Range(0f, 1f, 0.01f)]
        [Precision(2)]
        public float StartLifetimeRandomness { get; set; } = 0f;

        [Range(0f, 1f, 0.01f)]
        [Precision(2)]
        public float StartSpeedRandomness { get; set; } = 0f;

        [Range(0f, 1f, 0.01f)]
        [Precision(2)]
        public float StartSizeRandomness { get; set; } = 0f;

        [Range(0f, 1f, 0.01f)]
        [Precision(2)]
        public float StartRotationRandomness { get; set; } = 0f;

        [Range(0f, 1f, 0.01f)]
        [Precision(2)]
        public float StartColorRandomness { get; set; } = 0f;

        // Over-lifetime curve references (.curve asset keys; empty = the
        // start value holds for the particle's whole lifetime). Sampled at
        // age/lifetime by the update system.
        [Header("Over Lifetime")]
        [AssetRef(typeof(Curve))]
        public string? SizeCurvePath
        {
            get => _sizeCurvePath;
            set => _sizeCurvePath = value;
        }

        [AssetRef(typeof(Curve))]
        public string? SpeedCurvePath
        {
            get => _speedCurvePath;
            set => _speedCurvePath = value;
        }

        [AssetRef(typeof(Curve))]
        public string? RotationCurvePath
        {
            get => _rotationCurvePath;
            set => _rotationCurvePath = value;
        }

        [AssetRef(typeof(Curve))]
        public string? ColorCurvePath
        {
            get => _colorCurvePath;
            set => _colorCurvePath = value;
        }

        // Gravity scale over lifetime; the flat GravityModifier multiplies in.
        [AssetRef(typeof(Curve))]
        public string? GravityCurvePath
        {
            get => _gravityCurvePath;
            set => _gravityCurvePath = value;
        }

        [Header("Behavior")]
        // Restart emission from t=0 after the last burst/loop completes.
        public bool Looping { get; set; } = true;

        // The update system starts playback the first time the component is
        // enabled; emitters without it stay idle until played explicitly.
        public bool PlayOnAwake { get; set; } = true;

        [EnumButtons]
        public ParticleSimulationSpace SimulationSpace { get; set; } = ParticleSimulationSpace.Local;

        // Constant gravity scale (units/second^2) applied on top of
        // GravityCurvePath; 0 disables gravity entirely.
        [Range(-100f, 100f, 0.1f)]
        [Precision(2)]
        public float GravityModifier { get; set; } = 0f;

        // Curl-noise strength; 0 disables noise sampling (no noise cost).
        [Range(0f, 100f, 0.05f)]
        [Precision(2)]
        public float TurbulenceStrength { get; set; } = 0f;

        [EnumButtons]
        public ParticleBlendMode BlendMode { get; set; } = ParticleBlendMode.Alpha;

        [Header("Renderer")]
        // TRAP: Texture2D is a volatile GPU resource — never serialize it.
        // We ignore it completely and rely on TexturePath to reconstruct it
        // during asset loading. Empty path = shared 1x1 white fallback.
        [AssetRef(typeof(Texture2D))]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? TexturePath
        {
            get => _texturePath;
            set
            {
                _texturePath = value;
                isTextureLoaded = false;
                // Load-gating: a changed texture key must force the next
                // load pass to run even though the version comparison is
                // content-agnostic.
                MarkLoadVersionDirty();
                // Clearing/changing the path drops the stale GPU texture;
                // the next load pass repopulates it (or the white fallback
                // draws).
                Texture = null;
            }
        }

        [EnumButtons]
        public DrawLayer SortingLayer { get; set; } = DrawLayer.Default;

        // MonoGame depth sorting requires a float between 0.0f and 1.0f
        [Range(0, 1, 0.01f)]
        [Precision(2)]
        public float LayerDepth { get; set; } = 0.0f;

        [IgnoreAttribute]
        public bool isTextureLoaded { get; set; } = false;

        // Runtime-only playback bookkeeping: rebuilt by the update system
        // (playing starts per PlayOnAwake/Play, time resets on load), never
        // serialized. Explicitly ignored so the serializer never warns.
        [HideInInspector]
        [IgnoreAttribute]
        public bool isPlaying { get; set; } = false;

        [HideInInspector]
        [IgnoreAttribute]
        public float playbackTime { get; set; } = 0f;

        // Leftover fractional particles from the rate flow, carried between
        // frames by the update system's emission accumulator.
        [HideInInspector]
        [IgnoreAttribute]
        public float emissionAccumulator { get; set; } = 0f;

        // M5 explicit-control seam: Play()/Stop() below set these runtime
        // request flags; ParticleUpdateSystem consumes (and clears) them on
        // its next update pass because the pool state lives there. Runtime
        // only — never serialized, same rule as isPlaying.
        [HideInInspector]
        [IgnoreAttribute]
        public bool playRequested { get; internal set; }

        [HideInInspector]
        [IgnoreAttribute]
        public bool stopRequested { get; internal set; }

        // T3 preview seam (doc 37): paused freezes the simulation pass —
        // playback, emission and integration all hold while the pool keeps
        // its live state, so the preview shows a frozen frame. Runtime only;
        // cleared by Play()/Stop(), disable/destroy (pool pruning) and never
        // serialized.
        [HideInInspector]
        [IgnoreAttribute]
        public bool isPaused { get; internal set; } = false;

        // Scrub request (same consume-on-next-pass seam): the target time
        // rides the component; the update system applies it to the emitter
        // clock AND its burst-schedule bookkeeping (PrevPlaybackTime lives
        // in the pool), so scrubbing never fires a burst storm.
        [HideInInspector]
        [IgnoreAttribute]
        public bool scrubRequested { get; internal set; }

        [HideInInspector]
        [IgnoreAttribute]
        public float scrubTargetTime { get; internal set; }

        /// <summary>
        /// Requests a full playback restart (playback 0, accumulator 0, pool
        /// cleared, bursts re-fire from the top of the cycle) on the update
        /// system's next pass. Starts PlayOnAwake=false emitters and
        /// restarts playing ones; also clears <see cref="isPaused"/> (Play
        /// is a fresh restart). No-op if the component is disabled when
        /// the system next runs (pending requests are pruned).
        /// </summary>
        public void Play()
        {
            playRequested = true;
            isPaused = false;
        }

        /// <summary>
        /// Requests the emitter return to idle (pool cleared, playback
        /// reset, pause cleared) on the update system's next pass.
        /// </summary>
        public void Stop()
        {
            stopRequested = true;
            isPaused = false;
        }

        /// <summary>
        /// Freezes the simulation on the update system's next pass: the
        /// emitter clock, emission and integration all hold while the pool
        /// keeps its live particles. Consumed by <see cref="Resume"/>, a
        /// subsequent Play()/Stop(), or a disable/enable cycle.
        /// </summary>
        public void Pause() => isPaused = true;

        /// <summary>Lifts a <see cref="Pause"/>; simulation continues from the held clock.</summary>
        public void Resume() => isPaused = false;

        /// <summary>
        /// Seeks the emitter clock to <paramref name="time"/> seconds on the
        /// update system's next pass (the main use is dragging a scrub
        /// slider while paused). The clock wraps into the loop cycle for
        /// looping emitters and clamps at the period for one-shots; bursts
        /// between the old clock position and the target never fire. Live
        /// particles are NOT resimulated — per-particle age is incremental
        /// state, so scrub only moves the emission clock.
        /// </summary>
        public void Scrub(float time)
        {
            scrubTargetTime = MathF.Max(0f, time);
            scrubRequested = true;
        }

        // Bumps the owning scene's load version (SystemsManager.ContentLoadVersion)
        // so the render system's load pass re-runs. No-op when the component
        // is not attached to a scene yet (pre-attach construction /
        // deserialization) — the AddComponent registration bump covers that.
        private void MarkLoadVersionDirty()
        {
            gameObject?.ContextScene?.Systems?.MarkContentLoadDirty();
        }
    }
}
