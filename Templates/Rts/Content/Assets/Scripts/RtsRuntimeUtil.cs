#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

public enum RtsPhase
{
    Playing,
    Victory,
    Defeat,
}

/// <summary>
/// Template-local session state for the RTS slice. Reset whenever a fresh
/// scene instance starts, so restarting via RequestSceneChange returns to a
/// clean skirmish.
/// </summary>
public static class RtsRuntime
{
    public const int StartingCrystals = 150;

    // Tile sheet index vocabulary (must match rts_tiles.png row-major slices).
    public const int GrassTile = 1;
    public const int GrassAltTile = 2;
    public const int DirtTile = 3;
    public const int DirtAltTile = 4;
    public const int WaterTile = 5;
    public const int FordTile = 6;
    public const int RockTile = 7;
    public const int CrystalTile = 8;
    public const int StructureTile = 9;
    public const int SandTile = 10;
    public const int RuinTile = 11;

    public static GameScene? ActiveScene { get; private set; }
    public static RtsPhase Phase { get; internal set; } = RtsPhase.Playing;
    public static int Crystals { get; internal set; } = StartingCrystals;
    public static bool UseFlowFields { get; internal set; } = true;
    public static bool ShowDebugOverlay { get; internal set; } = false;
    public static int CrystalsMined { get; internal set; }
    public static int CrystalsSpent { get; internal set; }
    public static int UnitsTrained { get; internal set; }
    public static int WavesStarted { get; internal set; }
    public static string Message { get; internal set; } = string.Empty;
    public static float MessageRemaining { get; internal set; }

    public static void EnsureScene(GameScene? scene)
    {
        if (scene != null && !ReferenceEquals(ActiveScene, scene))
        {
            ActiveScene = scene;
            Reset();
        }
    }

    public static void Reset()
    {
        Phase = RtsPhase.Playing;
        Crystals = StartingCrystals;
        UseFlowFields = true;
        ShowDebugOverlay = false;
        CrystalsMined = 0;
        CrystalsSpent = 0;
        UnitsTrained = 0;
        WavesStarted = 0;
        Message = string.Empty;
        MessageRemaining = 0f;
        RtsRuntimeUtil.ResetCaches();
    }

    public static void ToggleFlowFields()
    {
        UseFlowFields = !UseFlowFields;
        RtsRuntimeUtil.ShowMessage(ActiveScene, UseFlowFields
            ? "Group movement: FLOW FIELD + separation"
            : "Group movement: PER-UNIT A*", 2.2f);
    }

    public static void ToggleDebugOverlay()
    {
        ShowDebugOverlay = !ShowDebugOverlay;
        RtsRuntimeUtil.ShowMessage(ActiveScene, ShowDebugOverlay
            ? "Debug overlay ON: field arrows + separation rings"
            : "Debug overlay OFF", 2f);
    }

    public static void SetVictory()
    {
        if (Phase != RtsPhase.Playing) return;
        Phase = RtsPhase.Victory;
        RtsRuntimeUtil.ShowMessage(ActiveScene, "The enemy Camp is destroyed!", 5f);
    }

    public static void SetDefeat()
    {
        if (Phase != RtsPhase.Playing) return;
        Phase = RtsPhase.Defeat;
        RtsRuntimeUtil.ShowMessage(ActiveScene, "The Command Center has fallen!", 5f);
    }

    public static bool Spend(int amount)
    {
        if (amount <= 0) return true;
        if (Crystals < amount) return false;
        Crystals -= amount;
        CrystalsSpent += amount;
        return true;
    }
}

/// <summary>Null-safe lookups, map helpers, prefab spawning and audio helpers shared by RTS scripts.</summary>
public static class RtsRuntimeUtil
{
    private static readonly Dictionary<string, GameObject?> EntityCache = new();

    public static void ResetCaches()
    {
        EntityCache.Clear();
        MinimapController.Active = null;
    }

    public static GameObject? FindEntity(GameScene? scene, string name)
    {
        if (scene?.Entities == null || string.IsNullOrEmpty(name))
            return null;

        var direct = scene.Entities.FindByName(name);
        if (direct != null && direct.gameObjectAlive())
            return direct;

        if (EntityCache.TryGetValue(name, out var cached) && cached != null && cached.ContextScene == scene && cached.gameObjectAlive())
            return cached;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null) continue;
            if (entity.Name == name && entity.gameObjectAlive())
            {
                EntityCache[name] = entity;
                return entity;
            }
            foreach (var child in entity.GetAllChildren())
            {
                if (child != null && child.Name == name && child.gameObjectAlive())
                {
                    EntityCache[name] = child;
                    return child;
                }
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
            var candidate = entity?.GetComponent<T>();
            if (candidate != null)
                return candidate;
        }
        return null;
    }

    public static Database? FindDatabase(GameScene? scene, string? databaseName)
    {
        if (scene?.Database == null || string.IsNullOrWhiteSpace(databaseName))
            return null;

        var clean = databaseName!.Trim();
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

    public static Map? GetActiveMap(GameScene? scene)
    {
        if (scene == null || scene.SceneMaps == null || scene.SceneMaps.Count == 0)
            return null;
        foreach (var map in scene.SceneMaps)
            if (map != null && map.IsEnabled) return map;
        return scene.SceneMaps.Count > 0 ? scene.SceneMaps[0] : null;
    }

    public static Vector3 ToSpriteColour(float r, float g, float b)
        => new(Math.Clamp(r, 0f, 1f) * 255f, Math.Clamp(g, 0f, 1f) * 255f, Math.Clamp(b, 0f, 1f) * 255f);

    public static Viewport GetViewport(GameScene? scene)
    {
        var viewport = scene?.Session?.Viewport ?? new Viewport(0, 0, 1280, 720);
        if (viewport.Width <= 1 || viewport.Height <= 1)
            return new Viewport(0, 0, 1280, 720);
        return viewport;
    }

    public static Vector2 ScreenToWorld(GameScene? scene, Vector2 screenPos)
    {
        if (scene?.ActiveCamera == null)
            return screenPos;
        return scene.ActiveCamera.ScreenToWorld(screenPos, GetViewport(scene));
    }

    public static Vector2 WorldToScreen(GameScene? scene, Vector2 worldPos)
    {
        if (scene?.ActiveCamera == null)
            return worldPos;
        return scene.ActiveCamera.WorldToScreen(worldPos, GetViewport(scene));
    }

    public static Point WorldToCell(Map map, Vector2 world)
    {
        var tile = MathF.Max(1f, map.TileSize);
        var origin = map.Origin;
        var x = (int)MathF.Floor((world.X - origin.X) / tile);
        var y = (int)MathF.Floor((world.Y - origin.Y) / tile);
        return new Point(x, y);
    }

    public static Vector2 CellCenter(Map map, int x, int y)
    {
        var tile = MathF.Max(1f, map.TileSize);
        var origin = map.Origin;
        return new Vector2(origin.X + (x + 0.5f) * tile, origin.Y + (y + 0.5f) * tile);
    }

    public static Vector2 FootprintCenter(Map map, int cellX, int cellY, int width, int height)
    {
        var tile = MathF.Max(1f, map.TileSize);
        var origin = map.Origin;
        return new Vector2(
            origin.X + (cellX + width * 0.5f) * tile,
            origin.Y + (cellY + height * 0.5f) * tile);
    }

    public static string GetProjectRoot(GameScene? scene)
    {
        var root = scene?.Context?.CurrentProjectRoot;
        if (!string.IsNullOrWhiteSpace(root))
            return root!;
        return scene?.ProjectPath ?? string.Empty;
    }

    public static string PrefabPath(GameScene? scene, string prefabName)
        => System.IO.Path.Combine(GetProjectRoot(scene), "Content", "Assets", "Prefabs", prefabName + ".prefab");

    public static GameObject? SpawnPrefab(GameScene? scene, string prefabName, Vector2 worldPosition)
    {
        if (scene == null) return null;
        var path = PrefabPath(scene, prefabName);
        if (!System.IO.File.Exists(path))
        {
            Engine.Core.Utilities.Log.Warning($"[Rts] Missing prefab '{prefabName}' at {path}");
            return null;
        }
        var entity = PrefabRuntime.InstantiatePrefab(scene, path, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>();
        if (transform != null)
            transform.WorldPosition = worldPosition;
        return entity;
    }

    public static void ShowMessage(GameScene? scene, string text, float seconds = 2.5f)
    {
        RtsRuntime.Message = text ?? string.Empty;
        RtsRuntime.MessageRemaining = Math.Max(0f, seconds);
        _ = scene;
    }

    public static void PlaySfx(GameScene? scene, string entityName, float volumeScale = 1f)
    {
        var entity = FindEntity(scene, entityName);
        var audio = entity?.GetComponent<AudioComponent>();
        if (audio == null) return;
        audio.Play();
        _ = volumeScale;
    }

    /// <summary>Restores readable tracking on Kenney Future / Blocks labels (same spacing gotcha as doc 26).</summary>
    public static void TuneReadableFont(LabelComponent? label, float spacing = 1.5f)
    {
        var font = label?.Font;
        if (font == null) return;
        if (Math.Abs(font.Spacing - spacing) > 0.0001f)
            font.Spacing = spacing;
    }

    public static bool gameObjectAlive(this GameObject? go)
        => go != null && !go._isDestroyed && go.isActive;

    public static bool IsShiftDown()
    {
        var manager = Input.Current;
        if (manager == null) return false;
        return manager.IsKeyDown(Keys.LeftShift) || manager.IsKeyDown(Keys.RightShift);
    }

    public static bool LeftPressedEdge()
    {
        var manager = Input.Current;
        return manager != null && manager.IsLeftButtonDown && !manager.PreviousLeftButtonDown;
    }

    public static bool LeftReleasedEdge()
    {
        var manager = Input.Current;
        return manager != null && !manager.IsLeftButtonDown && manager.PreviousLeftButtonDown;
    }

    public static bool RightPressedEdge()
    {
        var manager = Input.Current;
        return manager != null && manager.IsRightButtonDown && !manager.Previous.RightButtonDown;
    }

    /// <summary>True when the screen point is over a screen-space HUD button or the minimap.</summary>
    public static bool IsPointerOverHud(GameScene? scene, Vector2 screenPos)
    {
        if (MinimapController.Active != null && MinimapController.Active.ContainsScreenPoint(screenPos))
            return true;

        if (scene?.Entities == null)
            return false;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive) continue;
            var button = entity.GetComponent<ButtonComponent>();
            if (button == null) continue;
            var transform = entity.GetComponent<TransformComponent>();
            if (transform == null) continue;
            if (transform.ScaleX <= 0.001f || transform.ScaleY <= 0.001f) continue;

            var topLeft = transform.WorldPosition - transform.OriginVector;
            if (screenPos.X >= topLeft.X && screenPos.X <= topLeft.X + transform.SizeX * transform.ScaleX &&
                screenPos.Y >= topLeft.Y && screenPos.Y <= topLeft.Y + transform.SizeY * transform.ScaleY)
                return true;
        }
        return false;
    }
}

/// <summary>Small natural ordering for wave rows (Wave1, Wave2, Wave3, Wave10...).</summary>
public static class RtsNameComparer
{
    public static int Compare(string? a, string? b)
    {
        a ??= string.Empty;
        b ??= string.Empty;
        var ia = 0; var ib = 0;
        while (ia < a.Length && ib < b.Length)
        {
            if (char.IsDigit(a[ia]) && char.IsDigit(b[ib]))
            {
                var sa = ia; while (ia < a.Length && char.IsDigit(a[ia])) ia++;
                var sb = ib; while (ib < b.Length && char.IsDigit(b[ib])) ib++;
                var na = int.Parse(a.Substring(sa, ia - sa));
                var nb = int.Parse(b.Substring(sb, ib - sb));
                if (na != nb) return na.CompareTo(nb);
            }
            else
            {
                var ca = char.ToLowerInvariant(a[ia]);
                var cb = char.ToLowerInvariant(b[ib]);
                if (ca != cb) return ca.CompareTo(cb);
                ia++; ib++;
            }
        }
        return (a.Length - ia).CompareTo(b.Length - ib);
    }
}
