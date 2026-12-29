#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;

/// <summary>
/// Named particle hook for gameplay scripts (enemy deaths, muzzle flashes,
/// impact sparks, dust, pickup sparkles, spawn portals). Emitter textures are
/// individual files under <c>Content/Assets/Textures/particles/</c> (muzzle_flash,
/// spark, smoke_puff, flash_circle, dust, fire; never the <c>particles</c> sheet).
/// <para>
/// Architecture notes (phase 3):
/// - Every effect sub-emitter is its own scene entity because the engine keeps
///   one <see cref="ParticleEmitterComponent"/> per GameObject (the component
///   dictionary is keyed by exact type). A "rig" is a small group of emitter
///   entities that share a position/rotation; the engine's ParticleUpdateSystem
///   ticks them reactively (OnComponentAdded feeds the system entity cache), so
///   no manual ticking is needed for the particle simulation itself.
/// - One-shot effects (death explosions, muzzle flash, impact sparks) pool a
///   few rigs per effect key and re-trigger them round-robin via
///   <see cref="ParticleEmitterComponent.Play"/> (full playback restart, pool
///   clear). Allocation-light: rigs are built once per scene, reused forever.
///   Rig entities carry <c>PlayOnAwake=false</c>, <c>Looping=false</c>,
///   rate 0 — pure burst playback.
/// - Persistent loopers (dust trail, pickup sparkles, spawn portals) are
///   rate-driven <c>Looping=true</c> emitters created lazily and detached on
///   the corresponding gameplay event.
/// - Velocity direction is the emitter's +X axis rotated by the entity's
///   TransformComponent.Rotation (radians) in World simulation space, so
///   radial plumes are built as several directionally-rotated sub-emitters per
///   rig; Spawn re-rolls the rig's base angle per trigger for variety.
/// - Texture gating mirrors ArenaSounds: an emitter is only created when its
///   built XNB exists (<see cref="ArenaRuntimeUtil.BuiltAssetExists"/>), so an
///   unbuilt project stays invisible instead of drawing white fallback blobs.
/// </para>
/// </summary>
internal static class ArenaParticles
{
    // Known emitter keys used by the databases' DeathParticles strings.
    public const string DeathExplosionSmall = "death_explosion_small";
    public const string DeathExplosionLarge = "death_explosion_large";

    // Additional semantic keys wired by the gameplay hooks.
    public const string MuzzleFlashKey = "muzzle_flash";
    public const string ImpactSparksKey = "impact_sparks";

    // --- Emitter texture keys (relative to Content/Assets/Textures/) ---
    private const string TexMuzzleFlash = "particles/muzzle_flash";
    private const string TexSpark = "particles/spark";
    private const string TexSmokePuff = "particles/smoke_puff";
    private const string TexFlashCircle = "particles/flash_circle";
    private const string TexDust = "particles/dust";
    private const string TexFire = "particles/fire";

    // --- One-shot rig pools -----------------------------------------------

    /// <summary>One-shot rigs per effect key, round-robin re-triggered.</summary>
    private static readonly Dictionary<string, List<List<GameObject>>> _rigPools = new();
    private static readonly Dictionary<string, int> _rigCursors = new();

    /// <summary>Lazy one-shot rig build flags (log suppression: one line per key).</summary>
    private static readonly HashSet<string> _suppressLogged = new();

    // --- Persistent looper state -------------------------------------------

    private static readonly Dictionary<ArenaPickupComponent, GameObject> _pickupSparkles = new();
    private static readonly Dictionary<string, List<GameObject>> _portals = new();
    private static GameScene? _dustScene;
    private static GameObject? _dustEntity;

    /// <summary>
    /// Spawns the named one-shot effect at the position (enemy deaths, bomber
    /// detonation). Safe to call every frame; pooled rigs are re-triggered
    /// round-robin so overlapping explosions do not stomp each other.
    /// </summary>
    public static void Spawn(GameScene? scene, string name, Vector2 position)
        => SpawnCore(scene, name, position, 0f, 0f);

    /// <summary>
    /// Directional variant: the rig's base angle (radians) plus a per-trigger
    /// jitter (radians). Muzzle flashes aim along the shot, impact sparks along
    /// the projectile's flight; explosion deaths pass no angle.
    /// </summary>
    public static void Spawn(GameScene? scene, string name, Vector2 position, float rotationRadians, float rotationJitter)
        => SpawnCore(scene, name, position, rotationRadians, rotationJitter);

    private static void SpawnCore(GameScene? scene, string name, Vector2 position, float rotationRadians, float rotationJitter)
    {
        if(scene == null || string.IsNullOrWhiteSpace(name))
            return;

        var rigs = GetOrBuildRigs(scene, name);
        if(rigs.Count == 0)
        {
            if(_suppressLogged.Add(name))
                Log.Info($"[Arena] FX '{name}' suppressed at runtime: particle textures not built yet");
            return;
        }

        var cursor = _rigCursors.TryGetValue(name, out var value) ? value : 0;
        _rigCursors[name] = (cursor + 1) % rigs.Count;
        var rig = rigs[cursor % rigs.Count];

        var angle = rotationRadians + (Random.Shared.NextSingle() * 2f - 1f) * rotationJitter;
        foreach(var entity in rig)
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var transform = entity.GetComponent<TransformComponent>();
            if(transform != null)
            {
                transform.WorldPosition = position;
                transform.Rotation = angle;
            }
            entity.GetComponent<ParticleEmitterComponent>()?.Play();
        }
        Log.Info($"[Arena] FX '{name}' @ ({position.X:0},{position.Y:0})");
    }

    /// <summary>Muzzle flash: flash quad + spark streak oriented along the aim.</summary>
    public static void SpawnMuzzleFlash(GameScene? scene, Vector2 muzzle, Vector2 aim)
    {
        if(aim.LengthSquared() < 0.001f)
            return;
        Spawn(scene, MuzzleFlashKey, muzzle, MathF.Atan2(aim.Y, aim.X), 0.12f);
    }

    // --- Player dust trail ---------------------------------------------------

    /// <summary>
    /// Positions and toggles the persistent world-space dust looper that
    /// follows the player while moving. Called from PlayerController.Tick
    /// every frame (also with moving=false on death/stop so the emitter goes
    /// quiet instead of puffing at the last position).
    /// </summary>
    public static void UpdateDustTrail(PlayerController? player, bool moving)
    {
        var scene = player?.gameObject?.ContextScene;
        if(scene == null || player == null)
            return;

        EnsureDustEntity(scene);
        if(_dustEntity == null || _dustEntity._isDestroyed)
            return;

        var transform = _dustEntity.GetComponent<TransformComponent>();
        if(transform != null)
            transform.WorldPosition = player.Position;

        var emitter = _dustEntity.GetComponent<ParticleEmitterComponent>();
        if(emitter != null)
            emitter.isEnabled = moving;
    }

    private static void EnsureDustEntity(GameScene scene)
    {
        if(_dustEntity != null && !_dustEntity._isDestroyed && ReferenceEquals(_dustScene, scene))
            return;

        _dustEntity = null;
        _dustScene = scene;
        if(!ArenaRuntimeUtil.BuiltAssetExists(scene, "Textures", TexDust))
            return;

        _dustEntity = CreateEmitterEntity(scene, "Fx_PlayerDust", DustSpec(), Vector2.Zero);
    }

    // --- Pickup station sparkle loopers -------------------------------------

    /// <summary>
    /// Creates a gentle looping sparkle on a spawned pickup (fixed stations and
    /// kill-drops alike). Removed with the pickup via
    /// <see cref="DetachPickupSparkle"/>; recreated when a station re-arms
    /// (stations spawn fresh pickups).
    /// </summary>
    public static void AttachPickupSparkle(GameScene? scene, ArenaPickupComponent pickup)
    {
        if(scene == null || pickup == null || pickup.gameObject == null || pickup.gameObject._isDestroyed)
            return;
        if(_pickupSparkles.ContainsKey(pickup))
            return;
        if(!ArenaRuntimeUtil.BuiltAssetExists(scene, "Textures", TexSpark))
            return;

        // Keying by the pickup component keeps sparkle entities unique per
        // pickup instance (two Health pickups can coexist).
        var entity = CreateEmitterEntity(
            scene,
            $"Fx_PickupSparkle_{pickup.RowName}_{_pickupSparkles.Count}",
            PickupSparkleSpec(),
            pickup.Position);
        _pickupSparkles[pickup] = entity;
    }

    /// <summary>Destroys the sparkle for a consumed/expired pickup (no-op if absent).</summary>
    public static void DetachPickupSparkle(ArenaPickupComponent pickup)
    {
        if(!_pickupSparkles.Remove(pickup, out var entity))
            return;
        if(entity != null && !entity._isDestroyed)
            entity.Destroy();
    }

    // --- Spawn-point portal loopers (the showpiece) ---------------------------

    /// <summary>
    /// Syncs pulsing portal emitters to the wave director's ACTIVE spawn point
    /// set: creates entities for new points, detaches entities for points that
    /// left the set. Called on every wave start; portals vanish between waves
    /// (ClearSpawnPortals) so the 1→8 escalation is visible on the floor.
    /// </summary>
    public static void SyncSpawnPortals(GameScene? scene, IReadOnlyList<Vector2> activePoints)
    {
        if(scene == null)
            return;

        // Prune destroyed entities (scene swaps, manual kills).
        var deadKeys = new List<string>();
        foreach(var (key, entities) in _portals)
        {
            entities.RemoveAll(e => e == null || e._isDestroyed);
            if(entities.Count == 0)
                deadKeys.Add(key);
        }
        foreach(var key in deadKeys)
            _portals.Remove(key);

        var wanted = new HashSet<string>();
        foreach(var point in activePoints)
            wanted.Add(PortalKey(point));

        // Detach portals that left the active set.
        foreach(var key in new List<string>(_portals.Keys))
        {
            if(wanted.Contains(key))
                continue;
            foreach(var entity in _portals[key])
            {
                if(entity != null && !entity._isDestroyed)
                    entity.Destroy();
            }
            _portals.Remove(key);
        }

        var texturesReady = ArenaRuntimeUtil.BuiltAssetExists(scene, "Textures", TexFlashCircle);
        if(!texturesReady)
        {
            if(_suppressLogged.Add("portals"))
                Log.Info("[Arena] Spawn portals suppressed at runtime: particle textures not built yet");
            return;
        }

        // Create portals for new active points.
        foreach(var point in activePoints)
        {
            var key = PortalKey(point);
            if(_portals.ContainsKey(key))
                continue;

            var entities = new List<GameObject>
            {
                CreateEmitterEntity(scene, $"Fx_Portal_{key}", PortalGlowSpec(), point),
                CreateEmitterEntity(scene, $"Fx_PortalSpark_{key}", PortalSparkSpec(), point),
            };
            _portals[key] = entities;
        }

        Log.Info($"[Arena] Spawn portals active: {_portals.Count} point(s)");
    }

    /// <summary>Detaches every portal emitter (wave complete / scene teardown path).</summary>
    public static void ClearSpawnPortals(GameScene? scene)
    {
        if(_portals.Count == 0)
            return;
        foreach(var entities in _portals.Values)
        {
            foreach(var entity in entities)
            {
                if(entity != null && !entity._isDestroyed)
                    entity.Destroy();
            }
        }
        _portals.Clear();
        Log.Info("[Arena] Spawn portals cleared");
    }

    private static string PortalKey(Vector2 point)
        => $"{MathF.Round(point.X)}|{MathF.Round(point.Y)}";

    // --- Effect plans (sub-emitter specs per rig) ------------------------------

    private sealed class Spec
    {
        public string Texture = string.Empty;
        public ParticleBlendMode Blend = ParticleBlendMode.Additive;
        public ParticleSimulationSpace Space = ParticleSimulationSpace.World;
        public float Rate;                       // RateOverTime (loopers only)
        public float BurstTime = -1f;            // < 0 = no scheduled burst
        public int BurstCount;
        public float Lifetime;
        public float LifetimeJitter;
        public float Speed;
        public float SpeedJitter;
        public float Size;
        public float SizeJitter;
        public float RotationJitter;             // quad rotation variance (degrees)
        public Vector4 Color;
        public float ColorJitter;
        public ParticleEmissionShape Shape = ParticleEmissionShape.Point;
        public Vector2 Extents = Vector2.One;
        public int MaxParticles = 64;
        public float DirectionDegrees;           // rig-relative velocity heading
    }

    /// <summary>Number of pooled rigs per one-shot effect key.</summary>
    private static int RigCountFor(string name) => name switch
    {
        DeathExplosionLarge => 3,
        MuzzleFlashKey => 3,
        _ => 4,
    };

    private static List<List<GameObject>> GetOrBuildRigs(GameScene scene, string name)
    {
        if(_rigPools.TryGetValue(name, out var cached))
        {
            foreach(var rig in cached)
                rig.RemoveAll(e => e == null || e._isDestroyed);
            cached.RemoveAll(rig => rig.Count == 0);
            if(cached.Count > 0)
                return cached;
            _rigPools.Remove(name); // scene swapped or everything died: rebuild
        }

        var plan = PlanFor(name);
        var rigs = new List<List<GameObject>>();
        if(plan != null)
        {
            for(var i = 0; i < RigCountFor(name); i++)
            {
                var rig = new List<GameObject>();
                for(var j = 0; j < plan.Length; j++)
                {
                    var spec = plan[j];
                    if(!ArenaRuntimeUtil.BuiltAssetExists(scene, "Textures", spec.Texture))
                        continue;
                    rig.Add(CreateEmitterEntity(scene, $"Fx_{name}_{i}_{j}", spec, Vector2.Zero));
                }
                if(rig.Count > 0)
                    rigs.Add(rig);
            }
        }
        _rigPools[name] = rigs;
        return rigs;
    }

    private static Spec[]? PlanFor(string name)
    {
        switch(name)
        {
            case DeathExplosionSmall:
                return new[]
                {
                    // Flash core (no motion, dies fast).
                    new Spec
                    {
                        Texture = TexFlashCircle, Blend = ParticleBlendMode.Additive,
                        BurstTime = 0f, BurstCount = 1,
                        Lifetime = 0.12f, Speed = 0f, Size = 66f,
                        Color = new Vector4(1f, 0.95f, 0.8f, 0.9f), MaxParticles = 4,
                    },
                    // Fire plume: three directional jets (radial via rig spread).
                    FireJet(0f, 4, 90f, 30f, 0.35f),
                    FireJet(120f, 4, 90f, 30f, 0.35f),
                    FireJet(240f, 4, 90f, 30f, 0.35f),
                    // Smoke: two slower Alpha puffs.
                    SmokeJet(60f, 3, 26f, 38f, 0.55f),
                    SmokeJet(200f, 3, 26f, 38f, 0.55f),
                };

            case DeathExplosionLarge:
                return new[]
                {
                    new Spec
                    {
                        Texture = TexFlashCircle, Blend = ParticleBlendMode.Additive,
                        BurstTime = 0f, BurstCount = 1,
                        Lifetime = 0.16f, Speed = 0f, Size = 110f,
                        Color = new Vector4(1f, 0.95f, 0.8f, 0.9f), MaxParticles = 4,
                    },
                    FireJet(0f, 6, 140f, 46f, 0.5f),
                    FireJet(120f, 6, 140f, 46f, 0.5f),
                    FireJet(240f, 6, 140f, 46f, 0.5f),
                    SmokeJet(0f, 3, 45f, 56f, 0.8f),
                    SmokeJet(120f, 3, 45f, 56f, 0.8f),
                    SmokeJet(240f, 3, 45f, 56f, 0.8f),
                };

            case MuzzleFlashKey:
                return new[]
                {
                    // Flash quad aligned to the aim direction (rig rotation).
                    new Spec
                    {
                        Texture = TexMuzzleFlash, Blend = ParticleBlendMode.Additive,
                        BurstTime = 0f, BurstCount = 1,
                        Lifetime = 0.08f, Speed = 0f, Size = 26f,
                        Color = new Vector4(1f, 0.9f, 0.6f, 1f), MaxParticles = 4,
                    },
                    // Spark streak along the aim (+X of the rig).
                    new Spec
                    {
                        Texture = TexSpark, Blend = ParticleBlendMode.Additive,
                        BurstTime = 0f, BurstCount = 7,
                        Lifetime = 0.14f, LifetimeJitter = 0.3f,
                        Speed = 170f, SpeedJitter = 0.4f,
                        Size = 9f, RotationJitter = 45f,
                        Color = new Vector4(1f, 0.85f, 0.4f, 0.9f), ColorJitter = 0.2f,
                        MaxParticles = 16,
                    },
                };

            case ImpactSparksKey:
                return new[]
                {
                    // Sparks continuing along the shot...
                    SparkJet(0f, 4),
                    // ...and spraying back off the hit point.
                    SparkJet(180f, 4),
                };

            default:
                // Unknown key (e.g. a database row names a effect we do not
                // author): fall back to a small generic spark pop so the
                // DeathParticles strings still read as feedback.
                return new[]
                {
                    SparkJet(0f, 6),
                };
        }

        Spec FireJet(float direction, int count, float speed, float size, float lifetime) => new()
        {
            Texture = TexFire, Blend = ParticleBlendMode.Additive,
            BurstTime = 0f, BurstCount = count,
            Lifetime = lifetime, LifetimeJitter = 0.4f,
            Speed = speed, SpeedJitter = 0.5f,
            Size = size, SizeJitter = 0.4f,
            Color = new Vector4(1f, 0.55f, 0.2f, 0.95f), ColorJitter = 0.25f,
            Shape = ParticleEmissionShape.Circle, Extents = new Vector2(12f, 0f),
            MaxParticles = 24, DirectionDegrees = direction,
        };

        Spec SmokeJet(float direction, int count, float speed, float size, float lifetime) => new()
        {
            Texture = TexSmokePuff, Blend = ParticleBlendMode.Alpha,
            BurstTime = 0f, BurstCount = count,
            Lifetime = lifetime, LifetimeJitter = 0.3f,
            Speed = speed, SpeedJitter = 0.5f,
            Size = size, SizeJitter = 0.4f,
            RotationJitter = 180f,
            Color = new Vector4(0.28f, 0.28f, 0.3f, 0.45f),
            Shape = ParticleEmissionShape.Circle, Extents = new Vector2(14f, 0f),
            MaxParticles = 12, DirectionDegrees = direction,
        };

        Spec SparkJet(float direction, int count) => new()
        {
            Texture = TexSpark, Blend = ParticleBlendMode.Additive,
            BurstTime = 0f, BurstCount = count,
            Lifetime = 0.18f, LifetimeJitter = 0.4f,
            Speed = 110f, SpeedJitter = 0.6f,
            Size = 8f, SizeJitter = 0.3f, RotationJitter = 45f,
            Color = new Vector4(1f, 0.8f, 0.35f, 0.9f), ColorJitter = 0.2f,
            MaxParticles = 16, DirectionDegrees = direction,
        };
    }

    private static Spec DustSpec() => new()
    {
        Texture = TexDust, Blend = ParticleBlendMode.Alpha,
        Rate = 12f,
        Lifetime = 0.45f, LifetimeJitter = 0.4f,
        Speed = 14f, SpeedJitter = 0.6f,
        Size = 20f, SizeJitter = 0.4f,
        Color = new Vector4(0.5f, 0.46f, 0.4f, 0.4f), ColorJitter = 0.2f,
        Shape = ParticleEmissionShape.Circle, Extents = new Vector2(9f, 0f),
        MaxParticles = 40,
    };

    private static Spec PickupSparkleSpec() => new()
    {
        Texture = TexSpark, Blend = ParticleBlendMode.Additive,
        Rate = 2.5f,
        Lifetime = 0.6f, LifetimeJitter = 0.4f,
        Speed = 5f, SpeedJitter = 0.6f,
        Size = 8f, SizeJitter = 0.3f,
        Color = new Vector4(1f, 0.85f, 0.5f, 0.8f), ColorJitter = 0.2f,
        Shape = ParticleEmissionShape.Circle, Extents = new Vector2(16f, 0f),
        MaxParticles = 24,
    };

    private static Spec PortalGlowSpec() => new()
    {
        Texture = TexFlashCircle, Blend = ParticleBlendMode.Additive,
        Rate = 1.5f, BurstTime = 0.1f, BurstCount = 3,
        Lifetime = 0.5f, LifetimeJitter = 0.2f,
        Speed = 0f,
        Size = 46f, SizeJitter = 0.25f,
        Color = new Vector4(0.4f, 0.8f, 1f, 0.7f), ColorJitter = 0.15f,
        Shape = ParticleEmissionShape.Circle, Extents = new Vector2(6f, 0f),
        MaxParticles = 12,
    };

    private static Spec PortalSparkSpec() => new()
    {
        Texture = TexSpark, Blend = ParticleBlendMode.Additive,
        BurstTime = 0.25f, BurstCount = 2,
        Lifetime = 0.6f, LifetimeJitter = 0.3f,
        Speed = 0f,
        Size = 10f, SizeJitter = 0.3f, RotationJitter = 180f,
        Color = new Vector4(0.6f, 0.9f, 1f, 0.9f), ColorJitter = 0.2f,
        Shape = ParticleEmissionShape.Circle, Extents = new Vector2(22f, 0f),
        MaxParticles = 8,
    };

    // --- Emitter entity construction -----------------------------------------

    private static GameObject CreateEmitterEntity(GameScene scene, string name, Spec spec, Vector2 position)
    {
        var entity = scene.Spawn(name, position.X, position.Y, true);
        var transform = entity.GetComponent<TransformComponent>();
        if(transform != null)
        {
            transform.Origin = TransformComponent.TransformOrigin.Center;
            transform.Scale = Vector2.One;
            transform.Size = new Vector2(16f, 16f);
            transform.WorldPosition = position;
            transform.Rotation = spec.DirectionDegrees * MathF.PI / 180f;
        }

        var emitter = entity.AddComponent<ParticleEmitterComponent>();
        emitter.TexturePath = spec.Texture;
        emitter.BlendMode = spec.Blend;
        emitter.SimulationSpace = spec.Space;
        emitter.RateOverTime = spec.Rate;
        emitter.Bursts = spec.BurstTime >= 0f
            ? new List<ParticleBurst> { new(spec.BurstTime, spec.BurstCount) }
            : new List<ParticleBurst>();
        emitter.Looping = spec.Rate > 0f;
        emitter.PlayOnAwake = spec.Rate > 0f;
        emitter.StartLifetime = MathF.Max(0.01f, spec.Lifetime);
        emitter.StartLifetimeRandomness = spec.LifetimeJitter;
        emitter.StartSpeed = spec.Speed;
        emitter.StartSpeedRandomness = spec.SpeedJitter;
        emitter.StartSize = spec.Size;
        emitter.StartSizeRandomness = spec.SizeJitter;
        emitter.StartRotation = 0f;
        emitter.StartRotationRandomness = spec.RotationJitter;
        emitter.StartColor = spec.Color;
        emitter.StartColorRandomness = spec.ColorJitter;
        emitter.EmissionShape = spec.Shape;
        emitter.ShapeExtents = spec.Extents;
        emitter.MaxParticles = spec.MaxParticles;
        emitter.SortingLayer = DrawLayer.Default;
        emitter.LayerDepth = ArenaVisuals.DepthFx;
        return entity;
    }
}
