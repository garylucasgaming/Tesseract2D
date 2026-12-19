#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Shared null-safe helpers for the Survival template scripts: entity lookup
/// (including HUD canvas descendants), database row lookup, logical/display
/// position conversion for the multi-z slice stack, sprite tint conversion,
/// label helpers and runtime entity spawning. Also owns the template-local
/// per-scene shell runtime (pause flag, plan doc 35 §8) and the binding-derived
/// prompt/controls text built from the ACTIVE action map (§7: adopt rebinding).
/// </summary>
internal static class SurvivalRuntimeUtil
{
    private static readonly ConditionalWeakTable<GameScene, SurvivalSceneRuntime> SceneRuntimes = new();

    /// <summary>
    /// Per-scene template runtime state (Doomlike's DoomSceneRuntime pattern,
    /// template-local): the pause flag consulted by every world-simulation
    /// script, plus the authored component-volume baselines captured at first
    /// shell-audio apply so volume settings scale the authored mix instead of
    /// overwriting it. Keyed by scene instance, so a scene restart starts from
    /// a clean slate with no explicit reset.
    /// </summary>
    internal sealed class SurvivalSceneRuntime
    {
        public bool Paused;
        public readonly Dictionary<AudioComponent, float> BaseVoiceVolumes = new();
    }

    private static SurvivalSceneRuntime Runtime(GameScene? scene)
    {
        if(scene == null)
            return new SurvivalSceneRuntime(); // Null-scene scratch state; never cached.

        return SceneRuntimes.GetOrCreateValue(scene);
    }

    /// <summary>True while the scene's pause/menu overlay owns gameplay (doc 35 §8).</summary>
    public static bool IsPaused(GameScene? scene) => Runtime(scene).Paused;

    /// <summary>Sets the scene pause flag; called by <see cref="SurvivalHud"/>'s pause handling.</summary>
    public static void SetPaused(GameScene? scene, bool paused) => Runtime(scene).Paused = paused;

    // ------------------------------------------------------------------
    // Prompts / controls text from ACTIVE bindings (plan doc 35 §7/§8)
    // ------------------------------------------------------------------

    /// <summary>Display name of an action's first binding ("E", "Mouse Left", ...) or empty when the map/action is missing.</summary>
    public static string ActionDisplay(string actionName)
    {
        var map = Input.Current?.ActionMap;
        if(map != null && map.TryGet(actionName, out var action))
        {
            foreach(var binding in action.Bindings)
            {
                string display = binding.GetDisplayName();
                if(!string.IsNullOrWhiteSpace(display))
                    return display;
            }
        }

        return string.Empty;
    }

    /// <summary>Keyboard/mouse display names of an action joined with " / " (controls screen).</summary>
    public static string ActionKeyList(string actionName)
        => ActionDeviceList(actionName, device => device is InputDevice.Keyboard or InputDevice.Mouse);

    /// <summary>Gamepad display names of an action joined with " / " (controls screen).</summary>
    public static string ActionPadList(string actionName)
        => ActionDeviceList(actionName, device => device == InputDevice.Gamepad);

    private static string ActionDeviceList(string actionName, Func<InputDevice, bool> deviceFilter)
    {
        var map = Input.Current?.ActionMap;
        if(map == null || !map.TryGet(actionName, out var action))
            return string.Empty;

        var builder = new StringBuilder();
        foreach(var binding in action.Bindings)
        {
            if(!deviceFilter(binding.Device))
                continue;

            string display = binding.GetDisplayName();
            if(string.IsNullOrWhiteSpace(display))
                continue;

            if(builder.Length > 0)
                builder.Append(" / ");
            builder.Append(display);
        }

        return builder.ToString();
    }

    /// <summary>
    /// "[E]"-style prompt prefix derived from the action's ACTIVE bindings,
    /// falling back to the action name when nothing is bound.
    /// </summary>
    public static string PromptPrefix(string actionName, string fallbackLabel)
    {
        string display = ActionDisplay(actionName);
        if(!string.IsNullOrWhiteSpace(display))
            return "[" + display + "]";

        string label = string.IsNullOrWhiteSpace(fallbackLabel) ? actionName : fallbackLabel;
        return "[" + label.Trim().ToUpperInvariant() + "]";
    }

    /// <summary>
    /// Controls-screen text generated from the ACTIVE bindings of every shell
    /// action (plan doc 35 §8.4: "controls screen generated from active
    /// bindings"). Empty string when no action map is loaded.
    /// </summary>
    public static string BuildControlsText()
    {
        var map = Input.Current?.ActionMap;
        if(map == null)
            return string.Empty;

        var lines = new List<string>();
        AppendControlLine(lines, "Move", "MoveX", "MoveY");
        AppendControlLine(lines, "Interact", "Interact");
        AppendControlLine(lines, "Attack", "Attack");
        AppendControlLine(lines, "Inventory", "Inventory");
        AppendControlLine(lines, "Crafting", "Crafting");
        AppendControlLine(lines, "Craft", "Craft");
        AppendControlLine(lines, "Tech", "Tech");
        AppendControlLine(lines, "Stats", "Stats");
        AppendControlLine(lines, "Build", "Build");
        AppendControlLine(lines, "Place", "Place");
        AppendControlLine(lines, "View Z down", "ViewZDown");
        AppendControlLine(lines, "View Z up", "ViewZUp");
        AppendControlLine(lines, "Cycle recipe", "CycleRecipe");
        AppendControlLine(lines, "Cycle tech", "CycleTech");
        AppendControlLine(lines, "Buy tech", "BuyTech");
        AppendControlLine(lines, "Cycle stat", "CycleStat");
        AppendControlLine(lines, "Spend stat", "SpendStat");
        AppendControlLine(lines, "Close / back", "Cancel");
        AppendControlLine(lines, "Menu / pause", "Menu");
        return string.Join("\n", lines);
    }

    private static void AppendControlLine(List<string> lines, string label, params string[] actionNames)
    {
        var keys = actionNames.Select(ActionKeyList).Where(k => !string.IsNullOrWhiteSpace(k)).ToList();
        if(keys.Count == 0)
            return;

        var pad = actionNames.Select(ActionPadList).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
        var line = $"{label}: {string.Join(" / ", keys)}";
        if(!string.IsNullOrWhiteSpace(pad))
            line += $"   Pad: {pad}";
        lines.Add(line);
    }

    // ------------------------------------------------------------------
    // Shell audio application (plan doc 35 §7: adopt the existing mixing)
    // ------------------------------------------------------------------

    /// <summary>
    /// Pushes <see cref="SurvivalShellSettings"/> into the EXISTING audio
    /// facilities: the project mixer's Master bus gain when the project
    /// authors one, and the MusicWorld ambience / Sfx* one-shot component
    /// volumes as a multiplier over each voice's AUTHORED volume (captured at
    /// first apply, so the authored mix is scaled, never destroyed — Survival
    /// has no authored SFX/Music bus split; every voice routes to Master).
    /// Config-time frequency (called on settings changes and when the pause
    /// overlay opens), never per frame.
    /// </summary>
    public static void ApplyShellAudioSettings(GameScene? scene)
    {
        var mixer = scene?.Systems?.GetSystem<AudioSystem>()?.Mixer;
        var master = mixer?.FindBus(AudioMixer.MasterBusName);
        if(master != null)
            master.Gain = SurvivalShellSettings.MasterVolume;

        if(scene?.Entities == null)
            return;
        var runtime = Runtime(scene);
        var musicVolume = SurvivalShellSettings.MusicVolume;
        var sfxVolume = SurvivalShellSettings.SfxVolume;
        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed)
                continue;

            var isMusic = string.Equals(entity.Name, "MusicWorld", StringComparison.OrdinalIgnoreCase);
            var isSfx = !isMusic && entity.Name.StartsWith("Sfx", StringComparison.OrdinalIgnoreCase);
            if(!isMusic && !isSfx)
                continue;

            foreach(var component in entity.Components.Values)
            {
                if(component is not AudioComponent voice)
                    continue;

                if(!runtime.BaseVoiceVolumes.TryGetValue(voice, out var authored))
                {
                    authored = voice.Volume;
                    runtime.BaseVoiceVolumes[voice] = authored;
                }

                voice.Volume = authored * (isMusic ? musicVolume : sfxVolume);
            }
        }
    }

    public static GameObject? FindEntity(GameScene? scene, string name)
    {
        if(scene?.Entities == null || string.IsNullOrEmpty(name))
            return null;

        var direct = scene.Entities.FindByName(name);
        if(direct != null)
            return direct;

        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null)
                continue;

            if(entity.Name == name)
                return entity;

            foreach(var descendant in entity.GetAllChildren())
            {
                if(descendant != null && descendant.Name == name)
                    return descendant;
            }
        }

        return null;
    }

    public static T? FindComponent<T>(GameScene? scene) where T : GameComponent
    {
        if(scene?.Entities == null)
            return null;

        var direct = FindEntity(scene, typeof(T).Name);
        var viaName = direct?.GetComponent<T>();
        if(viaName != null)
            return viaName;

        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null)
                continue;

            var candidate = entity.GetComponent<T>();
            if(candidate != null)
                return candidate;
        }

        return null;
    }

    public static T? FindComponentByName<T>(GameScene? scene, string entityName) where T : GameComponent
        => FindEntity(scene, entityName)?.GetComponent<T>();

    public static string? GetString(object? row, string property)
    {
        if(row == null)
            return null;

        var type = row.GetType();
        var prop = type.GetProperty(property);
        if(prop != null)
            return prop.GetValue(row) as string;
        var field = type.GetField(property);
        return field?.GetValue(row) as string;
    }

    public static int GetInt(object? row, string property, int fallback = 0)
    {
        if(row == null)
            return fallback;

        var type = row.GetType();
        var prop = type.GetProperty(property);
        if(prop != null && prop.GetValue(row) is IConvertible c)
            return c.ToInt32(CultureInfo.InvariantCulture);
        var field = type.GetField(property);
        if(field != null && field.GetValue(row) is IConvertible f)
            return f.ToInt32(CultureInfo.InvariantCulture);
        return fallback;
    }

    public static float GetFloat(object? row, string property, float fallback = 0f)
    {
        if(row == null)
            return fallback;

        var type = row.GetType();
        var prop = type.GetProperty(property);
        if(prop != null && prop.GetValue(row) is IConvertible c)
            return c.ToSingle(CultureInfo.InvariantCulture);
        var field = type.GetField(property);
        if(field != null && field.GetValue(row) is IConvertible f)
            return f.ToSingle(CultureInfo.InvariantCulture);
        return fallback;
    }

    public static bool GetBool(object? row, string property)
    {
        if(row == null)
            return false;

        var type = row.GetType();
        var prop = type.GetProperty(property);
        if(prop != null && prop.GetValue(row) is bool b)
            return b;
        var field = type.GetField(property);
        return field != null && field.GetValue(row) is bool fb && fb;
    }

    public static List<string>? GetStringList(object? row, string property)
    {
        if(row == null)
            return null;

        var type = row.GetType();
        var prop = type.GetProperty(property);
        if(prop != null)
            return prop.GetValue(row) as List<string>;
        var field = type.GetField(property);
        return field?.GetValue(row) as List<string>;
    }

    public static List<int>? GetIntList(object? row, string property)
    {
        if(row == null)
            return null;

        var type = row.GetType();
        var prop = type.GetProperty(property);
        if(prop != null)
            return prop.GetValue(row) as List<int>;
        var field = type.GetField(property);
        return field?.GetValue(row) as List<int>;
    }

    public static Database? FindDatabase(GameScene? scene, string? databaseName)
    {
        if(scene?.Database == null || string.IsNullOrWhiteSpace(databaseName))
            return null;

        var clean = databaseName!.Trim();
        var database = scene.Database.GetDatabaseByName(clean);
        if(database != null)
            return database;

        if(clean.EndsWith(".database", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^".database".Length];

        database = scene.Database.GetDatabaseByName(clean);
        if(database != null)
            return database;

        foreach(var candidate in scene.Database.Databases)
        {
            if(candidate != null &&
               string.Equals(candidate.Name?.Trim(), clean, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    public static DataComponent? FindRow(GameScene? scene, string databaseName, string? rowName)
    {
        if(string.IsNullOrWhiteSpace(rowName))
            return null;

        var database = FindDatabase(scene, databaseName);
        if(database == null)
            return null;

        var trimmed = rowName!.Trim();
        var row = database.GetComponent(trimmed);
        if(row != null)
            return row;

        foreach(var candidate in database.ComponentDatabase.Values)
        {
            if(candidate != null &&
               string.Equals(candidate.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    public static T? FindRow<T>(GameScene? scene, string databaseName, string? rowName) where T : DataComponent
        => FindRow(scene, databaseName, rowName) as T;

    public static List<T> AllRows<T>(GameScene? scene, string databaseName, out Database? database) where T : DataComponent
    {
        database = FindDatabase(scene, databaseName);
        if(database == null)
            return new List<T>();

        return database.ComponentDatabase.Values.OfType<T>().ToList();
    }

    // ------------------------------------------------------------------
    // World source / slice stack helpers
    // ------------------------------------------------------------------

    public static WorldGen? FindWorldGen(GameScene? scene)
        => FindComponent<WorldGen>(scene);

    public static SurvivalWorldSource? GetWorldSource(GameScene? scene)
        => FindWorldGen(scene)?.Source;

    public static ZLevelController? FindZController(GameScene? scene)
        => FindComponent<ZLevelController>(scene);

    public static int GetViewZ(GameScene? scene)
        => FindZController(scene)?.ViewZ ?? SurvivalWorldSource.SurfaceZ;

    public static int GetPlayerZ(GameScene? scene)
        => GetPlayer(scene)?.GetComponent<ZLevelComponent>()?.Z ?? SurvivalWorldSource.SurfaceZ;

    public static Vector2 GetEntityLogicalPosition(GameObject? entity)
    {
        if(entity == null)
            return Vector2.Zero;
        var zLevel = entity.GetComponent<ZLevelComponent>();
        if(zLevel != null)
            return zLevel.LogicalPosition;
        return entity.GetComponent<TransformComponent>()?.WorldPosition ?? Vector2.Zero;
    }

    public static Vector2 GetPlayerLogicalPosition(GameScene? scene)
        => GetEntityLogicalPosition(GetPlayer(scene));

    public static Point? LogicalWorldToCell(Vector2 logicalPosition, int tileSize)
    {
        var tile = MathF.Max(1f, tileSize);
        var x = (int)MathF.Floor(logicalPosition.X / tile);
        var y = (int)MathF.Floor(logicalPosition.Y / tile);
        return new Point(x, y);
    }

    public static Vector2 LogicalCellCenter(int x, int y, int tileSize)
    {
        var tile = MathF.Max(1f, tileSize);
        return new Vector2((x + 0.5f) * tile, (y + 0.5f) * tile);
    }

    public static Vector2 LogicalCellCenter(SurvivalWorldSource? source, int x, int y)
        => LogicalCellCenter(x, y, source?.TileSize ?? SurvivalWorldSource.DefaultTileSize);

    /// <summary>Stack slot (0 = top/current view z, 4 = deepest shown) or -1 when hidden.</summary>
    public static int GetDisplaySlot(GameScene? scene, int z)
    {
        var controller = FindZController(scene);
        var viewZ = controller?.ViewZ ?? SurvivalWorldSource.SurfaceZ;
        var slotCount = controller?.DisplaySlotCount ?? ZLevelController.DefaultDisplaySlotCount;
        var slot = viewZ - z;
        return slot >= 0 && slot < slotCount ? slot : -1;
    }

    public static Vector2 GetDisplayOrigin(GameScene? scene, int slot)
    {
        if(scene?.SceneMaps == null || slot < 0 || slot >= scene.SceneMaps.Count)
            return Vector2.Zero;
        return scene.SceneMaps[slot]?.Origin ?? Vector2.Zero;
    }

    /// <summary>
    /// Writes an entity's logical state and reconciles its rendered transform
    /// and visibility against the current viewed slice stack. Player stays
    /// active (its script ticks) and hides via transform scale; other entities
    /// toggle GameObject.isActive so the sprite pass skips hidden layers.
    /// </summary>
    public static void ApplyDisplay(GameScene? scene, GameObject? entity, int z, Vector2 logicalPosition)
    {
        if(entity == null)
            return;

        var zLevel = entity.GetComponent<ZLevelComponent>();
        if(zLevel == null)
            zLevel = entity.AddComponent<ZLevelComponent>();
        zLevel.Z = z;
        zLevel.LogicalPosition = logicalPosition;

        var slot = GetDisplaySlot(scene, z);
        var origin = slot >= 0 ? GetDisplayOrigin(scene, slot) : Vector2.Zero;
        var transform = entity.GetComponent<TransformComponent>();
        if(transform != null)
            transform.WorldPosition = logicalPosition + origin;

        // Only entities on the top/current viewed slice render; entities on the
        // dimmed lower slices are context tiles only, so sprites from five
        // stacked layers never overlap above the active tilemap.
        var visible = slot == 0;
        zLevel.IsVisible = visible;

        var isPlayer = string.Equals(entity.Name, "Player", StringComparison.OrdinalIgnoreCase)
                       || entity.GetComponent<ClickMoveController>() != null;
        if(isPlayer)
        {
            if(transform != null)
                transform.Scale = visible ? Vector2.One : Vector2.Zero;
        }
        else
        {
            entity.isActive = visible;
        }
    }

    public static void RefreshDisplayEntities(GameScene? scene)
    {
        if(scene?.Entities == null)
            return;
        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var zLevel = entity.GetComponent<ZLevelComponent>();
            if(zLevel == null)
                continue;
            ApplyDisplay(scene, entity, zLevel.Z, zLevel.LogicalPosition);
        }
    }

    /// <summary>
    /// Destroys a placed building (doc 35 §6.4: buildings are destructible,
    /// not repairable): each footprint cell is repainted with the terrain row
    /// recorded at placement time, the cached nav grid and displayed maps are
    /// invalidated and the entity is removed. Dropped materials are not
    /// refunded.
    /// </summary>
    public static void DestroyBuilding(GameScene? scene, BuildingInstanceComponent? building)
    {
        if(scene == null || building == null)
            return;
        var owner = building.gameObject;
        if(owner == null || owner._isDestroyed)
            return;

        var source = GetWorldSource(scene);
        if(source != null)
        {
            var w = Math.Max(1, building.FootprintW);
            var h = Math.Max(1, building.FootprintH);
            for(var dy = 0; dy < h; dy++)
            {
                for(var dx = 0; dx < w; dx++)
                {
                    var index = dy * w + dx;
                    var tileName = building.OriginalTileRows != null && index < building.OriginalTileRows.Count
                        ? building.OriginalTileRows[index]
                        : string.Empty;
                    if(string.IsNullOrWhiteSpace(tileName))
                        continue;
                    var row = FindRow<TileDataComponent>(scene, "TerrainTiles", tileName);
                    if(row == null)
                        continue;
                    source.SetCell(
                        building.CellX + dx, building.CellY + dy, building.Z,
                        WorldGen.VisualSliceFor(tileName), row);
                }
            }
            NotifyWorldCellsChanged(scene, building.Z);
        }

        owner.Destroy();
    }

    /// <summary>Invalidates every displayed map currently showing logical layer z.</summary>
    public static void NotifyWorldCellsChanged(GameScene? scene, int z)
    {        if(scene?.SceneMaps == null)
            return;
        var source = GetWorldSource(scene);
        if(source == null)
            return;
        foreach(var map in scene.SceneMaps)
        {
            if(map == null || !map.IsEnabled || map.TileSource != source)
                continue;
            if(map.SliceZ == z)
                map.InvalidateTileSource();
        }
    }

    // ------------------------------------------------------------------
    // Legacy map helpers (display slots)
    // ------------------------------------------------------------------

    public static Map? GetMap(GameScene? scene, int index)
    {
        if(scene?.SceneMaps == null || index < 0 || index >= scene.SceneMaps.Count)
            return null;

        return scene.SceneMaps[index];
    }

    public static int GetMapIndex(GameScene? scene, string? mapName)
    {
        if(scene?.SceneMaps == null || string.IsNullOrWhiteSpace(mapName))
            return -1;

        for(var i = 0; i < scene.SceneMaps.Count; i++)
        {
            if(string.Equals(scene.SceneMaps[i]?.MapName, mapName, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    public static string MapNameForZ(GameScene? scene, int z)
        => GetMap(scene, z)?.MapName ?? string.Empty;

    public static Vector2 CellCenter(Map map, int x, int y)
    {
        var tile = MathF.Max(1f, map.TileSize);
        return map.Origin + new Vector2((x + 0.5f) * tile, (y + 0.5f) * tile);
    }

    public static Point? WorldToCell(Map map, Vector2 world)
    {
        if(map == null)
            return null;

        var relative = world - map.Origin;
        var tile = MathF.Max(1f, map.TileSize);
        var x = (int)MathF.Floor(relative.X / tile);
        var y = (int)MathF.Floor(relative.Y / tile);
        if(x < 0 || x >= map.Width || y < 0 || y >= map.Height)
            return null;
        return new Point(x, y);
    }

    public static Vector2 SnapWorldToCellCenter(Map map, Vector2 world)
    {
        var cell = WorldToCell(map, world);
        if(cell == null)
        {
            var tile = MathF.Max(1f, map.TileSize);
            var relative = world - map.Origin;
            var x = Math.Clamp((int)MathF.Floor(relative.X / tile), 0, map.Width - 1);
            var y = Math.Clamp((int)MathF.Floor(relative.Y / tile), 0, map.Height - 1);
            return CellCenter(map, x, y);
        }
        return CellCenter(map, cell.Value.X, cell.Value.Y);
    }

    public static GameObject? GetPlayer(GameScene? scene)
        => FindEntity(scene, "Player");

    public static Vector2 GetPlayerPosition(GameScene? scene)
        => GetPlayer(scene)?.GetComponent<TransformComponent>()?.WorldPosition ?? Vector2.Zero;

    public static Vector3 ToSpriteColour(float r, float g, float b)
        => new(
            Math.Clamp(r, 0f, 1f) * 255f,
            Math.Clamp(g, 0f, 1f) * 255f,
            Math.Clamp(b, 0f, 1f) * 255f);

    /// <summary>
    /// doc 35 sec. 3.3: config-time, not per-frame -- records the spacing on
    /// the label (LabelComponent.FontSpacing); the engine applies it to the
    /// loaded SpriteFont once at font-load time (UICanvasComponent.LoadSprites).
    /// Idempotent, never writes the font directly.
    /// </summary>
    public static void TuneReadableFont(LabelComponent? label, float spacing = 2f)
    {
        if(label == null)
            return;
        if(Math.Abs(label.FontSpacing - spacing) > 0.0001f)
            label.FontSpacing = spacing;
    }

    public static void SetLabelText(GameScene? scene, string entityName, string text)
    {
        var label = FindEntity(scene, entityName)?.GetComponent<LabelComponent>();
        if(label != null)
            label.Text = text ?? string.Empty;
    }

    public static string GetLabelText(GameScene? scene, string entityName)
        => FindEntity(scene, entityName)?.GetComponent<LabelComponent>()?.Text ?? string.Empty;

    public static GameObject SpawnSpriteEntity(
        GameScene scene,
        string name,
        Vector2 logicalPosition,
        int z,
        string sheetPath,
        int sliceIndex,
        float tintR = 1f,
        float tintG = 1f,
        float tintB = 1f)
    {
        var entity = scene.Spawn(name, logicalPosition.X, logicalPosition.Y, true);
        var transform = entity.GetComponent<TransformComponent>();
        if(transform != null)
        {
            // scene.Spawn's fresh TransformComponent defaults to Scale 4 and
            // TopLeft origin; author runtime sprites to one tile matching the
            // 16px tilemap cells (centered on the logical cell center).
            transform.Scale = Vector2.One;
            transform.Size = new Vector2(16f, 16f);
            transform.Origin = TransformComponent.TransformOrigin.Center;
            transform.WorldPosition = logicalPosition;
        }
        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.SpriteSheetPath = sheetPath;
        sprite.SliceIndex = sliceIndex;
        sprite.Colour = ToSpriteColour(tintR, tintG, tintB);
        var zLevel = entity.AddComponent<ZLevelComponent>();
        zLevel.Z = z;
        zLevel.LogicalPosition = logicalPosition;
        ApplyDisplay(scene, entity, z, logicalPosition);
        return entity;
    }

    /// <summary>
    /// Spawns a runtime enemy entity on logical layer z with its layered-nav
    /// brain. Natural fauna (WorldGen) and raid spawns share this helper.
    /// </summary>
    public static GameObject? SpawnEnemy(
        GameScene? scene,
        string rowName,
        Vector2 logicalPosition,
        int z,
        bool nightRaid)
    {
        if(scene == null)
            return null;

        var row = FindRow<SurvivalEnemyDataComponent>(scene, "Enemies", rowName);
        if(row == null)
            return null;

        var entity = SpawnSpriteEntity(
            scene,
            "Enemy_" + row.DisplayName + "_" + z + "_" + (int)logicalPosition.X + "_" + (int)logicalPosition.Y,
            logicalPosition,
            z,
            string.IsNullOrWhiteSpace(row.IconSheet) ? "units" : row.IconSheet,
            row.IconSlice,
            row.TintR,
            row.TintG,
            row.TintB);

        var brain = entity.AddComponent<EnemyBrain>();
        brain.RowName = row.DisplayName;
        brain.Z = z;
        brain.NightRaid = nightRaid;
        brain.ChaseWhileOffLevel = false;
        return entity;
    }

    public static void DestroyEntitiesWithPrefix(GameScene? scene, string prefix)
    {
        if(scene?.Entities == null)
            return;

        var matches = scene.Entities.GetSerializableEntities()
            .Where(e => e != null && !e._isDestroyed && e.Name.StartsWith(prefix, StringComparison.Ordinal))
            .ToList();
        foreach(var match in matches)
            match.Destroy();
    }

    public static void DestroyEntitiesWithTag(GameScene? scene, string tag)
    {
        if(scene?.Entities == null)
            return;

        var matches = scene.Entities.GetSerializableEntities()
            .Where(e => e != null && !e._isDestroyed &&
                        e.tags != null && e.tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        foreach(var match in matches)
            match.Destroy();
    }

    public static void AddUnique(List<string> list, string? value)
    {
        if(list == null || string.IsNullOrWhiteSpace(value))
            return;
        if(!list.Any(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase)))
            list.Add(value!);
    }

    public static bool ContainsIgnoreCase(IEnumerable<string>? values, string? value)
    {
        if(values == null || string.IsNullOrWhiteSpace(value))
            return false;
        return values.Any(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase));
    }
}
