#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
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
/// Template-local match state for the RTS slice, owned by the scene: one
/// <see cref="RtsRuntime"/> system instance is registered on each loaded
/// scene's <c>SystemsManager</c> (declared in the scene's Systems list and
/// re-ensured lazily), so restarting via RequestSceneChange loads a fresh
/// scene and therefore a clean skirmish, and two hosts never share state.
/// Scripts reach it through <see cref="Ensure(GameScene?)"/>, which is
/// idempotent per scene.
/// </summary>
public class RtsRuntime : GameSystem
{
    public const int StartingCrystals = 150;

    // Tile sheet index vocabulary (must match rts_tiles.png row-major slices).
    // Compile-time constants, not runtime state.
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

    public override IComponentQuery RequiredComponents { get; set; } = null!;

    // Match-state holder only (see the constructor): no component query, so
    // SystemsManager must not log its authoring warning on scene load.
    public override bool RequiresComponentQuery => false;

    public RtsPhase Phase { get; internal set; } = RtsPhase.Playing;
    public int Crystals { get; internal set; } = StartingCrystals;
    public bool UseFlowFields { get; internal set; } = true;
    public bool ShowDebugOverlay { get; internal set; } = false;

    /// <summary>
    /// True while the professional shell's pause overlay owns gameplay (plan
    /// doc 35 §8). Every simulation script gates its Update on this flag via
    /// <see cref="RtsRuntimeUtil.IsPaused"/>, so the skirmish freezes exactly
    /// and resumes exactly.
    /// </summary>
    public bool Paused { get; internal set; }

    public int CrystalsMined { get; internal set; }
    public int CrystalsSpent { get; internal set; }
    public int UnitsTrained { get; internal set; }
    public int WavesStarted { get; internal set; }
    public string Message { get; internal set; } = string.Empty;
    public float MessageRemaining { get; internal set; }

    public RtsRuntime()
    {
        // Match-state holder only: no component query, no per-frame work.
        UsedInEditor = false;
        UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
    }

    public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
    {
    }

    /// <summary>
    /// Returns the scene-owned match state, registering a fresh instance on
    /// the scene's SystemsManager if one is not loaded yet. Returns null only
    /// when there is no scene to own the state.
    /// </summary>
    public static RtsRuntime? Ensure(GameScene? scene)
    {
        if (scene?.Systems == null)
            return null;

        var existing = scene.Systems.GetSystem<RtsRuntime>();
        if (existing != null)
            return existing;

        var created = new RtsRuntime { ContextScene = scene };
        scene.Systems.AddSystem(created);
        return created;
    }

    public static RtsRuntime? Find(GameScene? scene)
        => scene?.Systems == null ? null : scene.Systems.GetSystem<RtsRuntime>();

    /// <summary>Clears the match state back to a fresh skirmish.</summary>
    public void Reset()
    {
        Phase = RtsPhase.Playing;
        Crystals = StartingCrystals;
        UseFlowFields = true;
        ShowDebugOverlay = false;
        Paused = false;
        CrystalsMined = 0;
        CrystalsSpent = 0;
        UnitsTrained = 0;
        WavesStarted = 0;
        Message = string.Empty;
        MessageRemaining = 0f;
        RtsRuntimeUtil.ResetCaches();
    }

    public void ToggleFlowFields()
    {
        UseFlowFields = !UseFlowFields;
        ShowMessage(UseFlowFields
            ? "Group movement: FLOW FIELD + separation"
            : "Group movement: PER-UNIT A*", 2.2f);
    }

    public void ToggleDebugOverlay()
    {
        ShowDebugOverlay = !ShowDebugOverlay;
        ShowMessage(ShowDebugOverlay
            ? "Debug overlay ON: field arrows + separation rings"
            : "Debug overlay OFF", 2f);
    }

    public void SetVictory()
    {
        if (Phase != RtsPhase.Playing) return;
        Phase = RtsPhase.Victory;
        ShowMessage("The enemy Camp is destroyed!", 5f);
    }

    public void SetDefeat()
    {
        if (Phase != RtsPhase.Playing) return;
        Phase = RtsPhase.Defeat;
        ShowMessage("The Command Center has fallen!", 5f);
    }

    public void ShowMessage(string text, float seconds = 2.5f)
    {
        Message = text ?? string.Empty;
        MessageRemaining = Math.Max(0f, seconds);
    }

    public bool Spend(int amount)
    {
        if (amount <= 0) return true;
        if (Crystals < amount) return false;
        Crystals -= amount;
        CrystalsSpent += amount;
        return true;
    }
}

/// <summary>
/// Professional-shell support for the RTS slice (plan doc 35 §8): scene-owned
/// pause flag access, shell audio application and the binding-derived
/// controls text. Static settings mirror the other templates' shells.
/// </summary>
public static class RtsShellSettings
{
    public const float MinVolume = 0f;
    public const float MaxVolume = 1f;

    /// <summary>Master mixer-bus gain (0..1); 1 = unity gain. The engine seeds
    /// a default Master bus even when the project authors no mixer asset.</summary>
    public static float MasterVolume { get; private set; } = 1f;

    /// <summary>Sets the Master bus gain; clamped to [0, 1].</summary>
    public static void SetMasterVolume(float value) =>
        MasterVolume = Math.Clamp(value, MinVolume, MaxVolume);

    /// <summary>Nudges the Master bus gain by <paramref name="delta"/>; returns the clamped value.</summary>
    public static float AdjustMasterVolume(float delta)
    {
        SetMasterVolume(MasterVolume + delta);
        return MasterVolume;
    }
}

/// <summary>Null-safe lookups, map helpers, prefab spawning and audio helpers shared by RTS scripts.</summary>
public static class RtsRuntimeUtil
{
    private static readonly Dictionary<string, GameObject?> EntityCache = new();

    public static void ResetCaches()
    {
        EntityCache.Clear();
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
        => RtsRuntime.Ensure(scene)?.ShowMessage(text, seconds);

    /// <summary>
    /// Plays one SFX entity's <see cref="AudioComponent"/>. The authored
    /// component volume stays the source of truth: <paramref name="volumeScale"/>
    /// multiplies it for this play only (the engine captures the voice gain at
    /// play request time, so the component value is restored right after), and
    /// callers never permanently retune authored audio.
    /// </summary>
    public static void PlaySfx(GameScene? scene, string entityName, float volumeScale = 1f)
        => PlaySfx(scene, null, entityName, volumeScale);

    /// <summary>
    /// Actor-aware overload: when the acting entity carries its own
    /// <see cref="AudioComponent"/> with a clip assigned, that component plays
    /// (per-actor gain/spatialization apply); otherwise the shared scene-level
    /// SFX emitter named <paramref name="entityName"/> is used.
    /// </summary>
    public static void PlaySfx(GameScene? scene, GameObject? actor, string entityName, float volumeScale = 1f)
    {
        var audio = actor?.GetComponent<AudioComponent>();
        if (audio == null || string.IsNullOrWhiteSpace(audio.SoundPath))
            audio = FindEntity(scene, entityName)?.GetComponent<AudioComponent>();
        if (audio == null) return;

        var scale = Math.Clamp(volumeScale, 0f, 4f);
        var authored = audio.Volume;
        if (scale != 1f)
            audio.Volume = Math.Clamp(authored * scale, 0f, 1f);
        audio.Play();
        // RequestPlay captured the scaled gain at apply time; restore the
        // authored value so repeat plays with different scales stay correct.
        audio.Volume = authored;
    }

    /// <summary>
    /// Restores readable tracking on Kenney Future / Blocks labels (same
    /// spacing gotcha as doc 26). doc 35 sec. 3.3: config-time, not per-frame --
    /// records the spacing on the label (LabelComponent.FontSpacing); the
    /// engine applies it to the loaded SpriteFont once at font-load time
    /// (UICanvasComponent.LoadSprites). Idempotent, never writes the font.
    /// </summary>
    public static void TuneReadableFont(LabelComponent? label, float spacing = 1.5f)
    {
        if (label == null) return;
        if (Math.Abs(label.FontSpacing - spacing) > 0.0001f)
            label.FontSpacing = spacing;
    }

    // ------------------------------------------------------------------
    // Professional shell: pause flag, audio, controls text (plan doc 35 §8)
    // ------------------------------------------------------------------

    /// <summary>True while the shell's pause overlay owns gameplay (scripts gate their Update on this).</summary>
    public static bool IsPaused(GameScene? scene) => RtsRuntime.Find(scene)?.Paused ?? false;

    /// <summary>Sets the scene pause flag; the shell (RtsHud) owns the calls.</summary>
    public static void SetPaused(GameScene? scene, bool paused)
    {
        var runtime = RtsRuntime.Find(scene);
        if (runtime != null)
            runtime.Paused = paused;
    }

    /// <summary>
    /// Pushes <see cref="RtsShellSettings"/> into the EXISTING mixing
    /// facility: the Master bus gain (the engine seeds a default Master bus
    /// even when the project authors no mixer asset; every RTS voice routes
    /// there). Config-time frequency (settings changes + pause open), never
    /// per frame.
    /// </summary>
    public static void ApplyShellAudioSettings(GameScene? scene)
    {
        var mixer = scene?.Systems?.GetSystem<AudioSystem>()?.Mixer;
        var master = mixer?.FindBus(AudioMixer.MasterBusName);
        if (master != null)
            master.Gain = RtsShellSettings.MasterVolume;
    }

    /// <summary>
    /// Controls text generated from the ACTIVE action-map bindings (plan doc
    /// 35 §8.4); a rebind is immediately reflected. Empty when no map is
    /// loaded (headless/rootless hosts keep the authored legend).
    /// </summary>
    public static string BuildShellControlsText()
    {
        string menu = ActionKeyList("Menu");
        if (string.IsNullOrWhiteSpace(menu))
            return string.Empty;

        return
            "Select / drag: " + OrDash(ActionKeyList("Select")) + "   Add: Shift (hold)\n" +
            "Move / harvest / attack: " + OrDash(ActionKeyList("Command")) + "\n" +
            "Stop: " + OrDash(ActionKeyList("Stop")) + "   Build: " + OrDash(ActionKeyList("BuildHotkey")) +
            "   Train: " + OrDash(ActionKeyList("TrainWorker")) + " / " + OrDash(ActionKeyList("TrainSoldier")) + " / " + OrDash(ActionKeyList("TrainArcher")) + "\n" +
            "Flow field / A*: " + OrDash(ActionKeyList("ToggleFlow")) + "   Debug: " + OrDash(ActionKeyList("ToggleDebug")) + "\n" +
            "Zoom: " + OrDash(ActionKeyList("ZoomIn")) + " / " + OrDash(ActionKeyList("ZoomOut")) +
            "   Pan: WASD / arrows / pad stick\n" +
            "Pause: " + menu + "   Restart (end screen): " + OrDash(ActionKeyList("Restart"));
    }

    private static string OrDash(string value) => string.IsNullOrWhiteSpace(value) ? "-" : value;

    /// <summary>Keyboard/mouse display names of an action joined with " / ".</summary>
    public static string ActionKeyList(string actionName)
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

    /// <summary>
    /// Replaces the first keyboard binding of an action through the engine's
    /// persistent rebind facility (plan doc 35 §7:
    /// <c>InputManager.RebindAction</c> persists to the session's rebind
    /// profile). Other bindings (gamepad, extra keys) are kept.
    /// </summary>
    public static void RebindFirstKeyboardBinding(string actionName, Keys newKey)
    {
        var map = Input.Current?.ActionMap;
        if (map == null || !map.TryGet(actionName, out var action))
            return;

        var bindings = new List<InputBinding>(action.Bindings.Count);
        var replaced = false;
        foreach (var binding in action.Bindings)
        {
            if (!replaced && binding.Device == InputDevice.Keyboard)
            {
                bindings.Add(InputBinding.Key(newKey));
                replaced = true;
            }
            else
            {
                bindings.Add(binding);
            }
        }

        if (!replaced)
            bindings.Add(InputBinding.Key(newKey));

        // Persists the override to the session rebind profile automatically.
        Input.RebindAction(actionName, bindings.ToArray());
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

    // ------------------------------------------------------------------
    // Action-map select/command edges (doc 35 §6.6). Selection and orders are
    // driven by the authored Select/Command actions so rebinds and gamepads
    // work. Raw mouse buttons remain the fallback ONLY when no action map was
    // authored/loaded (headless or rootless sessions); mouse POSITION is
    // always raw — action maps cannot express it.
    // ------------------------------------------------------------------

    private static bool ActionMapLoaded => Input.Current?.ActionMap != null;

    /// <summary>Selection press edge: Select action, raw LMB when no action map.</summary>
    public static bool SelectPressedEdge()
        => ActionMapLoaded ? Input.WasPressed("Select") : LeftPressedEdge();

    /// <summary>Selection held state (drag-box tracking).</summary>
    public static bool SelectDown()
        => ActionMapLoaded ? Input.IsDown("Select") : (Input.Current?.IsLeftButtonDown ?? false);

    /// <summary>Selection release edge (click commit / drag-box commit).</summary>
    public static bool SelectReleasedEdge()
        => ActionMapLoaded ? Input.WasReleased("Select") : LeftReleasedEdge();

    /// <summary>Command edge (contextual order / placement cancel): Command action, raw RMB when no action map.</summary>
    public static bool CommandPressedEdge()
        => ActionMapLoaded ? Input.WasPressed("Command") : RightPressedEdge();

    /// <summary>True when the screen point is over a screen-space HUD button or the minimap.</summary>
    public static bool IsPointerOverHud(GameScene? scene, Vector2 screenPos)
    {
        var minimap = RtsRuntimeUtil.FindComponent<MinimapController>(scene);
        if (minimap != null && minimap.ContainsScreenPoint(screenPos))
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
