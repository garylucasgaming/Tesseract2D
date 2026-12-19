#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Gameplay.Pathfinding;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Shared null-safe helpers for TopDownRpg scripts: entity lookup (including
/// HUD canvas descendants), database row lookup, dialogue-open checks, sound
/// playback, owned-list deduplication and the per-scene pause flag owned by
/// <see cref="RpgShellMenu"/> (doc 35 §8 professional shell).
/// </summary>
internal static class RpgRuntimeUtil
{
    // ------------------------------------------------------------------
    // Per-scene pause state (doc 35 §8): keyed on the scene instance so two
    // hosts (editor preview + play mode, or two game hosts) never share a
    // pause flag. Gameplay scripts check <see cref="IsPaused"/> at the top of
    // their frame update, exactly like the PlayState guard next to it.
    // ------------------------------------------------------------------

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameScene, ShellPauseState> PauseStates = new();

    private sealed class ShellPauseState
    {
        public bool Paused;
    }

    /// <summary>True while the shell menu (pause overlay) owns the scene.</summary>
    public static bool IsPaused(GameScene? scene)
        => scene != null && PauseStates.TryGetValue(scene, out var state) && state.Paused;

    /// <summary>Sets the scene pause flag; called by <see cref="RpgShellMenu"/>.</summary>
    public static void SetPaused(GameScene? scene, bool paused)
    {
        if (scene == null)
            return;

        var state = PauseStates.GetOrCreateValue(scene);
        state.Paused = paused;
    }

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

    public static DialogueBox? FindDialogueBox(GameScene? scene)
    {
        if (scene?.Entities == null)
            return null;

        var game = FindEntity(scene, "Game");
        var box = game?.GetComponent<DialogueBox>();
        if (box != null)
            return box;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            var candidate = entity?.GetComponent<DialogueBox>();
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    public static bool IsDialogueOpen(GameScene? scene)
        => FindDialogueBox(scene)?.IsOpen ?? false;

    public static HeroController? FindHero(GameScene? scene)
    {
        var player = FindEntity(scene, "Player");
        var hero = player?.GetComponent<HeroController>();
        if (hero != null)
            return hero;

        if (scene?.Entities == null)
            return null;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            var candidate = entity?.GetComponent<HeroController>();
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    public static T? FindComponent<T>(GameScene? scene) where T : Engine.Core.ECS.GameComponent
    {
        if (scene?.Entities == null)
            return null;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            var candidate = entity?.GetComponent<T>();
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    public static LabelComponent? FindLabel(GameScene? scene, GameObject? authored, string fallbackName)
    {
        var target = authored ?? FindEntity(scene, fallbackName);
        return target?.GetComponent<LabelComponent>();
    }

    public static Database? FindDatabase(GameScene? scene, string? databaseName)
    {
        if (scene?.Database == null || string.IsNullOrWhiteSpace(databaseName))
            return null;

        var clean = databaseName.Trim();
        var database = scene.Database.GetDatabaseByName(clean);
        if (database != null)
            return database;

        if (clean.EndsWith(".database", StringComparison.OrdinalIgnoreCase))
            clean = clean.Substring(0, clean.Length - ".database".Length);

        database = scene.Database.GetDatabaseByName(clean);
        if (database != null)
            return database;

        foreach (var candidate in scene.Database.Databases)
        {
            if (candidate != null &&
                (string.Equals(candidate.Name?.Trim(), clean, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(candidate.Name?.Trim(), databaseName.Trim(), StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }

        return null;
    }

    public static DataComponent? FindRow(GameScene? scene, string? databaseName, string? rowName)
    {
        if (string.IsNullOrWhiteSpace(rowName))
            return null;

        var database = FindDatabase(scene, databaseName);
        if (database == null)
            return null;

        var trimmed = rowName!.Trim();
        var row = database.GetComponent(trimmed);
        if (row != null)
            return row;

        foreach (var candidate in database.ComponentDatabase.Values)
        {
            if (candidate != null &&
                string.Equals(candidate.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// Converts an authored 0..1 row tint into SpriteComponent.Colour, whose
    /// byte-backed storage and renderer path expect 0..255 (255 = untinted).
    /// </summary>
    public static Vector3 ToSpriteColour(float r, float g, float b)
        => new Vector3(
            Math.Clamp(r, 0f, 1f) * 255f,
            Math.Clamp(g, 0f, 1f) * 255f,
            Math.Clamp(b, 0f, 1f) * 255f);

    /// <summary>
    /// Restores readable tracking on Kenney Mini labels. The content pipeline's
    /// glyph advances are tighter than the TTF metrics (and spaces collapse to a
    /// single pixel), so a small native-pixel Spacing keeps letters and words
    /// clearly separated regardless of TextSize.
    ///
    /// doc 35 sec. 3.3: config-time, not per-frame -- this now records the
    /// spacing on the label (LabelComponent.FontSpacing) and the engine applies
    /// it to the loaded SpriteFont once at font-load time
    /// (UICanvasComponent.LoadSprites). Safe to call any time: it is idempotent
    /// and never writes the font directly.
    /// </summary>
    public static void TuneReadableFont(LabelComponent? label, float spacing = 2f)
    {
        if (label == null)
            return;
        if (Math.Abs(label.FontSpacing - spacing) > 0.0001f)
            label.FontSpacing = spacing;
    }

    public static void TuneReadableFont(GameObject? labelObject, float spacing = 2f)
        => TuneReadableFont(labelObject?.GetComponent<LabelComponent>(), spacing);

    /// <summary>Plays a pooled combat effect (slash, enemy bite or hit spark).</summary>
    public static bool SpawnCombatFx(
        GameScene? scene,
        string name,
        Vector2 position,
        float rotation,
        int startSlice,
        int frameCount,
        float duration,
        float startScale = 1f,
        float endScale = 1.15f,
        Vector3? tint = null)
    {
        if (scene == null)
            return false;

        var pool = FindComponent<CombatFx>(scene);
        if (pool == null)
            return false;

        return pool.Spawn(name, position, rotation, startSlice, frameCount, duration, startScale, endScale, tint);
    }

    public static void PlaySfx(GameObject? sfxEntity)
    {
        sfxEntity?.GetComponent<AudioComponent>()?.Play();
    }

    public static void PlayNamedSfx(GameScene? scene, GameObject? authored, string fallbackName)
    {
        var audio = authored?.GetComponent<AudioComponent>();
        if (audio == null && !string.IsNullOrEmpty(fallbackName))
            audio = FindEntity(scene, fallbackName)?.GetComponent<AudioComponent>();
        audio?.Play();
    }

    // ------------------------------------------------------------------
    // Map solidity / occlusion helpers (doc 35 §6.1): the template's melee,
    // spell and projectile hit checks must not pass through solid tiles.
    // They query the scene's ActiveMap collider flags through the existing
    // MapGridMath projection — no new physics layer.
    // ------------------------------------------------------------------

    /// <summary>The scene's active map, or null when the scene has no maps.</summary>
    public static Map? GetMap(GameScene? scene)
    {
        if (scene == null || scene.SceneMaps.Count == 0)
            return null;
        return scene.ActiveMap;
    }

    /// <summary>True when the world point lands on a collider-solid map cell.</summary>
    public static bool IsWorldCellSolid(GameScene? scene, Vector2 world)
    {
        var map = GetMap(scene);
        if (map == null)
            return false;

        var relative = world - map.Origin;
        if (!MapGridMath.TryWorldToCell(
                map.GridType, relative.X, relative.Y,
                map.Width, map.Height, map.TileSize, map.TileSize,
                out var x, out var y))
            return false;

        return map.IsCellColliderSolid(x, y);
    }

    /// <summary>
    /// True when the segment from <paramref name="from"/> to <paramref
    /// name="to"/> crosses any collider-solid map cell. Sampled at half-tile
    /// steps so fast movers cannot tunnel through a thin solid cell.
    /// </summary>
    public static bool SegmentCrossesSolid(GameScene? scene, Vector2 from, Vector2 to)
    {
        var map = GetMap(scene);
        if (map == null)
            return false;

        var delta = to - from;
        float length = delta.Length();
        if (length <= 0.0001f)
            return IsWorldCellSolid(scene, from);

        float step = Math.Max(2f, map.TileSize * 0.5f);
        int samples = (int)Math.Ceiling(length / step);
        for (int i = 0; i <= samples; i++)
        {
            if (IsWorldCellSolid(scene, from + delta * ((float)i / samples)))
                return true;
        }

        return false;
    }

    // ------------------------------------------------------------------
    // Prefab spawning (doc 35 §7): runtime combat actors come from authored
    // .prefab assets instead of runtime component composition. Mirrors the
    // RTS template's SpawnPrefab pattern.
    // ------------------------------------------------------------------

    public static string GetProjectRoot(GameScene? scene)
    {
        var root = scene?.Context?.CurrentProjectRoot;
        if (!string.IsNullOrWhiteSpace(root))
            return root!;
        return scene?.ProjectPath ?? string.Empty;
    }

    public static string PrefabPath(GameScene? scene, string prefabName)
        => System.IO.Path.Combine(GetProjectRoot(scene), "Content", "Assets", "Prefabs", prefabName + ".prefab");

    /// <summary>
    /// Spawns an authored prefab from Content/Assets/Prefabs at a world
    /// position; returns null (with a warning) when the prefab file is
    /// missing so callers can refund/abort instead of throwing.
    /// </summary>
    public static GameObject? SpawnPrefab(GameScene? scene, string prefabName, Vector2 worldPosition)
    {
        if (scene == null)
            return null;

        var path = PrefabPath(scene, prefabName);
        if (!System.IO.File.Exists(path))
        {
            Engine.Core.Utilities.Log.Warning($"[Rpg] Missing prefab '{prefabName}' at {path}");
            return null;
        }

        var entity = PrefabRuntime.InstantiatePrefab(scene, path, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>();
        if (transform != null)
            transform.WorldPosition = worldPosition;
        return entity;
    }

    public static void AddUnique(List<string> list, string? value)
    {
        if (list == null || string.IsNullOrWhiteSpace(value))
            return;

        foreach (var existing in list)
        {
            if (string.Equals(existing, value, StringComparison.OrdinalIgnoreCase))
                return;
        }

        list.Add(value!);
    }

    public static int CountOwned(List<string>? list, string? value)
    {
        if (list == null || string.IsNullOrWhiteSpace(value))
            return 0;

        int count = 0;
        foreach (var existing in list!)
        {
            if (string.Equals(existing, value, StringComparison.OrdinalIgnoreCase))
                count++;
        }
        return count;
    }
}
