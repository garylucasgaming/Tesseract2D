using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Managers;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Scripted end-to-end verification for the Doomlike template
/// (Templates/Doomlike, docs/templates/...): manifest/input, scene/map/database,
/// raycast wiring, CC0 assets/credits, HUD, movement/look, hitscan combat,
/// enemy behaviors, pickups, exit lock/victory, death/restart and HUD API.
/// </summary>
public sealed class DoomlikeTemplateTests
{
    private const int MapWidth = 24;
    private const int MapHeight = 24;
    private const int TileSize = 64;

    private static string RepoRoot()
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    private static string ProjectRoot()
    {
        var root = RepoRoot();
        var projectRoot = Path.Combine(root, "Templates", "Doomlike");
        Assert.True(Directory.Exists(projectRoot), $"Template project not found at {projectRoot}");
        return projectRoot;
    }

    private static string GameplayAssemblyPath()
        => Path.Combine(ProjectRoot(), "Source", "Doomlike.Gameplay", "bin",
            "Debug", "net8.0", "Doomlike.Gameplay.dll");

    private static void EnsureGameplayAssemblyBuilt()
    {
        lock (typeof(DoomlikeTemplateTests))
        {
            var root = ProjectRoot();
            var dll = GameplayAssemblyPath();
            var scriptsDir = Path.Combine(root, "Content", "Assets", "Scripts");
            var csFiles = Directory.GetFiles(scriptsDir, "*.cs");
            var newestScript = csFiles.Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty(DateTime.MinValue).Max();

            if (File.Exists(dll) && File.GetLastWriteTimeUtc(dll) >= newestScript)
                return;

            var csproj = Path.Combine(root, "Source", "Doomlike.Gameplay", "Doomlike.Gameplay.csproj");
            var info = new ProcessStartInfo("dotnet", $"build \"{csproj}\" -v q --nologo --no-restore")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                var tail = string.Join("\n", output.Split('\n')
                    .Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(15));
                throw new InvalidOperationException(
                    $"Building the template's Doomlike.Gameplay assembly failed (exit {process.ExitCode}). Build tail:\n{tail}");
            }
        }
    }

    private static void LoadGameplayAssembly()
    {
        EnsureGameplayAssemblyBuilt();
        var dll = GameplayAssemblyPath();
        Assert.True(File.Exists(dll), $"Gameplay assembly not built at {dll}");
        Assembly.LoadFrom(dll);
    }

    private static Assembly GameplayAssembly()
    {
        LoadGameplayAssembly();
        return AppDomain.CurrentDomain.GetAssemblies()
            .First(a => a.GetName().Name == "Doomlike.Gameplay");
    }

    private sealed class ScriptedInputSource : IInputSource
    {
        private readonly Func<InputSnapshot> _capture;
        public ScriptedInputSource(Func<InputSnapshot> capture) => _capture = capture;
        public InputSnapshot Capture() => _capture();
    }

    private sealed class InputScript
    {
        public HashSet<Keys> Keys { get; } = new();
        public GamePadState GamePad { get; set; } = default;
        public Vector2 MousePosition { get; set; } = Vector2.Zero;
        public bool LeftButtonDown { get; set; }

        public InputSnapshot Snapshot() => new(
            MousePosition,
            leftButtonDown: LeftButtonDown,
            new KeyboardState(Keys.ToArray()),
            gamePadState: GamePad,
            hasFocus: true);
    }

    private sealed class DoomHarness : IDisposable
    {
        public GameHost Host { get; }
        public InputScript Input { get; }
        public GameScene Scene => Host.Scene!;

        public DoomHarness()
        {
            LoadGameplayAssembly();
            var root = ProjectRoot();
            var context = new EngineContext { CurrentProjectRoot = root, PlayState = true };
            context.CurrentProjectManifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
            Input = new InputScript();
            var session = new SessionGlobals(context, new ScriptedInputSource(() => Input.Snapshot()));
            Host = new GameHost(context, session, new NullFrameRenderer());

            var database = new DatabaseManager();
            database.LoadAllDatabasesFromFolder(context.DatabasePath);
            Host.LoadScene(Path.Combine(root, "Content", "Assets", "Scenes", "Level1.scene"), database);

            Host.Render();
            Host.RunFrames(2, 1f / 60f);
        }

        public void Frames(int count, float dt = 1f / 60f) => Host.RunFrames(count, dt);

        public void PressFor(int frames, params Keys[] keys)
        {
            foreach (var key in keys) Input.Keys.Add(key);
            Frames(frames);
            foreach (var key in keys) Input.Keys.Remove(key);
            Frames(2);
        }

        public void Tap(Keys key, int holdFrames = 1, int afterFrames = 2) => PressFor(holdFrames, key);

        public GameObject Player => Scene.Entities.FindByName("Player")
            ?? throw new InvalidOperationException("Player entity missing in " + Scene.SceneName);

        public GameObject Entity(string name) => Scene.Entities.FindByName(name)
            ?? throw new InvalidOperationException($"Entity {name} missing in {Scene.SceneName}");

        public TransformComponent PlayerTransform => Player.GetComponent<TransformComponent>()!;

        public void SetPlayer(float x, float y)
            => PlayerTransform.WorldPosition = new Vector2(x, y);

        public void TeleportPlayer(float x, float y)
        {
            SetPlayer(x, y);
            Frames(1);
        }

        public void SetEntity(string name, float x, float y)
        {
            var entity = Entity(name);
            entity.GetComponent<TransformComponent>()!.WorldPosition = new Vector2(x, y);
        }

        public void Dispose() => Host.Shutdown();
    }

    private static object ScriptOf(GameObject entity, string typeName)
    {
        foreach (var component in entity.Components.Values)
        {
            if (component is ScriptComponent && component.GetType().Name == typeName)
                return component;
        }
        throw new InvalidOperationException(
            $"{typeName} missing on {entity.Name} (scripts: " +
            string.Join(",", entity.Components.Values.OfType<ScriptComponent>().Select(s => s.GetType().Name)) + ")");
    }

    private static object? TryScriptOf(GameObject entity, string typeName)
        => entity.Components.Values.FirstOrDefault(c => c is ScriptComponent && c.GetType().Name == typeName);

    private static List<GameObject> EntitiesWithScript(GameScene scene, string typeName)
        => scene.Entities.GetSerializableEntities()
            .Where(e => e != null && TryScriptOf(e, typeName) != null)
            .ToList();

    private static object ScriptInScene(GameScene scene, string typeName)
    {
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null) continue;
            var script = TryScriptOf(entity, typeName);
            if (script != null) return script;
        }
        throw new InvalidOperationException($"No {typeName} script found in scene {scene.SceneName}");
    }

    private static void DeactivateEnemiesExcept(GameScene scene, params string[] keep)
    {
        var keepSet = new HashSet<string>(keep, StringComparer.Ordinal);
        foreach (var entity in EntitiesWithScript(scene, "DoomEnemy"))
        {
            if (!keepSet.Contains(entity.Name))
                entity.isActive = false;
        }
    }

    private static object PlayerScript(DoomHarness h) => ScriptOf(h.Player, "DoomPlayer");
    private static object HudScript(DoomHarness h) => ScriptOf(h.Entity("Hud"), "DoomHud");

    private static object PropObj(object target, string name)
    {
        var type = target.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null) return prop.GetValue(target)!;
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{type.Name}.{name} missing");
        return field.GetValue(target)!;
    }

    private static T Prop<T>(object target, string name) => (T)PropObj(target, name);

    private static object? Call(object target, string method, params object?[] args)
    {
        var info = target.GetType().GetMethod(method, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{target.GetType().Name}.{method} missing");
        return info.Invoke(target, args);
    }

    private static object? CallStatic(Type type, string method, params object?[] args)
    {
        var info = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{type.Name}.{method} missing");
        return info.Invoke(null, args);
    }

    private static void SetPrivateField(object target, string name, object value)
    {
        var field = target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{target.GetType().Name}.{name} missing");
        field.SetValue(target, value);
    }

    private static T ComponentOf<T>(GameObject entity) where T : Engine.Core.ECS.GameComponent
        => entity.GetComponent<T>() ?? throw new InvalidOperationException($"{typeof(T).Name} missing on {entity.Name}");

    private static string LabelText(GameScene scene, string entityName)
        => ComponentOf<LabelComponent>(scene.Entities.FindByName(entityName)!).Text;

    private static LabelComponent LabelOf(GameScene scene, string entityName)
        => ComponentOf<LabelComponent>(scene.Entities.FindByName(entityName)!);

    private static TransformComponent TransformOf(GameScene scene, string entityName)
        => ComponentOf<TransformComponent>(scene.Entities.FindByName(entityName)!);

    private static Vector2 ScaleOf(GameScene scene, string entityName)
        => TransformOf(scene, entityName).Scale;

    private static Map ActiveMap(DoomHarness h) => Assert.Single(h.Scene.SceneMaps);

    private static (int Width, int Height) PngSize(string path)
    {
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length >= 24, $"PNG too small: {path}");
        Assert.Equal(0x89, bytes[0]);
        Assert.Equal((byte)'P', bytes[1]);
        Assert.Equal((byte)'N', bytes[2]);
        Assert.Equal((byte)'G', bytes[3]);
        int width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        int height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
        return (width, height);
    }

    // ------------------------------------------------------------------ tests

    [Fact]
    public void ManifestAndInputMapDefineSingleSceneAndAllActions()
    {
        var root = ProjectRoot();
        var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
        Assert.Equal("Doomlike", manifest.ProjectName);
        Assert.Equal(new[] { "Content/Assets/Scenes/Level1.scene" }, manifest.RegisteredScenes);
        Assert.Equal("Content/Assets/Scenes/Level1.scene", manifest.StartupScene);
        Assert.Equal(1280, manifest.Rendering.TargetWidth);
        Assert.Equal(720, manifest.Rendering.TargetHeight);
        Assert.Equal("DesktopGL", manifest.Rendering.GraphicsBackend);

        var path = Path.Combine(root, "Content", "GameplayInput.inputactions");
        var map = GameplayInputActionMapSerializer.Load(path);
        foreach (var action in new[] { "MoveForward", "Strafe", "Turn", "Fire", "Interact", "Restart" })
            Assert.True(map.TryGet(action, out _), $"Missing input action {action}");

        map.TryGet("MoveForward", out var forward);
        Assert.Contains(forward.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "W" && b.Sign > 0);
        Assert.Contains(forward.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "S" && b.Sign < 0);

        map.TryGet("Strafe", out var strafe);
        Assert.Contains(strafe.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "D" && b.Sign > 0);
        Assert.Contains(strafe.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "A" && b.Sign < 0);

        map.TryGet("Turn", out var turn);
        Assert.Contains(turn.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Right" && b.Sign > 0);
        Assert.Contains(turn.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Left" && b.Sign < 0);
        Assert.Contains(turn.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "Axis2");

        map.TryGet("Fire", out var fire);
        Assert.Contains(fire.Bindings, b => b.Device == InputDevice.Mouse && b.Code == "Left");
        Assert.Contains(fire.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Space");
        Assert.Contains(fire.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "F");
        Assert.Contains(fire.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "X");

        map.TryGet("Interact", out var interact);
        Assert.Contains(interact.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "E");
        Assert.Contains(interact.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Enter");
        Assert.Contains(interact.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "A");

        map.TryGet("Restart", out var restart);
        Assert.Contains(restart.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "R");
        Assert.Contains(restart.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "Back");
    }

    [Fact]
    public void SceneMapDatabaseAndRaycastWiringMatchSpec()
    {
        using var h = new DoomHarness();
        var map = ActiveMap(h);

        Assert.Equal("Level1Map", map.MapName);
        Assert.Equal(MapWidth, map.Width);
        Assert.Equal(MapHeight, map.Height);
        Assert.Equal(TileSize, map.TileSize);
        Assert.Equal(MapGridType.Square, map.GridType);
        Assert.True(map.CollisionEnabled);
        Assert.Equal("doom_walls", map.TileSetPath);
        Assert.Equal(Vector2.Zero, map.Origin);
        Assert.Equal("DoomTiles", map.TileDatabaseName);
        Assert.Equal(string.Empty, map.SprSheetPath);
        Assert.Equal(0, map.SprCellWidth);
        Assert.Equal(0, map.SprCellHeight);

        var db = map.TileDatabase;
        Assert.NotNull(db);
        Assert.Equal("DoomTiles", db!.Name);
        Assert.Equal("TileDataComponent", db.DatabaseType);
        Assert.Equal(3, db.ComponentDatabase.Count);
        foreach (var row in db.ComponentDatabase.Values)
        {
            var tile = Assert.IsType<TileDataComponent>(row);
            Assert.True(tile.hasCollider, $"Database tile {tile.DisplayName} must be a collider");
            Assert.Equal(TileSize, tile.TileSize);
        }

        Assert.Equal(new[] { 1, 2, 3 }, map.TileIndexDataDictionary.Keys.OrderBy(k => k).ToArray());
        foreach (var kvp in map.TileIndexDataDictionary)
        {
            var tile = Assert.IsType<TileDataComponent>(kvp.Value);
            Assert.True(tile.hasCollider);
            Assert.Equal(TileSize, tile.TileSize);
            Assert.Contains(db.ComponentDatabase.Values, row => row.AssetID == tile.AssetID);
        }
        Assert.Equal(
            db.ComponentDatabase.Values.Select(r => r.AssetID).OrderBy(g => g).ToArray(),
            map.TileIndexDataDictionary.Values.Select(r => r.AssetID).OrderBy(g => g).ToArray());

        // Outer ring is solid collider walls; interior spawn cell is open.
        for (int x = 0; x < MapWidth; x++)
        {
            Assert.True(map.IsCellColliderSolid(x, 0), $"Top edge cell ({x},0) should be solid");
            Assert.True(map.IsCellColliderSolid(x, MapHeight - 1), $"Bottom edge cell ({x},{MapHeight - 1}) should be solid");
        }
        for (int y = 0; y < MapHeight; y++)
        {
            Assert.True(map.IsCellColliderSolid(0, y), $"Left edge cell (0,{y}) should be solid");
            Assert.True(map.IsCellColliderSolid(MapWidth - 1, y), $"Right edge cell ({MapWidth - 1},{y}) should be solid");
        }
        Assert.False(map.IsCellColliderSolid(3, 2));

        // All floor cells are connected to the spawn area and rows 1..3 wall material variants are compatible.
        int floorCount = 0;
        for (int y = 0; y < MapHeight; y++)
        for (int x = 0; x < MapWidth; x++)
            if (!map.IsCellColliderSolid(x, y)) floorCount++;
        Assert.True(floorCount > 200, $"Unexpectedly small floor count {floorCount}");
        var visited = new bool[MapWidth, MapHeight];
        var queue = new Queue<(int X, int Y)>();
        visited[3, 2] = true;
        queue.Enqueue((3, 2));
        int reachable = 0;
        while (queue.Count > 0)
        {
            var (cx, cy) = queue.Dequeue();
            reachable++;
            foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                int nx = cx + dx, ny = cy + dy;
                if (nx < 0 || ny < 0 || nx >= MapWidth || ny >= MapHeight) continue;
                if (visited[nx, ny] || map.IsCellColliderSolid(nx, ny)) continue;
                visited[nx, ny] = true;
                queue.Enqueue((nx, ny));
            }
        }
        Assert.Equal(floorCount, reachable);

        // Entity counts and authored names.
        var enemies = EntitiesWithScript(h.Scene, "DoomEnemy");
        Assert.Equal(6, enemies.Count);
        Assert.Equal(3, enemies.Count(e => Prop<string>(ScriptOf(e, "DoomEnemy"), "EnemyKind") == "Chaser"));
        Assert.Equal(2, enemies.Count(e => Prop<string>(ScriptOf(e, "DoomEnemy"), "EnemyKind") == "Ranged"));
        Assert.Equal(1, enemies.Count(e => Prop<string>(ScriptOf(e, "DoomEnemy"), "EnemyKind") == "Tank"));
        foreach (var name in new[] { "Imp1", "Imp2", "Imp3" })
            Assert.Equal("Chaser", Prop<string>(ScriptOf(h.Entity(name), "DoomEnemy"), "EnemyKind"));
        foreach (var name in new[] { "Cultist1", "Cultist2" })
            Assert.Equal("Ranged", Prop<string>(ScriptOf(h.Entity(name), "DoomEnemy"), "EnemyKind"));
        Assert.Equal("Tank", Prop<string>(ScriptOf(h.Entity("Brute1"), "DoomEnemy"), "EnemyKind"));

        var pickups = EntitiesWithScript(h.Scene, "DoomPickup");
        Assert.Equal(6, pickups.Count);
        Assert.Equal(3, pickups.Count(e => Prop<string>(ScriptOf(e, "DoomPickup"), "PickupKind") == "Health"));
        Assert.Equal(3, pickups.Count(e => Prop<string>(ScriptOf(e, "DoomPickup"), "PickupKind") == "Ammo"));
        foreach (var name in new[] { "PickupHealth1", "PickupHealth2", "PickupHealth3" })
        {
            var pickupScript = ScriptOf(h.Entity(name), "DoomPickup");
            Assert.Equal("Health", Prop<string>(pickupScript, "PickupKind"));
            Assert.Equal(25, Prop<int>(pickupScript, "Amount"));
        }
        foreach (var name in new[] { "PickupAmmo1", "PickupAmmo2", "PickupAmmo3" })
        {
            var pickupScript = ScriptOf(h.Entity(name), "DoomPickup");
            Assert.Equal("Ammo", Prop<string>(pickupScript, "PickupKind"));
            Assert.Equal(12, Prop<int>(pickupScript, "Amount"));
        }

        Assert.Single(EntitiesWithScript(h.Scene, "DoomExit"));
        Assert.Equal("ExitSwitch", h.Entity("ExitSwitch").Name);
        Assert.Single(EntitiesWithScript(h.Scene, "DoomPlayer"));
        Assert.Single(EntitiesWithScript(h.Scene, "DoomHud"));

        var audioEntities = h.Scene.Entities.GetSerializableEntities()
            .Where(e => e != null && e.GetComponent<AudioComponent>() != null)
            .ToList();
        Assert.Equal(12, audioEntities.Count);
        foreach (var name in new[]
        {
            "SfxShot", "SfxHit", "SfxEnemyDie", "SfxPlayerHurt", "SfxPickup", "SfxExit",
            "SfxDenied", "SfxWin", "SfxLose", "SfxEnemyAlert", "SfxFireball", "MusicAmbient",
        })
            Assert.NotNull(ComponentOf<AudioComponent>(h.Entity(name)));
        Assert.True(ComponentOf<AudioComponent>(h.Entity("MusicAmbient")).IsLooping);
        Assert.True(ComponentOf<AudioComponent>(h.Entity("MusicAmbient")).PlayOnStart);

        // Raycast render wiring: system registered, frame override active in play mode.
        var raycastSystem = h.Scene.Systems.GetSystem<RaycastRenderSystem>();
        Assert.NotNull(raycastSystem);
        Assert.True(h.Scene.Systems.RaycastRenderOverrideActive);
        Assert.True(raycastSystem!.IsFrameOverrideActive);

        var view = h.Player.GetComponent<RaycastViewComponent>();
        Assert.NotNull(view);
        Assert.True(view!.isEnabled);
        Assert.Equal(66f, view.FovDegrees, 3);
        Assert.Equal(960f, view.ViewDistance, 3);
        Assert.True(view.DistanceShading > 0f);
        Assert.Null(h.Player.GetComponent<GameCameraComponent>());
        Assert.False(h.Scene.HasActiveCamera);

        var playerPos = h.PlayerTransform.WorldPosition;
        Assert.Equal(new Vector2(3 * TileSize + 32, 2 * TileSize + 32), playerPos);
        Assert.Equal(playerPos, RaycastRenderSystem.ResolveEye(h.Scene, view));

        var hit = RaycastRenderSystem.CastRay(
            map.Width, map.Height, map.IsCellColliderSolid,
            playerPos.X / TileSize, playerPos.Y / TileSize,
            1f, 0f, float.MaxValue);
        Assert.True(hit.Hit);
        Assert.True(hit.PerpCells > 0f);
        Assert.Equal(23, hit.CellX);
        Assert.Equal(2, hit.CellY);
    }

    [Fact]
    public void AssetsCreditsAndLicensesCoverDoomlikeTemplate()
    {
        var root = ProjectRoot();
        var textures = Path.Combine(root, "Content", "Assets", "Textures");
        Assert.Equal((256, 64), PngSize(Path.Combine(textures, "doom_walls.png")));
        Assert.Equal((512, 64), PngSize(Path.Combine(textures, "doom_sprites.png")));
        Assert.Equal((32, 32), PngSize(Path.Combine(textures, "ui_panel.png")));
        Assert.Equal((16, 16), PngSize(Path.Combine(textures, "ui_accent.png")));
        Assert.Equal((40, 40), PngSize(Path.Combine(textures, "crosshair.png")));
        Assert.Equal((200, 130), PngSize(Path.Combine(textures, "weapon_blaster.png")));

        var sheetPath = Path.Combine(root, "Content", "Assets", "Spritesheets", "doom_sprites.sprsheet");
        var sheet = SpritesheetSerializer.Load(sheetPath);
        Assert.Equal("doom_sprites", sheet.Name);
        Assert.Equal("doom_sprites", sheet.TexturePath);
        Assert.Equal(64, sheet.CellWidth);
        Assert.Equal(64, sheet.CellHeight);
        Assert.Equal(0, sheet.Spacing);
        Assert.Equal(0, sheet.Margin);
        Assert.Equal(8, sheet.Slices.Count);
        Assert.Equal(
            new[] { "imp", "cultist", "brute", "medkit", "ammo", "exit_switch", "fireball", "player_shot" },
            sheet.Slices.OrderBy(s => s.Index).Select(s => s.Name).ToArray());
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6, 7 },
            sheet.Slices.OrderBy(s => s.Index).Select(s => s.Index).ToArray());

        // Enemy billboard tweens are Curve-tool assets under Content/Assets/Curves.
        var curvesDir = Path.Combine(root, "Content", "Assets", "Curves");
        var hitCurve = CurveSerializer.Load(Path.Combine(curvesDir, "enemy_hit_wobble.curve"));
        Assert.Equal("enemy_hit_wobble", hitCurve.Name);
        Assert.Equal(5, hitCurve.Keyframes.Count);
        Assert.Equal(1f, hitCurve.Evaluate(0f), 3);
        Assert.True(hitCurve.Evaluate(0.5f) < 0f, "Hit wobble curve should overshoot negative for the spring-back");
        Assert.Equal(0f, hitCurve.Evaluate(1f), 3);
        var attackCurve = CurveSerializer.Load(Path.Combine(curvesDir, "enemy_attack_pulse.curve"));
        Assert.Equal("enemy_attack_pulse", attackCurve.Name);
        Assert.True(attackCurve.Evaluate(0.5f) > 0.9f, "Attack pulse curve should peak mid-tween");
        Assert.Equal(0f, attackCurve.Evaluate(0f), 3);
        var breathCurve = CurveSerializer.Load(Path.Combine(curvesDir, "enemy_idle_breath.curve"));
        Assert.Equal("enemy_idle_breath", breathCurve.Name);
        Assert.True(breathCurve.Evaluate(0.25f) > 0f);
        Assert.True(breathCurve.Evaluate(0.75f) < 0f);
        Assert.Equal(0f, breathCurve.Evaluate(0f), 3);

        var font = Path.Combine(root, "Content", "Assets", "Fonts", "Kenney Future.ttf");
        Assert.True(File.Exists(font), $"Missing font {font}");
        Assert.True(new FileInfo(font).Length > 0);

        foreach (var wav in new[]
        {
            "sfx_shot", "sfx_hit", "sfx_enemy_die", "sfx_player_hurt", "sfx_pickup",
            "sfx_exit", "sfx_denied", "sfx_win", "sfx_lose", "sfx_enemy_alert", "sfx_fireball", "music_engine_loop",
        })
        {
            var file = Path.Combine(root, "Content", "Assets", "Audio", wav + ".wav");
            Assert.True(File.Exists(file), $"Missing audio {wav}.wav");
            var bytes = File.ReadAllBytes(file);
            Assert.True(bytes.Length > 44, $"Audio {wav}.wav is empty");
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
        }

        var credits = File.ReadAllText(Path.Combine(root, "CREDITS.md"));
        Assert.Contains("Tiny Dungeon", credits);
        Assert.Contains("Kenney Fonts", credits);
        Assert.Contains("CC0", credits);
        foreach (var expected in new[]
        {
            "doom_walls.png", "doom_sprites.png", "doom_sprites.sprsheet",
            "ui_panel.png", "ui_accent.png", "crosshair.png", "weapon_blaster.png", "Kenney Future.ttf",
            "sfx_shot.wav", "sfx_hit.wav", "sfx_enemy_die.wav", "sfx_player_hurt.wav",
            "sfx_pickup.wav", "sfx_exit.wav", "sfx_denied.wav", "sfx_win.wav",
            "sfx_lose.wav", "sfx_enemy_alert.wav", "sfx_fireball.wav", "music_engine_loop.wav",
        })
            Assert.Contains(expected, credits);

        foreach (var license in new[]
        {
            "Licenses/kenney_tiny-dungeon_License.txt",
            "Licenses/kenney_kenney-fonts_License.txt",
            "Licenses/doomlike-derived-assets_CC0.txt",
            "Licenses/doomlike-synthesized-audio_CC0.txt",
        })
        {
            var file = Path.Combine(root, license);
            Assert.True(File.Exists(file), $"Missing {license}");
            Assert.True(new FileInfo(file).Length > 0, $"Empty {license}");
        }

        var licensingDoc = Path.Combine(RepoRoot(), "docs", "templates", "30-licensing-and-credits.md");
        Assert.True(File.Exists(licensingDoc), $"Missing {licensingDoc}");
        Assert.Contains("Doomlike", File.ReadAllText(licensingDoc));
    }

    [Fact]
    public void HudCanvasLayoutInitialTextFontsAndHiddenPanels()
    {
        using var h = new DoomHarness();

        var canvasEntity = h.Entity("HUDCanvas");
        var canvas = ComponentOf<UICanvasComponent>(canvasEntity);
        Assert.Equal(UISpace.Screen, canvas.Space);
        Assert.Equal(DrawLayer.UI, canvas.CanvasDrawLayer);
        Assert.Equal(21, canvas.ChildElements.Count);
        Assert.Equal(21, h.Scene.Entities.GetSerializableEntities().Count(e => e != null && e.ParentId == canvasEntity.Id));

        var labelNames = new[]
        {
            "ObjectiveTitleLabel", "ObjectiveLabel", "ControlsLabel", "HealthLabel", "AmmoLabel", "KillsLabel",
            "PromptLabel", "MessageLabel", "EndTitleLabel", "EndSubtitleLabel", "EndHintLabel",
        };
        foreach (var name in labelNames)
        {
            var entity = h.Entity(name);
            Assert.Equal(canvasEntity.Id, entity.ParentId);
            var label = ComponentOf<LabelComponent>(entity);
            Assert.Equal("Kenney Future", label.FontAssetPath);
            Assert.True(label.TextSize >= 19f, $"{name} TextSize {label.TextSize} should be readable");
            if (label.Font != null)
                Assert.Equal(2, Convert.ToInt32(label.Font.Spacing));
        }

        // Key status/title sizes.
        foreach (var name in new[] { "HealthLabel", "AmmoLabel", "KillsLabel", "ObjectiveTitleLabel", "EndTitleLabel" })
            Assert.True(LabelOf(h.Scene, name).TextSize >= 30f, $"{name} should be >= 30");

        foreach (var name in new[]
        {
            "ObjectivePanel", "ObjectiveAccent", "ControlsPanel", "StatusPanel", "StatusAccent",
            "PromptPanel", "MessagePanel", "EndPanel",
        })
        {
            var entity = h.Entity(name);
            Assert.Equal(canvasEntity.Id, entity.ParentId);
            Assert.NotNull(entity.GetComponent<PanelComponent>());
        }
        Assert.NotNull(h.Entity("Crosshair").GetComponent<UIImageComponent>());
        Assert.NotNull(h.Entity("WeaponOverlay").GetComponent<UIImageComponent>());

        // Initial status/objective/controls text.
        Assert.Equal("HEALTH 100", LabelText(h.Scene, "HealthLabel"));
        Assert.Equal("AMMO 24", LabelText(h.Scene, "AmmoLabel"));
        Assert.Equal("DEMONS 0/6", LabelText(h.Scene, "KillsLabel"));
        Assert.Equal("OBJECTIVE", LabelText(h.Scene, "ObjectiveTitleLabel"));
        Assert.Contains("Destroy all demons", LabelText(h.Scene, "ObjectiveLabel"));
        Assert.Contains("Remaining: 6", LabelText(h.Scene, "ObjectiveLabel"));
        Assert.Contains("WASD", LabelText(h.Scene, "ControlsLabel"));
        Assert.Contains("MOUSE", LabelText(h.Scene, "ControlsLabel"));
        Assert.Contains("LMB / SPACE / F", LabelText(h.Scene, "ControlsLabel"));
        Assert.Contains("Restart", LabelText(h.Scene, "ControlsLabel"));
        Assert.Equal(string.Empty, LabelText(h.Scene, "MessageLabel"));
        Assert.Equal(string.Empty, LabelText(h.Scene, "PromptLabel"));

        // Transient/message/prompt/end-screen panels and their labels start hidden via scale 0.
        foreach (var name in new[]
        {
            "PromptPanel", "PromptLabel", "MessagePanel", "MessageLabel",
            "EndPanel", "EndTitleLabel", "EndSubtitleLabel", "EndHintLabel",
        })
            Assert.Equal(Vector2.Zero, ScaleOf(h.Scene, name));

        // Visible panels/images are scaled in and use the authored UI textures.
        foreach (var name in new[] { "ObjectivePanel", "ControlsPanel", "StatusPanel", "Crosshair", "WeaponOverlay" })
            Assert.True(ScaleOf(h.Scene, name).X > 0f && ScaleOf(h.Scene, name).Y > 0f);

        var crosshair = ComponentOf<SpriteComponent>(h.Entity("Crosshair"));
        Assert.True(crosshair.isUI);
        Assert.Equal("crosshair", crosshair.TexturePath);
        Assert.Equal(-1, crosshair.SliceIndex);
        Assert.Equal(DrawLayer.UI, crosshair.SortingLayer);
        Assert.Equal(0.9f, crosshair.LayerDepth, 3);

        var weapon = ComponentOf<SpriteComponent>(h.Entity("WeaponOverlay"));
        Assert.True(weapon.isUI);
        Assert.Equal("weapon_blaster", weapon.TexturePath);
        Assert.Equal(-1, weapon.SliceIndex);
        Assert.Equal(DrawLayer.UI, weapon.SortingLayer);

        // Weapon overlay must be listed before StatusPanel in ChildElements so the status bar covers its base.
        int weaponIndex = canvas.ChildElements.FindIndex(c => c?.gameObject?.Name == "WeaponOverlay");
        int statusIndex = canvas.ChildElements.FindIndex(c => c?.gameObject?.Name == "StatusPanel");
        Assert.True(weaponIndex >= 0, "WeaponOverlay missing from canvas ChildElements");
        Assert.True(statusIndex > weaponIndex, "WeaponOverlay should precede StatusPanel in ChildElements");
    }

    [Fact]
    public void HudScalesToLiveGameViewport()
    {
        using var h = new DoomHarness();

        // Editor play area smaller than the authored 1280x720 target (16:9 fit).
        h.Scene.Session!.SetViewport(new Microsoft.Xna.Framework.Graphics.Viewport(0, 0, 1138, 640));
        h.Frames(2);

        float expected = MathF.Min(1138f / 1280f, 640f / 720f);
        foreach (var name in new[] { "ObjectivePanel", "ControlsPanel", "StatusPanel", "Crosshair", "WeaponOverlay" })
        {
            var transform = ComponentOf<TransformComponent>(h.Entity(name));
            Assert.Equal(expected, transform.Scale.X, 3);
            Assert.Equal(expected, transform.Scale.Y, 3);
            Assert.True(transform.X >= 0f && transform.X + transform.SizeX * transform.Scale.X <= 1138f + 0.5f,
                $"{name} should fit horizontally inside the live viewport");
            Assert.True(transform.Y >= 0f && transform.Y + transform.SizeY * transform.Scale.Y <= 640f + 0.5f,
                $"{name} should fit vertically inside the live viewport");
        }

        Assert.Equal(expected, ComponentOf<TransformComponent>(h.Entity("HealthLabel")).Scale.X, 3);
        Assert.Equal(Vector2.Zero, ScaleOf(h.Scene, "MessagePanel"));
        Assert.Equal(Vector2.Zero, ScaleOf(h.Scene, "EndPanel"));

        // Returning to the authored resolution restores the baseline layout scale.
        h.Scene.Session.SetViewport(new Microsoft.Xna.Framework.Graphics.Viewport(0, 0, 1280, 720));
        h.Frames(2);
        Assert.Equal(1f, ComponentOf<TransformComponent>(h.Entity("StatusPanel")).Scale.X, 3);
    }

    [Fact]
    public void PlayerMovesStrafesTurnsAndCollidesWithWalls()
    {
        using var h = new DoomHarness();
        DeactivateEnemiesExcept(h.Scene);
        var player = PlayerScript(h);

        Assert.Equal(0f, Prop<float>(player, "Yaw"), 4);
        Assert.Equal(new Vector2(224, 160), h.PlayerTransform.WorldPosition);

        // W moves forward along +X from spawn (yaw 0).
        h.Input.Keys.Add(Keys.W);
        h.Frames(10);
        h.Input.Keys.Remove(Keys.W);
        h.Frames(1);
        var afterW = h.PlayerTransform.WorldPosition;
        Assert.True(afterW.X > 224f + 20f, $"W should move +X (now {afterW})");
        Assert.InRange(afterW.Y, 159f, 161f);

        // S moves backward (-X).
        h.Input.Keys.Add(Keys.S);
        h.Frames(10);
        h.Input.Keys.Remove(Keys.S);
        h.Frames(1);
        var afterS = h.PlayerTransform.WorldPosition;
        Assert.True(afterS.X < afterW.X - 20f, $"S should move -X (from {afterW} to {afterS})");

        // D strafes +Y, A strafes -Y.
        h.TeleportPlayer(224, 160);
        h.Input.Keys.Add(Keys.D);
        h.Frames(10);
        h.Input.Keys.Remove(Keys.D);
        h.Frames(1);
        var afterD = h.PlayerTransform.WorldPosition;
        Assert.True(afterD.Y > 160f + 20f, $"D should strafe +Y (now {afterD})");
        Assert.InRange(afterD.X, 223f, 225f);

        h.TeleportPlayer(224, 160);
        h.Input.Keys.Add(Keys.A);
        h.Frames(10);
        h.Input.Keys.Remove(Keys.A);
        h.Frames(1);
        var afterA = h.PlayerTransform.WorldPosition;
        Assert.True(afterA.Y < 160f - 20f, $"A should strafe -Y (now {afterA})");

        // Wall collision: teleport beside the east border wall, push W for a long time, no tunneling.
        h.TeleportPlayer(1440, 160);
        h.Input.Keys.Add(Keys.W);
        h.Frames(90);
        h.Input.Keys.Remove(Keys.W);
        h.Frames(1);
        var afterWall = h.PlayerTransform.WorldPosition;
        Assert.True(afterWall.X > 1440f, "Player should approach the wall");
        Assert.True(afterWall.X <= 1472f - 16f + 0.5f, $"Player tunneled into the wall at X={afterWall.X}");
        Assert.InRange(afterWall.Y, 159f, 161f);
        var map = ActiveMap(h);
        int cellX = (int)MathF.Floor(afterWall.X / TileSize);
        int cellY = (int)MathF.Floor(afterWall.Y / TileSize);
        Assert.False(map.IsCellColliderSolid(cellX, cellY));
        foreach (var angle in new[] { 0f, MathF.PI / 4f, MathF.PI / 2f, 3f * MathF.PI / 4f, MathF.PI, 5f * MathF.PI / 4f, 3f * MathF.PI / 2f, 7f * MathF.PI / 4f })
        {
            var sample = afterWall + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 15.5f;
            Assert.False(map.IsCellColliderSolid(
                (int)MathF.Floor(sample.X / TileSize), (int)MathF.Floor(sample.Y / TileSize)),
                "Collision circle should stay out of solid cells");
        }

        // Turning right increases yaw; view yaw mirrors script yaw.
        h.TeleportPlayer(224, 160);
        float yawBefore = Prop<float>(player, "Yaw");
        h.Input.Keys.Add(Keys.Right);
        h.Frames(10);
        h.Input.Keys.Remove(Keys.Right);
        h.Frames(1);
        float yawAfterRight = Prop<float>(player, "Yaw");
        Assert.True(yawAfterRight > yawBefore + 0.05f, $"Right turn should increase yaw ({yawBefore} -> {yawAfterRight})");
        var view = h.Player.GetComponent<RaycastViewComponent>()!;
        Assert.Equal(yawAfterRight, view.ViewYawRadians, 4);

        // Turning left decreases yaw.
        h.Input.Keys.Add(Keys.Left);
        h.Frames(5);
        h.Input.Keys.Remove(Keys.Left);
        h.Frames(1);
        float yawAfterLeft = Prop<float>(player, "Yaw");
        Assert.True(yawAfterLeft < yawAfterRight - 0.02f, $"Left turn should decrease yaw ({yawAfterRight} -> {yawAfterLeft})");
        Assert.Equal(yawAfterLeft, view.ViewYawRadians, 4);

        // MouseDelta.X changes yaw (InputSnapshot mouse position delta over one frame).
        float yawBeforeMouse = Prop<float>(player, "Yaw");
        h.Input.MousePosition = new Vector2(100f, 0f);
        h.Frames(1);
        float yawAfterMouse = Prop<float>(player, "Yaw");
        float expectedDelta = 100f * Prop<float>(player, "MouseSensitivity");
        Assert.Equal(yawBeforeMouse + expectedDelta, yawAfterMouse, 3);
        Assert.Equal(yawAfterMouse, view.ViewYawRadians, 4);
        h.Input.MousePosition = Vector2.Zero;
        h.Frames(1);

        // HUD reflects health/ammo mutations done through player methods.
        Call(player, "TakeDamage", 15);
        Assert.Equal(85, Prop<int>(player, "Health"));
        Assert.Equal("HEALTH 85", LabelText(h.Scene, "HealthLabel"));

        Call(player, "AddAmmo", 8);
        Assert.Equal(32, Prop<int>(player, "Ammo"));
        Assert.Equal("AMMO 32", LabelText(h.Scene, "AmmoLabel"));

        Call(player, "AddAmmo", 999);
        Assert.Equal(Prop<int>(player, "MaxAmmo"), Prop<int>(player, "Ammo"));
        Assert.Equal("AMMO 72", LabelText(h.Scene, "AmmoLabel"));

        Call(player, "AddHealth", 999);
        Assert.Equal(100, Prop<int>(player, "Health"));
        Assert.Equal("HEALTH 100", LabelText(h.Scene, "HealthLabel"));
    }

    [Fact]
    public void HitscanFireConsumesAmmoHonorsCooldownKillsImpAndReportsEmptyAmmo()
    {
        using var h = new DoomHarness();
        DeactivateEnemiesExcept(h.Scene, "Imp1");
        var player = PlayerScript(h);
        var impEntity = h.Entity("Imp1");
        var imp = ScriptOf(impEntity, "DoomEnemy");

        Assert.Equal(24, Prop<int>(player, "Ammo"));
        Assert.Equal(0, Prop<int>(player, "Kills"));
        Assert.Equal(30, Prop<int>(imp, "CurrentHealth"));
        Assert.Equal(new Vector2(800, 160), impEntity.GetComponent<TransformComponent>()!.WorldPosition);

        // First shot (Space): ammo 24 -> 23, Imp1 30 -> 6, and a visible
        // friendly plasma bolt spawns toward the hitscan impact point.
        h.Tap(Keys.Space);
        Assert.Equal(23, Prop<int>(player, "Ammo"));
        Assert.Equal(6, Prop<int>(imp, "CurrentHealth"));
        Assert.Equal("AMMO 23", LabelText(h.Scene, "AmmoLabel"));
        Assert.Equal(string.Empty, LabelText(h.Scene, "MessageLabel"));

        // Hit reaction tween: CurveTweenComponents (hit on the enemy, attack/breath
        // on its children) drive the Imp billboard squash/spring.
        Assert.True(Prop<bool>(imp, "TweensReady"), "Enemy should bind its hit/attack/breath tween components");
        Assert.True(Prop<bool>(imp, "CurvesLoaded"), "CurvesLoaded alias should mirror TweensReady");
        var hitTween = ComponentOf<CurveTweenComponent>(impEntity);
        Assert.Equal("enemy_hit_wobble", hitTween.CurvePath);
        Assert.Equal(0.3f, hitTween.Duration, 3);
        Assert.Equal(CurveTweenLoopMode.Once, hitTween.LoopMode);
        Assert.False(hitTween.PlayOnStart);
        Assert.True(hitTween.IsPlaying, "Hit should have restarted the hit tween");
        var attackTween = ComponentOf<CurveTweenComponent>(h.Entity("Imp1AttackTween"));
        Assert.Equal("enemy_attack_pulse", attackTween.CurvePath);
        Assert.Equal(0.16f, attackTween.Duration, 3);
        Assert.Equal(CurveTweenLoopMode.Once, attackTween.LoopMode);
        Assert.False(attackTween.PlayOnStart);
        var breathTween = ComponentOf<CurveTweenComponent>(h.Entity("Imp1BreathTween"));
        Assert.Equal("enemy_idle_breath", breathTween.CurvePath);
        Assert.Equal(CurveTweenLoopMode.Loop, breathTween.LoopMode);
        Assert.True(breathTween.PlayOnStart);
        Assert.True(breathTween.IsPlaying, "Breath tween should auto-play in play mode");
        var impTransform = impEntity.GetComponent<TransformComponent>()!;
        Assert.True(impTransform.ScaleX > 1.04f, "Hit tween should briefly stretch enemy width");
        Assert.True(impTransform.ScaleY < 0.98f, "Hit tween should briefly squash enemy height");

        var shots = EntitiesWithScript(h.Scene, "DoomProjectile");
        var playerShot = Assert.Single(shots);
        var playerShotScript = ScriptOf(playerShot, "DoomProjectile");
        Assert.True(Prop<bool>(playerShotScript, "Friendly"));
        Assert.Equal(0, Prop<int>(playerShotScript, "Damage"));
        var playerShotSprite = playerShot.GetComponent<SpriteComponent>()!;
        Assert.Equal("doom_sprites", playerShotSprite.SpriteSheetPath);
        Assert.Equal(7, playerShotSprite.SliceIndex);
        Assert.True(playerShot.GetComponent<TransformComponent>()!.WorldPosition.X > 224f,
            "Player plasma bolt should spawn ahead of the eye");

        // Immediate second shot is blocked by cooldown.
        h.Tap(Keys.Space);
        Assert.Equal(23, Prop<int>(player, "Ammo"));
        Assert.Equal(6, Prop<int>(imp, "CurrentHealth"));
        Assert.False(Prop<bool>(imp, "IsDead"));

        // Wait out cooldown, fire again: Imp1 dies, kills increments, ammo 23 -> 22.
        h.Frames(20);
        Assert.InRange(impTransform.ScaleX, 0.97f, 1.03f);
        Assert.DoesNotContain(EntitiesWithScript(h.Scene, "DoomProjectile"),
            e => Prop<bool>(ScriptOf(e, "DoomProjectile"), "Friendly"));
        h.Tap(Keys.Space);
        Assert.Equal(22, Prop<int>(player, "Ammo"));
        Assert.Equal(1, Prop<int>(player, "Kills"));
        Assert.True(Prop<bool>(imp, "IsDead"));
        Assert.Null(h.Scene.Entities.FindByName("Imp1"));
        Assert.Equal("DEMONS 1/6", LabelText(h.Scene, "KillsLabel"));
        Assert.Contains("Remaining: 5", LabelText(h.Scene, "ObjectiveLabel"));

        // Empty ammo: set backing ammo to 0, fire -> denied message, ammo stays 0.
        h.Frames(20);
        SetPrivateField(player, "_ammo", 0);
        h.Tap(Keys.Space);
        Assert.Equal(0, Prop<int>(player, "Ammo"));
        Assert.Equal("AMMO 0", LabelText(h.Scene, "AmmoLabel"));
        Assert.Contains("OUT OF AMMO", LabelText(h.Scene, "MessageLabel"));
        Assert.Contains("OUT OF AMMO", Prop<string>(HudScript(h), "MessageText"));
        Assert.Equal(100, Prop<int>(player, "Health"));
    }

    [Fact]
    public void EnemyKindsHaveDistinctHealthSpeedRangeAndMeleeDamage()
    {
        // Chaser moves faster than Tank toward the player when both are alerted.
        using (var h = new DoomHarness())
        {
            DeactivateEnemiesExcept(h.Scene, "Imp1", "Brute1");
            var player = PlayerScript(h);
            var impEntity = h.Entity("Imp1");
            var bruteEntity = h.Entity("Brute1");
            var imp = ScriptOf(impEntity, "DoomEnemy");
            var brute = ScriptOf(bruteEntity, "DoomEnemy");

            Assert.Equal(30, Prop<int>(imp, "MaxHealthValue"));
            Assert.Equal(110, Prop<int>(brute, "MaxHealthValue"));
            Assert.True(Prop<int>(brute, "MaxHealthValue") > Prop<int>(imp, "MaxHealthValue"));
            Assert.True(Prop<float>(imp, "MoveSpeed") > Prop<float>(brute, "MoveSpeed"));

            h.SetPlayer(160, 160);
            h.SetEntity("Imp1", 700, 160);
            h.SetEntity("Brute1", 950, 160);
            Call(imp, "Alert");
            Call(brute, "Alert");
            var impStart = impEntity.GetComponent<TransformComponent>()!.WorldPosition;
            var bruteStart = bruteEntity.GetComponent<TransformComponent>()!.WorldPosition;

            h.Frames(30);
            var impEnd = impEntity.GetComponent<TransformComponent>()!.WorldPosition;
            var bruteEnd = bruteEntity.GetComponent<TransformComponent>()!.WorldPosition;
            float impMoved = Vector2.Distance(impStart, impEnd);
            float bruteMoved = Vector2.Distance(bruteStart, bruteEnd);
            Assert.True(impEnd.X < impStart.X - 20f, $"Chaser should advance toward player (start {impStart}, end {impEnd})");
            Assert.True(bruteEnd.X < bruteStart.X - 5f, $"Tank should advance toward player (start {bruteStart}, end {bruteEnd})");
            Assert.True(impMoved > bruteMoved, $"Chaser displacement {impMoved} should exceed Tank {bruteMoved}");
            // No melee reached yet: player at 160 is far from both.
            Assert.Equal(100, Prop<int>(player, "Health"));
        }

        // Ranged cultist keeps distance and fires visible fireball projectiles.
        using (var h = new DoomHarness())
        {
            DeactivateEnemiesExcept(h.Scene, "Cultist1");
            var player = PlayerScript(h);
            var cultistEntity = h.Entity("Cultist1");
            var cultist = ScriptOf(cultistEntity, "DoomEnemy");
            Assert.Equal(26, Prop<int>(cultist, "MaxHealthValue"));
            Assert.Equal(10, Prop<int>(cultist, "AttackDamage"));
            Assert.Equal(380f, Prop<float>(cultist, "ProjectileSpeed"), 2);

            h.SetPlayer(300, 160);
            h.SetEntity("Cultist1", 900, 160);
            Call(cultist, "Alert");
            var cultistStart = cultistEntity.GetComponent<TransformComponent>()!.WorldPosition;

            h.Frames(20);
            var projectiles = EntitiesWithScript(h.Scene, "DoomProjectile");
            Assert.NotEmpty(projectiles);
            var projectile = ScriptOf(projectiles[0], "DoomProjectile");
            var projectileSprite = projectiles[0].GetComponent<SpriteComponent>()!;
            Assert.False(projectileSprite.isUI);
            Assert.Equal("doom_sprites", projectileSprite.SpriteSheetPath);
            Assert.Equal(6, projectileSprite.SliceIndex);
            Assert.True(Prop<int>(projectile, "Damage") == 10);

            h.Frames(130);
            var cultistPos = cultistEntity.GetComponent<TransformComponent>()!.WorldPosition;
            var playerPos = h.PlayerTransform.WorldPosition;
            Assert.True(Prop<int>(player, "Health") < 100, "Ranged cultist fireball should damage the player from range");
            Assert.True(Prop<int>(player, "Health") > 0);
            Assert.True(Vector2.Distance(cultistPos, playerPos) > 80f,
                $"Cultist should attack from range, not melee (distance {Vector2.Distance(cultistPos, playerPos):0.0})");
            Assert.True(cultistPos.X < cultistStart.X, "Cultist should advance from beyond aggro range toward preferred range");
            Assert.False(Prop<bool>(cultist, "IsDead"));
            Assert.Equal(26, Prop<int>(cultist, "CurrentHealth"));
        }

        // Chaser melee damages the player when adjacent; Tank's hit is heavier.
        using (var h = new DoomHarness())
        {
            DeactivateEnemiesExcept(h.Scene, "Imp1", "Brute1");
            var player = PlayerScript(h);
            var imp = ScriptOf(h.Entity("Imp1"), "DoomEnemy");
            var brute = ScriptOf(h.Entity("Brute1"), "DoomEnemy");
            Assert.Equal(8, Prop<int>(imp, "AttackDamage"));
            Assert.Equal(22, Prop<int>(brute, "AttackDamage"));

            h.SetPlayer(224, 160);
            h.SetEntity("Imp1", 254, 160);
            h.Frames(3);
            Assert.Equal(100 - Prop<int>(imp, "AttackDamage"), Prop<int>(player, "Health"));

            // Deactivate chaser, restore health, put Tank adjacent: heavier single hit.
            h.Entity("Imp1").isActive = false;
            h.SetEntity("Brute1", 254, 160);
            h.Entity("Brute1").isActive = true;
            Call(player, "AddHealth", 100);
            Assert.Equal(100, Prop<int>(player, "Health"));
            h.Frames(3);
            int tankDamage = 100 - Prop<int>(player, "Health");
            Assert.Equal(Prop<int>(brute, "AttackDamage"), tankDamage);
            Assert.True(tankDamage > Prop<int>(imp, "AttackDamage"), "Tank melee damage should exceed Chaser melee damage");
        }
    }

    [Fact]
    public void FireballProjectilesTravelHitWallsAndDamageThePlayer()
    {
        using var h = new DoomHarness();
        DeactivateEnemiesExcept(h.Scene);
        var player = PlayerScript(h);
        var projectileType = GameplayAssembly().GetType("DoomProjectile")!;

        // Wall collision: spawn in the start room moving north into the border wall.
        h.SetPlayer(224, 160);
        var wallProjectile = CallStatic(projectileType, "Spawn",
            h.Scene, new Vector2(160, 120), new Vector2(0, -1), 10, 380f)!;
        var wallProjectileEntity = h.Scene.Entities.GetSerializableEntities()
            .First(e => e != null && e.Components.Values.Any(c => ReferenceEquals(c, wallProjectile)));
        var wallTransform = wallProjectileEntity.GetComponent<TransformComponent>()!;
        Assert.Equal(120f, wallTransform.WorldPosition.Y, 2);
        h.Frames(3);
        Assert.True(wallTransform.WorldPosition.Y < 120f, "Fireball should travel before hitting the wall");
        h.Frames(17);
        Assert.True(Prop<bool>(wallProjectile, "HitWall"), "Fireball should be destroyed by a wall");
        Assert.False(h.Scene.Entities.HasEntity(wallProjectileEntity.Id));
        Assert.Equal(100, Prop<int>(player, "Health"));

        // Player collision: fire a fireball down the open start-room row into the player.
        h.SetPlayer(224, 160);
        var hitProjectile = CallStatic(projectileType, "Spawn",
            h.Scene, new Vector2(350, 160), new Vector2(-1, 0), 10, 380f)!;
        h.Frames(40);
        Assert.True(Prop<bool>(hitProjectile, "HasHitPlayer"), "Fireball should hit the player it reaches");
        Assert.Equal(90, Prop<int>(player, "Health"));
    }

    [Fact]
    public void HealthAndAmmoPickupsConsumeOnlyWhenUseful()
    {
        using var h = new DoomHarness();
        DeactivateEnemiesExcept(h.Scene);
        var player = PlayerScript(h);

        // Health pickup: 100 - 40 = 60, +25 = 85.
        Call(player, "TakeDamage", 40);
        Assert.Equal(60, Prop<int>(player, "Health"));

        var health1 = h.Entity("PickupHealth1");
        var health1Script = ScriptOf(health1, "DoomPickup");
        var health1Pos = health1.GetComponent<TransformComponent>()!.WorldPosition;
        h.TeleportPlayer(health1Pos.X, health1Pos.Y);
        h.Frames(1);
        Assert.Equal(85, Prop<int>(player, "Health"));
        Assert.True(Prop<bool>(health1Script, "IsCollected"));
        Assert.Null(h.Scene.Entities.FindByName("PickupHealth1"));
        Assert.Contains("25 HEALTH", LabelText(h.Scene, "MessageLabel"));
        Assert.Equal("HEALTH 85", LabelText(h.Scene, "HealthLabel"));

        // Pickup clamps at max health: 85 - 5 = 80, +25 -> 100 (clamped).
        Call(player, "TakeDamage", 5);
        Assert.Equal(80, Prop<int>(player, "Health"));
        var health3 = h.Entity("PickupHealth3");
        var health3Script = ScriptOf(health3, "DoomPickup");
        var health3Pos = health3.GetComponent<TransformComponent>()!.WorldPosition;
        h.TeleportPlayer(health3Pos.X, health3Pos.Y);
        h.Frames(1);
        Assert.Equal(100, Prop<int>(player, "Health"));
        Assert.True(Prop<bool>(health3Script, "IsCollected"));
        Assert.Null(h.Scene.Entities.FindByName("PickupHealth3"));

        // Health pickup at full health is not consumed.
        var health2 = h.Entity("PickupHealth2");
        var health2Script = ScriptOf(health2, "DoomPickup");
        var health2Pos = health2.GetComponent<TransformComponent>()!.WorldPosition;
        h.TeleportPlayer(health2Pos.X, health2Pos.Y);
        h.Frames(3);
        Assert.Equal(100, Prop<int>(player, "Health"));
        Assert.False(Prop<bool>(health2Script, "IsCollected"));
        Assert.NotNull(h.Scene.Entities.FindByName("PickupHealth2"));

        // Ammo pickup: fire once (24 -> 23), then +12 = 35.
        h.TeleportPlayer(224, 160);
        h.Tap(Keys.Space);
        Assert.Equal(23, Prop<int>(player, "Ammo"));
        Assert.Equal("AMMO 23", LabelText(h.Scene, "AmmoLabel"));

        var ammo1 = h.Entity("PickupAmmo1");
        var ammo1Script = ScriptOf(ammo1, "DoomPickup");
        var ammo1Pos = ammo1.GetComponent<TransformComponent>()!.WorldPosition;
        h.TeleportPlayer(ammo1Pos.X, ammo1Pos.Y);
        h.Frames(1);
        Assert.Equal(35, Prop<int>(player, "Ammo"));
        Assert.True(Prop<bool>(ammo1Script, "IsCollected"));
        Assert.Null(h.Scene.Entities.FindByName("PickupAmmo1"));
        Assert.Contains("12 AMMO", LabelText(h.Scene, "MessageLabel"));
        Assert.Equal("AMMO 35", LabelText(h.Scene, "AmmoLabel"));
    }

    [Fact]
    public void ExitIsLockedUntilAllDemonsDieThenWinShowsEndScreen()
    {
        using var h = new DoomHarness();
        var player = PlayerScript(h);
        var hud = HudScript(h);
        var exitEntity = h.Entity("ExitSwitch");
        var exitScript = ScriptOf(exitEntity, "DoomExit");
        var exitPos = exitEntity.GetComponent<TransformComponent>()!.WorldPosition;

        h.TeleportPlayer(exitPos.X - 20f, exitPos.Y);
        Assert.Contains("[E]", LabelText(h.Scene, "PromptLabel"));
        Assert.Contains("[E]", Prop<string>(player, "PromptText"));

        // Interact with demons alive -> locked, no victory.
        h.Tap(Keys.E);
        Assert.False(Prop<bool>(player, "HasWon"));
        Assert.False(Prop<bool>(exitScript, "IsActivated"));
        var denied = Prop<string>(exitScript, "LastDeniedReason");
        Assert.Contains("LOCKED", denied);
        Assert.Contains("DEMONS", denied);
        Assert.Contains("LOCKED", LabelText(h.Scene, "MessageLabel"));
        Assert.False(Prop<bool>(hud, "IsEndScreenVisible"));

        // Kill all six active enemies via public TakeDamage(999) reflection.
        var enemyEntities = EntitiesWithScript(h.Scene, "DoomEnemy");
        Assert.Equal(6, enemyEntities.Count);
        foreach (var enemyEntity in enemyEntities)
            Call(ScriptOf(enemyEntity, "DoomEnemy"), "TakeDamage", 999);

        Assert.Equal(6, Prop<int>(player, "Kills"));
        Assert.Equal(6, Prop<int>(player, "TotalEnemies"));
        h.Frames(2);
        Assert.Empty(EntitiesWithScript(h.Scene, "DoomEnemy"));
        Assert.Equal("DEMONS 6/6", LabelText(h.Scene, "KillsLabel"));
        Assert.Contains("Remaining: 0", LabelText(h.Scene, "ObjectiveLabel"));

        // Approach exit again and activate: victory + end screen.
        h.TeleportPlayer(exitPos.X - 20f, exitPos.Y);
        Assert.Contains("[E]", LabelText(h.Scene, "PromptLabel"));
        h.Tap(Keys.E);

        Assert.True(Prop<bool>(player, "HasWon"));
        Assert.True(Prop<bool>(exitScript, "IsActivated"));
        Assert.True(Prop<bool>(hud, "IsEndScreenVisible"));
        Assert.True(ScaleOf(h.Scene, "EndPanel").X > 0f && ScaleOf(h.Scene, "EndPanel").Y > 0f);
        var endTitle = Prop<string>(hud, "EndTitle");
        Assert.True(endTitle.Contains("CLEARED", StringComparison.OrdinalIgnoreCase) ||
                    endTitle.Contains("WIN", StringComparison.OrdinalIgnoreCase),
            $"Unexpected victory title '{endTitle}'");
        Assert.Equal(endTitle, LabelText(h.Scene, "EndTitleLabel"));
        Assert.Contains("Foundry", LabelText(h.Scene, "EndSubtitleLabel"));
        Assert.Contains("Press R or Enter", LabelText(h.Scene, "EndHintLabel"));
        Assert.Equal(6, Prop<int>(player, "Kills"));
        Assert.Equal("DEMONS 6/6", LabelText(h.Scene, "KillsLabel"));
        Assert.Contains("Remaining: 0", LabelText(h.Scene, "ObjectiveLabel"));
        Assert.Equal(Vector2.Zero, ScaleOf(h.Scene, "PromptPanel"));

        // No enemy attacks after victory.
        int healthAfterWin = Prop<int>(player, "Health");
        h.Frames(30);
        Assert.Equal(healthAfterWin, Prop<int>(player, "Health"));
        Assert.True(Prop<bool>(player, "HasWon"));
    }

    [Fact]
    public void PlayerDeathShowsDefeatScreenAndRorEnterRestartsScene()
    {
        using var h = new DoomHarness();
        var oldPlayer = PlayerScript(h);
        var hud = HudScript(h);

        Call(oldPlayer, "TakeDamage", 999);
        Assert.True(Prop<bool>(oldPlayer, "IsDead"));
        Assert.Equal(0, Prop<int>(oldPlayer, "Health"));
        Assert.Equal("HEALTH 0", LabelText(h.Scene, "HealthLabel"));
        Assert.True(Prop<bool>(hud, "IsEndScreenVisible"));
        Assert.True(ScaleOf(h.Scene, "EndPanel").X > 0f);
        var title = Prop<string>(hud, "EndTitle");
        Assert.True(title.Contains("DIED", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains("LOST", StringComparison.OrdinalIgnoreCase) ||
                    title.Contains("DEAD", StringComparison.OrdinalIgnoreCase),
            $"Unexpected defeat title '{title}'");
        Assert.Equal(title, LabelText(h.Scene, "EndTitleLabel"));
        Assert.Contains("demons claim another soul", LabelText(h.Scene, "EndSubtitleLabel"));
        Assert.Contains("Press R or Enter", LabelText(h.Scene, "EndHintLabel"));

        // Restart delay elapsed, then R reloads a fresh scene/player.
        h.Frames(30);
        h.Tap(Keys.R);
        h.Frames(4);

        Assert.Equal("Level1", h.Scene.SceneName);
        var newPlayer = PlayerScript(h);
        Assert.NotSame(oldPlayer, newPlayer);
        Assert.False(Prop<bool>(newPlayer, "IsDead"));
        Assert.False(Prop<bool>(newPlayer, "HasWon"));
        Assert.Equal(100, Prop<int>(newPlayer, "Health"));
        Assert.Equal(24, Prop<int>(newPlayer, "Ammo"));
        Assert.Equal(0, Prop<int>(newPlayer, "Kills"));
        Assert.Equal("HEALTH 100", LabelText(h.Scene, "HealthLabel"));
        Assert.Equal("DEMONS 0/6", LabelText(h.Scene, "KillsLabel"));
        Assert.False(Prop<bool>(HudScript(h), "IsEndScreenVisible"));
        Assert.Equal(Vector2.Zero, ScaleOf(h.Scene, "EndPanel"));
        Assert.Equal(6, EntitiesWithScript(h.Scene, "DoomEnemy").Count);

        // Enter also restarts after death.
        var secondPlayer = newPlayer;
        Call(secondPlayer, "TakeDamage", 999);
        Assert.True(Prop<bool>(secondPlayer, "IsDead"));
        h.Frames(30);
        h.Tap(Keys.Enter);
        h.Frames(4);

        var thirdPlayer = PlayerScript(h);
        Assert.NotSame(secondPlayer, thirdPlayer);
        Assert.False(Prop<bool>(thirdPlayer, "IsDead"));
        Assert.Equal(100, Prop<int>(thirdPlayer, "Health"));
        Assert.Equal(0, Prop<int>(thirdPlayer, "Kills"));
        Assert.False(Prop<bool>(HudScript(h), "IsEndScreenVisible"));
    }

    [Fact]
    public void HudPublicApiAndRuntimeUtilBehaveAsSpec()
    {
        using var h = new DoomHarness();
        var hud = HudScript(h);

        // ShowMessage sets the label/panel, then hides again after its timer expires.
        Call(hud, "ShowMessage", "TEST MESSAGE", 0.1f);
        Assert.Equal("TEST MESSAGE", Prop<string>(hud, "MessageText"));
        Assert.Equal("TEST MESSAGE", LabelText(h.Scene, "MessageLabel"));
        Assert.True(ScaleOf(h.Scene, "MessagePanel").X > 0f);
        Assert.True(ScaleOf(h.Scene, "MessageLabel").X > 0f);

        h.Frames(12);
        Assert.Equal(string.Empty, Prop<string>(hud, "MessageText"));
        Assert.Equal(string.Empty, LabelText(h.Scene, "MessageLabel"));
        Assert.Equal(Vector2.Zero, ScaleOf(h.Scene, "MessagePanel"));
        Assert.Equal(Vector2.Zero, ScaleOf(h.Scene, "MessageLabel"));

        // SetPrompt shows/hides prompt panel + label.
        Call(hud, "SetPrompt", "[E] TEST PROMPT");
        Assert.Equal("[E] TEST PROMPT", Prop<string>(hud, "PromptText"));
        Assert.Equal("[E] TEST PROMPT", LabelText(h.Scene, "PromptLabel"));
        Assert.True(ScaleOf(h.Scene, "PromptPanel").X > 0f);
        Assert.True(ScaleOf(h.Scene, "PromptLabel").X > 0f);

        Call(hud, "SetPrompt", string.Empty);
        Assert.Equal(string.Empty, Prop<string>(hud, "PromptText"));
        Assert.Equal(string.Empty, LabelText(h.Scene, "PromptLabel"));
        Assert.Equal(Vector2.Zero, ScaleOf(h.Scene, "PromptPanel"));
        Assert.Equal(Vector2.Zero, ScaleOf(h.Scene, "PromptLabel"));

        // ShowEndScreen toggles labels/panel for victory and defeat.
        Call(hud, "ShowEndScreen", true);
        Assert.True(Prop<bool>(hud, "IsEndScreenVisible"));
        Assert.Equal("FOUNDRY CLEARED", Prop<string>(hud, "EndTitle"));
        Assert.Equal("FOUNDRY CLEARED", LabelText(h.Scene, "EndTitleLabel"));
        Assert.Equal("All demons purged. The Foundry is sealed.", LabelText(h.Scene, "EndSubtitleLabel"));
        Assert.Equal("Press R or Enter to restart", LabelText(h.Scene, "EndHintLabel"));
        Assert.True(ScaleOf(h.Scene, "EndPanel").X > 0f);
        Assert.True(ScaleOf(h.Scene, "EndTitleLabel").X > 0f);
        Assert.True(ScaleOf(h.Scene, "EndSubtitleLabel").X > 0f);
        Assert.True(ScaleOf(h.Scene, "EndHintLabel").X > 0f);

        Call(hud, "ShowEndScreen", false);
        Assert.True(Prop<bool>(hud, "IsEndScreenVisible"));
        Assert.Equal("YOU DIED", Prop<string>(hud, "EndTitle"));
        Assert.Equal("YOU DIED", LabelText(h.Scene, "EndTitleLabel"));
        Assert.Equal("The demons claim another soul.", LabelText(h.Scene, "EndSubtitleLabel"));
        Assert.Equal("Press R or Enter to restart", LabelText(h.Scene, "EndHintLabel"));

        // DoomRuntimeUtil static helpers (internal, invoked through reflection).
        var utilType = GameplayAssembly().GetType("DoomRuntimeUtil");
        Assert.NotNull(utilType);
        object? StaticUtil(string name, params object?[] args)
        {
            var method = utilType!.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"DoomRuntimeUtil.{name} missing");
            return method.Invoke(null, args);
        }

        var map = ActiveMap(h);
        Assert.True((bool)StaticUtil("IsSolidCell", map, -1, 0)!);
        Assert.True((bool)StaticUtil("IsSolidCell", map, 0, 0)!);
        Assert.False((bool)StaticUtil("IsSolidCell", map, 3, 2)!);
        Assert.Same(map, StaticUtil("ResolveMap", h.Scene));
        Assert.Equal(6, (int)StaticUtil("CountRemainingEnemies", h.Scene)!);
        Assert.True((bool)StaticUtil("HasLineOfSight", h.Scene, new Vector2(224, 160), new Vector2(800, 160))!);
        Assert.False((bool)StaticUtil("HasLineOfSight", h.Scene, new Vector2(224, 864), new Vector2(672, 864))!);
        Assert.Equal(32f, (float)StaticUtil("RayWallDistance", h.Scene, new Vector2(224, 864), new Vector2(1, 0), 900f)!, 1);

        var stepArgs = new object?[] { h.Scene, 3, 2, 12, 2, Vector2.Zero };
        var stepMethod = utilType!.GetMethod("TryNextStep", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        Assert.True((bool)stepMethod.Invoke(null, stepArgs)!);
        Assert.Equal(new Vector2(4 * TileSize + 32, 2 * TileSize + 32), (Vector2)stepArgs[5]!);
    }
}
