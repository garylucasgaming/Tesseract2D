#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Shared null-safe helpers for the Doomlike template: cached entity/enemy/
/// pickup/exit/sfx lookups (one scan per scene until entities change), map
/// collision sampling, wall raycasts, line-of-sight checks, prompt text built
/// from the ACTIVE action-map bindings, spatial one-shot sfx spawning,
/// pause/menu state and engine pathfinding/audio settings application.
/// Per-enemy per-frame BFS stepping was replaced by the engine
/// <see cref="PathfinderComponent"/>/<c>KinematicPathfindingSystem</c> stack
/// with the engine FIFO request budget (plan doc 35 §6.3).
/// </summary>
internal static class DoomRuntimeUtil
{
    private const float WallSampleStep = 8f;
    private const float LineOfSightEndTolerance = 4f;
    private const float CircleSampleAngleStep = MathF.PI / 4f;

    /// <summary>Pixel distance at which a spatialized one-shot falls silent.</summary>
    public const float SpatialSfxMaxDistance = 1100f;

    /// <summary>Upper bound on live spatial one-shots per scene; the oldest is recycled (destroyed) past it.</summary>
    public const int MaxSpatialOneShots = 12;

    private static readonly ConditionalWeakTable<GameScene, DoomSceneRuntime> SceneRuntimes = new();

    /// <summary>One cached DoomEnemy plus its transform (single lookup per access).</summary>
    public readonly record struct DoomEnemyRef(DoomEnemy Enemy, TransformComponent? Transform);

    /// <summary>One cached DoomExit plus its owning entity.</summary>
    public readonly record struct DoomExitRef(GameObject Entity, DoomExit Exit);

    /// <summary>One cached DoomPickup plus its owning entity.</summary>
    public readonly record struct DoomPickupRef(GameObject Entity, DoomPickup Pickup);

    /// <summary>One live spatial one-shot sound entity spawned by <see cref="PlaySpatialSfx"/>.</summary>
    public readonly record struct SpatialOneShot(GameObject Entity, string Clip);

    /// <summary>
    /// Per-scene template runtime state: pause flag, lazily built hot lookups
    /// (invalidated explicitly by the scripts that destroy entities) and the
    /// live spatial one-shot registry. Keyed by scene instance, so a scene
    /// restart starts from a clean slate with no explicit reset.
    /// </summary>
    internal sealed class DoomSceneRuntime
    {
        public bool Paused;

        public DoomPlayer? Player;
        public bool PlayerDirty = true;

        public bool EnemiesDirty = true;
        public readonly List<DoomEnemyRef> EnemyRefs = new();

        public bool ExitsDirty = true;
        public readonly List<DoomExitRef> ExitRefs = new();

        public bool PickupsDirty = true;
        public readonly List<DoomPickupRef> PickupRefs = new();

        public bool SfxClipsDirty = true;
        public readonly Dictionary<string, string> SfxClips = new(StringComparer.OrdinalIgnoreCase);

        public readonly List<SpatialOneShot> OneShots = new();
    }

    private static DoomSceneRuntime Runtime(GameScene? scene)
    {
        if (scene == null)
            return new DoomSceneRuntime(); // Null-scene scratch state; never cached.

        return SceneRuntimes.GetOrCreateValue(scene);
    }

    // ----------------------------------------------------------------------
    // Cached hot lookups (plan doc 35 §6.3: cache before profiling pooling)
    // ----------------------------------------------------------------------

    /// <summary>Cached, alive DoomEnemy list. One scene scan until an entry is destroyed.</summary>
    public static IReadOnlyList<DoomEnemyRef> GetEnemies(GameScene? scene)
    {
        var runtime = Runtime(scene);
        if (runtime.EnemiesDirty)
        {
            runtime.EnemyRefs.Clear();
            if (scene?.Entities != null)
            {
                foreach (var entity in scene.Entities.GetSerializableEntities())
                {
                    if (entity == null || !entity.isActive)
                        continue;

                    var enemy = entity.GetComponent<DoomEnemy>();
                    if (enemy == null)
                        continue;

                    runtime.EnemyRefs.Add(new DoomEnemyRef(enemy, enemy.EnemyTransform));
                }
            }

            runtime.EnemiesDirty = false;
        }

        for (int i = runtime.EnemyRefs.Count - 1; i >= 0; i--)
        {
            var enemy = runtime.EnemyRefs[i].Enemy;
            var owner = enemy.gameObject;
            if (owner == null || !owner.isActive)
            {
                runtime.EnemyRefs.RemoveAt(i);
                runtime.EnemiesDirty = true; // Membership changed; rescan next access.
            }
        }

        return runtime.EnemyRefs;
    }

    /// <summary>Cached, alive DoomExit list.</summary>
    public static IReadOnlyList<DoomExitRef> GetExits(GameScene? scene)
    {
        var runtime = Runtime(scene);
        if (runtime.ExitsDirty)
        {
            runtime.ExitRefs.Clear();
            if (scene?.Entities != null)
            {
                foreach (var entity in scene.Entities.GetSerializableEntities())
                {
                    if (entity == null || !entity.isActive)
                        continue;

                    var exit = entity.GetComponent<DoomExit>();
                    if (exit == null)
                        continue;

                    runtime.ExitRefs.Add(new DoomExitRef(entity, exit));
                }
            }

            runtime.ExitsDirty = false;
        }

        return runtime.ExitRefs;
    }

    /// <summary>Cached, alive DoomPickup list. Collected pickups mark the cache dirty before destroying themselves.</summary>
    public static IReadOnlyList<DoomPickupRef> GetPickups(GameScene? scene)
    {
        var runtime = Runtime(scene);
        if (runtime.PickupsDirty)
        {
            runtime.PickupRefs.Clear();
            if (scene?.Entities != null)
            {
                foreach (var entity in scene.Entities.GetSerializableEntities())
                {
                    if (entity == null || !entity.isActive)
                        continue;

                    var pickup = entity.GetComponent<DoomPickup>();
                    if (pickup == null)
                        continue;

                    runtime.PickupRefs.Add(new DoomPickupRef(entity, pickup));
                }
            }

            runtime.PickupsDirty = false;
        }

        for (int i = runtime.PickupRefs.Count - 1; i >= 0; i--)
        {
            var pickup = runtime.PickupRefs[i].Pickup;
            var owner = pickup.gameObject;
            if (owner == null || !owner.isActive || pickup.IsCollected)
            {
                runtime.PickupRefs.RemoveAt(i);
                runtime.PickupsDirty = true;
            }
        }

        return runtime.PickupRefs;
    }

    /// <summary>Cached player lookup (previously a per-call full scene scan).</summary>
    public static DoomPlayer? FindPlayer(GameScene? scene)
    {
        var runtime = Runtime(scene);
        if (!runtime.PlayerDirty && runtime.Player?.gameObject != null)
            return runtime.Player;

        var player = FindEntity(scene, "Player")?.GetComponent<DoomPlayer>();
        if (player == null)
            player = FindComponent<DoomPlayer>(scene);

        runtime.Player = player;
        runtime.PlayerDirty = false;
        return player;
    }

    /// <summary>Marks the cached player lookup stale (call after a scene reload within the same scene instance).</summary>
    public static void MarkPlayerDirty(GameScene? scene) => Runtime(scene).PlayerDirty = true;

    /// <summary>Marks the pickup cache stale; called by <see cref="DoomPickup"/> before destroying a collected pickup.</summary>
    public static void MarkPickupsDirty(GameScene? scene) => Runtime(scene).PickupsDirty = true;

    /// <summary>Counts living, cached enemies (was a per-call full scene scan from every death/exit check).</summary>
    public static int CountRemainingEnemies(GameScene? scene)
    {
        int count = 0;
        var enemies = GetEnemies(scene);
        for (int i = 0; i < enemies.Count; i++)
        {
            var enemy = enemies[i].Enemy;
            if (enemy != null && !enemy.IsDead)
                count++;
        }

        return count;
    }

    // ----------------------------------------------------------------------
    // Entity/name lookups (cold path: HUD references, sound-entity registry)
    // ----------------------------------------------------------------------

    public static GameObject? FindEntity(GameScene? scene, string name)
    {
        if (scene?.Entities == null || string.IsNullOrEmpty(name))
            return null;

        var direct = scene.Entities.FindByName(name);
        if (direct != null)
            return direct;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null)
                continue;

            if (entity.Name == name)
                return entity;

            foreach (var descendant in entity.GetAllChildren())
            {
                if (descendant != null && descendant.Name == name)
                    return descendant;
            }
        }

        return null;
    }

    public static T? FindComponent<T>(GameScene? scene) where T : Engine.Core.ECS.GameComponent
    {
        if (scene?.Entities == null)
            return null;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null)
                continue;

            var candidate = entity.GetComponent<T>();
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    // ----------------------------------------------------------------------
    // Audio: spatial one-shots on actors/projectiles (plan doc 35 §6.3)
    // ----------------------------------------------------------------------

    /// <summary>
    /// Clip key behind a named sound entity ("SfxFireball" → its authored
    /// AudioComponent.SoundPath). Built once per scene; falls back to a
    /// CamelCase→snake_case derivation when the named entity is absent so a
    /// missing registry entry still plays something sensible.
    /// </summary>
    public static string ResolveSfxClip(GameScene? scene, string soundEntityName)
    {
        if (string.IsNullOrEmpty(soundEntityName))
            return string.Empty;

        var runtime = Runtime(scene);
        if (runtime.SfxClipsDirty)
        {
            runtime.SfxClips.Clear();
            if (scene?.Entities != null)
            {
                foreach (var entity in scene.Entities.GetSerializableEntities())
                {
                    if (entity == null || string.IsNullOrEmpty(entity.Name))
                        continue;

                    var audio = entity.GetComponent<AudioComponent>();
                    if (audio == null || string.IsNullOrWhiteSpace(audio.SoundPath))
                        continue;

                    runtime.SfxClips[entity.Name] = audio.SoundPath;
                }
            }

            runtime.SfxClipsDirty = false;
        }

        if (runtime.SfxClips.TryGetValue(soundEntityName, out var clip))
            return clip;

        return FallbackSfxClipKey(soundEntityName);
    }

    /// <summary>"SfxEnemyAlert" → "sfx_enemy_alert"; already-keyed names pass through.</summary>
    public static string FallbackSfxClipKey(string soundEntityName)
    {
        string name = soundEntityName.Trim();
        if (name.Length == 0)
            return string.Empty;

        if (name.IndexOf('_') >= 0)
            return name.ToLowerInvariant();

        var builder = new System.Text.StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (char.IsUpper(c) && i > 0)
                builder.Append('_');
            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Plays a one-shot sound spatialized at <paramref name="position"/> by
    /// spawning a runtime entity carrying an AudioComponent
    /// (<see cref="AudioComponent.SpatialEnabled"/> against the scene's audio
    /// listener — usually the player) and an engine LifetimeComponent that
    /// destroys it after the clip window. Uses the named sound entity's clip
    /// key, routes through the project's SFX mixer bus, and caps the number of
    /// live one-shots by recycling the oldest (no pooling this pass).
    /// </summary>
    public static void PlaySpatialSfx(GameScene? scene, string soundEntityName, Vector2 position)
    {
        if (scene?.Entities == null || string.IsNullOrEmpty(soundEntityName))
            return;

        string clip = ResolveSfxClip(scene, soundEntityName);
        if (string.IsNullOrWhiteSpace(clip))
            return;

        var runtime = Runtime(scene);
        PruneOneShots(scene, runtime);
        if (runtime.OneShots.Count >= MaxSpatialOneShots)
        {
            // Recycle the oldest voice: destroy it, then spawn fresh (no pooling).
            runtime.OneShots[0].Entity.Destroy();
            runtime.OneShots.RemoveAt(0);
        }

        var entity = scene.Spawn("DoomSfxOneShot", position.X, position.Y, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>();
        if (transform != null)
        {
            transform.X = position.X;
            transform.Y = position.Y;
            transform.XOffset = 0f;
            transform.YOffset = 0f;
            transform.WorldPosition = position;
        }

        var audio = entity.AddComponent<AudioComponent>();
        audio.SoundPath = clip;
        audio.Volume = 1f;
        audio.SpatialEnabled = true;
        audio.MaxDistance = SpatialSfxMaxDistance;
        audio.Bus = "SFX";
        audio.PlayOnStart = true;

        var lifetime = entity.AddComponent<LifetimeComponent>();
        lifetime.Seconds = 3f;
        lifetime.ExpiryAction = LifetimeExpiryAction.DestroyEntity;

        runtime.OneShots.Add(new SpatialOneShot(entity, clip));
    }

    private static void PruneOneShots(GameScene scene, DoomSceneRuntime runtime)
    {
        for (int i = runtime.OneShots.Count - 1; i >= 0; i--)
        {
            if (!scene.Entities.HasEntity(runtime.OneShots[i].Entity.Id))
                runtime.OneShots.RemoveAt(i);
        }
    }

    /// <summary>
    /// Non-spatial fallback for scene-global cues (win/lose stings): plays the
    /// authored named sound entity exactly as before spatialization.
    /// </summary>
    public static void PlayNamedSfx(GameScene? scene, string fallbackName)
    {
        if (scene == null || string.IsNullOrEmpty(fallbackName))
            return;

        var audio = FindEntity(scene, fallbackName)?.GetComponent<AudioComponent>();
        audio?.Play();
    }

    // ----------------------------------------------------------------------
    // Prompts from ACTIVE bindings (plan doc 35 §6.3 / §7: adopt rebinding)
    // ----------------------------------------------------------------------

    /// <summary>Display name of an action's first binding ("E", "Mouse Left", ...) or empty when the map/action is missing.</summary>
    public static string ActionDisplay(string actionName)
    {
        var map = Input.Current?.ActionMap;
        if (map != null && map.TryGet(actionName, out var action))
        {
            foreach (var binding in action.Bindings)
            {
                string display = binding.GetDisplayName();
                if (!string.IsNullOrWhiteSpace(display))
                    return display;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// "[E]"-style prompt prefix derived from the action's ACTIVE bindings,
    /// falling back to the action name when nothing is bound.
    /// </summary>
    public static string PromptPrefix(string actionName, string fallbackLabel)
    {
        string display = ActionDisplay(actionName);
        if (!string.IsNullOrWhiteSpace(display))
            return "[" + display + "]";

        string label = string.IsNullOrWhiteSpace(fallbackLabel) ? actionName : fallbackLabel;
        return "[" + label.Trim().ToUpperInvariant() + "]";
    }

    /// <summary>Keyboard/mouse display names of an action joined with " / " (for HUD control lists).</summary>
    public static string KeyboardMouseKeyList(string actionName)
    {
        var map = Input.Current?.ActionMap;
        if (map == null || !map.TryGet(actionName, out var action))
            return string.Empty;

        var builder = new System.Text.StringBuilder();
        foreach (var binding in action.Bindings)
        {
            if (binding.Device != InputDevice.Keyboard && binding.Device != InputDevice.Mouse)
                continue;

            string display = binding.GetDisplayName();
            if (string.IsNullOrWhiteSpace(display))
                continue;

            if (builder.Length > 0)
                builder.Append(" / ");
            builder.Append(display);
        }

        return builder.ToString();
    }

    // ----------------------------------------------------------------------
    // Pause / menu state (plan doc 35 §6.3: focus-loss + menu behavior)
    // ----------------------------------------------------------------------

    /// <summary>True while the scene's pause/menu overlay owns gameplay (window focus loss or the Menu action).</summary>
    public static bool IsPaused(GameScene? scene) => Runtime(scene).Paused;

    /// <summary>Sets the scene pause flag; called by <see cref="DoomPlayer"/>'s pause/menu handling.</summary>
    public static void SetPaused(GameScene? scene, bool paused) => Runtime(scene).Paused = paused;

    // ----------------------------------------------------------------------
    // Engine facility application (plan doc 35 §7: adopt, do not replace)
    // ----------------------------------------------------------------------

    /// <summary>
    /// Configures the engine kinematic pathfinding system's per-frame A*
    /// request budget (FIFO remainder carries to the next frame — rest
    /// deferred) from <see cref="DoomSettings.PathRequestsPerFrame"/>.
    /// </summary>
    public static void ApplyPathfindingBudget(GameScene? scene)
    {
        var system = scene?.Systems?.kinematicPathfindingSystem;
        if (system != null)
            system.MaxPathRequestsPerFrame = DoomSettings.PathRequestsPerFrame;
    }

    /// <summary>
    /// Pushes the audio settings into the project mixer's SFX/Music buses;
    /// every gameplay voice re-reads its bus gain each frame, so volume
    /// changes apply live (existing <c>AudioSystem</c> mixing, no new
    /// framework).
    /// </summary>
    public static void ApplyAudioBusSettings(GameScene? scene)
    {
        var mixer = scene?.Systems?.GetSystem<AudioSystem>()?.Mixer;
        var sfxBus = mixer?.FindBus("SFX");
        if (sfxBus != null)
            sfxBus.Gain = DoomSettings.SfxVolume;

        var musicBus = mixer?.FindBus("Music");
        if (musicBus != null)
            musicBus.Gain = DoomSettings.MusicVolume;
    }

    // ----------------------------------------------------------------------
    // Map collision / raycast sampling (unchanged contracts)
    // ----------------------------------------------------------------------

    public static void TuneReadableFont(LabelComponent? label, float spacing = 2f)
    {
        if (label == null)
            return;

        if (Math.Abs(label.FontSpacing - spacing) > 0.0001f)
            label.FontSpacing = spacing;
    }

    public static Map? ResolveMap(GameScene? scene)
    {
        if (scene == null)
            return null;

        var maps = scene.SceneMaps;
        if (maps != null && maps.Count > 0)
        {
            var active = scene.ActiveMap;
            if (active != null)
                return active;

            for (int i = 0; i < maps.Count; i++)
            {
                var candidate = maps[i];
                if (candidate != null && candidate.IsEnabled)
                    return candidate;
            }
        }

        return scene.ActiveMap;
    }

    public static bool IsSolidCell(Map? map, int x, int y)
    {
        if (map == null)
            return true;

        if (x < 0 || y < 0 || x >= map.Width || y >= map.Height)
            return true;

        return map.IsCellColliderSolid(x, y);
    }

    private static float TileSizeOf(Map map)
    {
        return map.TileSize > 0 ? map.TileSize : 32f;
    }

    public static void WorldToCell(Map map, Vector2 world, out int x, out int y)
    {
        float tile = TileSizeOf(map);
        var origin = map.Origin;
        x = (int)MathF.Floor((world.X - origin.X) / tile);
        y = (int)MathF.Floor((world.Y - origin.Y) / tile);
    }

    public static Vector2 CellCenterToWorld(Map map, int x, int y)
    {
        float tile = TileSizeOf(map);
        var origin = map.Origin;
        return new Vector2(origin.X + (x + 0.5f) * tile, origin.Y + (y + 0.5f) * tile);
    }

    private static bool IsSolidPoint(Map map, Vector2 world)
    {
        WorldToCell(map, world, out int x, out int y);
        return IsSolidCell(map, x, y);
    }

    public static bool IsSolidAt(GameScene? scene, Vector2 world)
    {
        var map = ResolveMap(scene);
        if (map == null)
            return false;
        return IsSolidPoint(map, world);
    }

    private static bool CircleHitsSolid(Map map, Vector2 center, float radius)
    {
        for (int i = 0; i < 8; i++)
        {
            float angle = i * CircleSampleAngleStep;
            var sample = new Vector2(
                center.X + MathF.Cos(angle) * radius,
                center.Y + MathF.Sin(angle) * radius);
            if (IsSolidPoint(map, sample))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Moves a circle by <paramref name="delta"/> one axis at a time so it
    /// slides along walls. Mutates <paramref name="pos"/> only along free axes.
    /// </summary>
    public static void TryMoveCircle(GameScene? scene, ref Vector2 pos, Vector2 delta, float radius)
    {
        var map = ResolveMap(scene);
        if (map == null)
        {
            pos += delta;
            return;
        }

        float r = Math.Max(0f, radius);
        Vector2 candidate = pos;
        candidate.X += delta.X;
        if (!CircleHitsSolid(map, candidate, r))
            pos.X = candidate.X;

        candidate = pos;
        candidate.Y += delta.Y;
        if (!CircleHitsSolid(map, candidate, r))
            pos.Y = candidate.Y;
    }

    /// <summary>
    /// Marches the ray in 8px samples and returns the distance to the first
    /// solid cell, or <paramref name="maxDist"/> when nothing blocks it.
    /// </summary>
    public static float RayWallDistance(GameScene? scene, Vector2 from, Vector2 dir, float maxDist)
    {
        float limit = Math.Max(0f, maxDist);
        var map = ResolveMap(scene);
        if (map == null || limit <= 0f)
            return limit;

        float dirLenSq = dir.LengthSquared();
        if (dirLenSq <= 0.000001f)
            return limit;

        Vector2 unit = dir / MathF.Sqrt(dirLenSq);
        for (float t = 0f; t <= limit; t += WallSampleStep)
        {
            if (IsSolidPoint(map, from + unit * t))
                return Math.Min(t, limit);
        }

        return limit;
    }

    /// <summary>
    /// True when no solid cell lies along the segment between from and to,
    /// sampled every 8px with a small tolerance at both endpoints.
    /// </summary>
    public static bool HasLineOfSight(GameScene? scene, Vector2 from, Vector2 to)
    {
        var map = ResolveMap(scene);
        if (map == null)
            return true;

        Vector2 delta = to - from;
        float length = delta.Length();
        if (length <= 0.0001f)
            return true;

        Vector2 unit = delta / length;
        for (float t = 0f; t <= length; t += WallSampleStep)
        {
            if (t < LineOfSightEndTolerance || t > length - LineOfSightEndTolerance)
                continue;

            if (IsSolidPoint(map, from + unit * t))
                return false;
        }

        return true;
    }
}
