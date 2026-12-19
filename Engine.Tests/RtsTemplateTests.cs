using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Managers;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Gameplay.Pathfinding;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Headless end-to-end verification for the RTS template (Templates/Rts,
/// docs/templates/32-rts-template.md). Loads the authored Skirmish scene,
/// databases, map, prefabs and scripts and drives them through GameHost with
/// scripted input and a NullFrameRenderer.
/// </summary>
public sealed class RtsTemplateTests
{
    private static string ProjectRoot()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var projectRoot = Path.Combine(root, "Templates", "Rts");
        Assert.True(Directory.Exists(projectRoot), $"Template project not found at {projectRoot}");
        return projectRoot;
    }

    private static string GameplayAssemblyPath()
        => Path.Combine(ProjectRoot(), "Source", "Rts.Gameplay", "bin", "Debug", "net8.0", "Rts.Gameplay.dll");

    private static void EnsureGameplayAssemblyBuilt()
    {
        lock (TemplateBuildGate.BuildLock)
        {
            var root = ProjectRoot();
            var dll = GameplayAssemblyPath();
            var scriptsDir = Path.Combine(root, "Content", "Assets", "Scripts");
            var newest = Directory.GetFiles(scriptsDir, "*.cs").Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty(DateTime.MinValue).Max();
            var engineDll = Path.GetFullPath(Path.Combine(root, "..", "..", "Engine", "bin", "Debug", "net8.0", "Engine.Core.dll"));
            var engineNewest = File.Exists(engineDll) ? File.GetLastWriteTimeUtc(engineDll) : DateTime.MinValue;
            if (File.Exists(dll) && File.GetLastWriteTimeUtc(dll) >= newest && File.GetLastWriteTimeUtc(dll) >= engineNewest)
                return;

            var csproj = Path.Combine(root, "Source", "Rts.Gameplay", "Rts.Gameplay.csproj");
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
                var tail = string.Join("\n", output.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(15));
                throw new InvalidOperationException($"Building Rts.Gameplay failed (exit {process.ExitCode}):\n{tail}");
            }
        }
    }

    private static Assembly GameplayAssembly()
    {
        EnsureGameplayAssemblyBuilt();
        var dll = GameplayAssemblyPath();
        Assert.True(File.Exists(dll), $"Rts.Gameplay assembly not built at {dll}");
        var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Rts.Gameplay");
        var assembly = loaded ?? Assembly.LoadFrom(dll);
        // Register this gameplay assembly as the project's context so file
        // loads resolve same-named component types against the owning project
        // (see TypeResolver).
        TypeResolver.RegisterContextAssembly(ProjectRoot(), assembly);
        return assembly;
    }

    private static Type ScriptType(string name)
    {
        var type = GameplayAssembly().GetType(name);
        Assert.True(type != null, $"Script type {name} missing from Rts.Gameplay");
        return type!;
    }

    private static object? PropObj(object target, string name)
    {
        var type = target.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static);
        if (prop != null) return prop.GetValue(prop.GetMethod!.IsStatic ? null : target);
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static);
        if (field != null) return field.GetValue(field.IsStatic ? null : target);
        throw new InvalidOperationException($"{type.Name}.{name} missing");
    }

    private static T Prop<T>(object target, string name) => (T)PropObj(target, name)!;

    private static object? StaticProp(string typeName, string member)
    {
        var type = ScriptType(typeName);
        var prop = type.GetProperty(member, BindingFlags.Public | BindingFlags.Static);
        if (prop != null) return prop.GetValue(null);
        var field = type.GetField(member, BindingFlags.Public | BindingFlags.Static);
        return field?.GetValue(null);
    }

    private static void SetStaticProp(string typeName, string member, object? value)
    {
        var type = ScriptType(typeName);
        var prop = type.GetProperty(member, BindingFlags.Public | BindingFlags.Static);
        if (prop != null && prop.CanWrite) { prop.SetValue(null, value); return; }
        var field = type.GetField(member, BindingFlags.Public | BindingFlags.Static);
        field?.SetValue(null, value);
    }

    // The RTS match state is scene-owned (one RtsRuntime system per loaded
    // scene), so tests read and write it through the harness's current scene.
    private static object MatchState(GameScene scene)
    {
        var type = ScriptType("RtsRuntime");
        var ensure = type.GetMethod("Ensure", BindingFlags.Public | BindingFlags.Static)!;
        var state = ensure.Invoke(null, new object?[] { scene });
        Assert.True(state != null, "RtsRuntime match state missing for scene");
        return state!;
    }

    private static object? MatchProp(GameScene scene, string member)
    {
        var state = MatchState(scene);
        var prop = state.GetType().GetProperty(member, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null) return prop.GetValue(state);
        return state.GetType().GetField(member, BindingFlags.Public | BindingFlags.Instance)?.GetValue(state);
    }

    private static void SetMatchProp(GameScene scene, string member, object? value)
    {
        var state = MatchState(scene);
        var prop = state.GetType().GetProperty(member, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null && prop.CanWrite) { prop.SetValue(state, value); return; }
        var field = state.GetType().GetField(member, BindingFlags.Public | BindingFlags.Instance);
        field?.SetValue(state, value);
    }

    private static object? Call(object target, string method, params object?[] args)
    {
        var type = target.GetType();
        var info = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == args.Length);
        if (info == null)
            info = type.GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(m => m.Name == method);
        Assert.True(info != null, $"{type.Name}.{method} missing");
        return info!.Invoke(target, info.GetParameters().Length == args.Length ? args : null);
    }

    private static object ScriptOf(GameObject entity, string typeName)
    {
        foreach (var component in entity.Components.Values)
            if (component is ScriptComponent && component.GetType().Name == typeName)
                return component;
        throw new InvalidOperationException($"{typeName} missing on {entity.Name} (scripts: " +
            string.Join(",", entity.Components.Values.OfType<ScriptComponent>().Select(s => s.GetType().Name)) + ")");
    }

    private static object? TryScriptOf(GameObject entity, string typeName)
        => entity.Components.Values.FirstOrDefault(c => c is ScriptComponent && c.GetType().Name == typeName);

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

    private static T ComponentOf<T>(GameObject entity) where T : Engine.Core.ECS.GameComponent
        => entity.GetComponent<T>() ?? throw new InvalidOperationException($"{typeof(T).Name} missing on {entity.Name}");

    private static string LabelText(GameScene scene, string entityName)
    {
        var entity = RtsUtilFind(scene, entityName);
        Assert.True(entity != null, $"Entity {entityName} missing");
        return ComponentOf<LabelComponent>(entity!).Text;
    }

    private static GameObject? RtsUtilFind(GameScene scene, string name)
    {
        var util = ScriptType("RtsRuntimeUtil");
        var method = util.GetMethod("FindEntity", BindingFlags.Public | BindingFlags.Static)!;
        return (GameObject?)method.Invoke(null, new object?[] { scene, name });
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
        public Vector2 MousePosition { get; set; } = new(640f, 360f);
        public bool LeftDown { get; set; }
        public bool RightDown { get; set; }
        public int ScrollWheel { get; set; }

        public InputSnapshot Snapshot() => new(
            MousePosition,
            LeftDown,
            new KeyboardState(Keys.ToArray()),
            RightDown,
            false,
            ScrollWheel,
            default,
            true);
    }

    private sealed class RtsHarness : IDisposable
    {
        public GameHost Host { get; }
        public InputScript Input { get; }
        public GameScene Scene => Host.Scene!;

        public RtsHarness()
        {
            GameplayAssembly();
            var root = ProjectRoot();
            var context = new EngineContext { CurrentProjectRoot = root, PlayState = true };
            context.CurrentProjectManifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
            Input = new InputScript();
            var session = new SessionGlobals(context, new ScriptedInputSource(() => Input.Snapshot()));
            session.SetViewport(new Viewport(0, 0, 1280, 720));
            Host = new GameHost(context, session, new NullFrameRenderer());

            var database = new DatabaseManager();
            database.LoadAllDatabasesFromFolder(context.DatabasePath);
            Host.LoadScene(Path.Combine(root, "Content", "Assets", "Scenes", "Skirmish.scene"), database);
            Host.Render();
            Host.RunFrames(3, 1f / 60f);
        }

        public void Frames(int count, float dt = 1f / 60f) => Host.RunFrames(count, dt);

        public void Tap(Keys key, int holdFrames = 1, int afterFrames = 2)
        {
            Input.Keys.Add(key);
            Frames(holdFrames);
            Input.Keys.Remove(key);
            Frames(afterFrames);
        }

        public void Click(Vector2 screenPos)
        {
            Input.MousePosition = screenPos;
            Input.LeftDown = true;
            Frames(1);
            Input.LeftDown = false;
            Frames(2);
        }

        public void RightClick(Vector2 screenPos)
        {
            Input.MousePosition = screenPos;
            Input.RightDown = true;
            Frames(1);
            Input.RightDown = false;
            Frames(2);
        }

        public GameObject Entity(string name)
        {
            var found = RtsUtilFind(Scene, name);
            if (found != null) return found;
            var direct = Scene.Entities.FindByName(name);
            if (direct != null)
                throw new InvalidOperationException($"Entity {name} found via FindByName but util returned null (active={direct.isActive}, destroyed={direct._isDestroyed}, components={string.Join(",", direct.Components.Keys.Select(k => k.Name))})");
            throw new InvalidOperationException($"Entity {name} missing; names: " + string.Join(",", Scene.Entities.GetSerializableEntities().Select(e => e.Name).Distinct().Take(40)));
        }

        public Map Map => Scene.ActiveMap;

        public Vector2 WorldToScreen(Vector2 world)
        {
            var session = Scene.Session;
            return Scene.ActiveCamera.WorldToScreen(world, session.Viewport);
        }

        public void Dispose() => Host.Shutdown();
    }

    // ------------------------------------------------------------------

    [Fact]
    public void ManifestInputMapAndDatabasesAreAuthored()
    {
        var root = ProjectRoot();
        var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
        Assert.Equal("Rts", manifest.ProjectName);
        Assert.Equal("Content/Assets/Scenes/Skirmish.scene", manifest.StartupScene);
        Assert.Contains("Content/Assets/Scenes/Skirmish.scene", manifest.RegisteredScenes);

        var map = GameplayInputActionMapSerializer.Load(Path.Combine(root, "Content", "GameplayInput.inputactions"));
        foreach (var action in new[] { "Select", "Command", "Stop", "ToggleFlow", "Restart", "Cancel", "MoveX", "MoveY", "ZoomIn", "ZoomOut" })
            Assert.True(map.TryGet(action, out _), $"Missing input action {action}");
        Assert.True(map.TryGet("Select", out var selectAction));
        Assert.Contains(selectAction!.Bindings, b => b.Device == InputDevice.Mouse && b.Code == "Left");
        Assert.True(map.TryGet("ToggleFlow", out var toggle));
        Assert.Contains(toggle!.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "F1");

        GameplayAssembly();
        TypeResolver.ClearCache();
        var dbDir = Path.Combine(root, "Content", "Assets", "Databases");
        Database Load(string name) => DatabaseSerializer.LoadDatabase(Path.Combine(dbDir, name + ".database"), strict: true)!;

        var units = Load("Units");
        Assert.Equal("RtsUnitDataComponent", units.DatabaseType);
        Assert.Equal(5, units.ComponentDatabase.Count);
        foreach (var name in new[] { "Worker", "Soldier", "Archer", "Raider", "Brute" })
            Assert.NotNull(units.GetComponent(name));
        Assert.Equal("Blue", PropObj(units.GetComponent("Worker")!, "Faction"));
        Assert.Equal("Red", PropObj(units.GetComponent("Brute")!, "Faction"));
        Assert.True(Prop<float>(units.GetComponent("Worker")!, "BuildRate") > 0);
        Assert.True(Prop<int>(units.GetComponent("Worker")!, "CarryCapacity") > 0);
        Assert.Equal("units", PropObj(units.GetComponent("Archer")!, "IconSheet"));

        var buildings = Load("Buildings");
        Assert.Equal("RtsBuildingDataComponent", buildings.DatabaseType);
        Assert.Equal(3, buildings.ComponentDatabase.Count);
        Assert.True(Prop<bool>(buildings.GetComponent("CommandCenter")!, "IsDeposit"));
        Assert.True(Prop<bool>(buildings.GetComponent("Camp")!, "IsVictoryTarget"));
        Assert.Equal(3, Prop<int>(buildings.GetComponent("Barracks")!, "FootprintW"));
        Assert.Contains("Soldier", Prop<List<string>>(buildings.GetComponent("Barracks")!, "Produces"));

        var resources = Load("Resources");
        Assert.Equal("RtsResourceNodeDataComponent", resources.DatabaseType);
        Assert.Equal(2, resources.ComponentDatabase.Count);
        Assert.True(Prop<int>(resources.GetComponent("CrystalNodeRich")!, "Amount") > Prop<int>(resources.GetComponent("CrystalNode")!, "Amount"));

        var waves = Load("Waves");
        Assert.Equal("RtsWaveDataComponent", waves.DatabaseType);
        Assert.Equal(3, waves.ComponentDatabase.Count);
        var wave3 = waves.GetComponent("Wave3")!;
        Assert.Contains("Brute", Prop<List<string>>(wave3, "UnitNames"));

        var tiles = Load("TerrainTiles");
        Assert.Equal("TileDataComponent", tiles.DatabaseType);
        Assert.True(tiles.ComponentDatabase.Count >= 10);
        var water = Assert.IsType<TileDataComponent>(tiles.GetComponent("water"));
        Assert.True(water.hasCollider);
        Assert.Contains("water", water.Tags);
        Assert.Contains("ford", Assert.IsType<TileDataComponent>(tiles.GetComponent("ford")).Tags);
        Assert.Contains("buildable", Assert.IsType<TileDataComponent>(tiles.GetComponent("grass")).Tags);
    }

    [Fact]
    public void SkirmishMapAndTileDatabaseAreWired()
    {
        using var h = new RtsHarness();
        var map = h.Map;
        Assert.Equal("SkirmishMap", map.MapName);
        Assert.Equal(64, map.Width);
        Assert.Equal(48, map.Height);
        Assert.Equal(16, map.TileSize);
        Assert.Equal("rts_tiles", map.SprSheetPath);
        Assert.Equal("TerrainTiles", map.TileDatabaseName);
        Assert.NotNull(map.TileDatabase);
        Assert.True(map.CollisionEnabled);
        Assert.Equal(MapGridType.Square, map.GridType);

        Assert.True(map.IsCellColliderSolid(32, 4));     // river water
        Assert.False(map.IsCellColliderSolid(32, 12));   // north ford
        Assert.False(map.IsCellColliderSolid(32, 36));   // south ford
        Assert.True(map.IsCellColliderSolid(24, 20));    // rock wall
        Assert.True(map.IsCellColliderSolid(15, 39));    // crystal collider tile
        // Footprint occupancy (doc 35 §4.2): complete pre-placed buildings
        // register their footprints through GridFootprintOccupancySystem on
        // the first update, so their cells are solid from the start.
        Assert.True(map.IsCellColliderSolid(9, 40));     // CommandCenter footprint registered
        Assert.False(map.IsCellColliderSolid(6, 40));    // open ground beside the base stays walkable

        var fords = 0;
        for (var x = 30; x <= 34; x++)
            if (!map.IsCellColliderSolid(x, 12) && map.TileDataGrid[x, 12] is TileDataComponent { } td && td.Tags.Contains("ford"))
                fords++;
        Assert.Equal(5, fords);
        Assert.NotEmpty(map.TileIndexDataDictionary);
        Assert.Equal(64 * 48, map.GridFlattened.Count);

        var grid = new NavigationGrid(map);
        var path = AStarPathfinder.FindPath(grid, new Point(20, 12), new Point(45, 12));
        Assert.True(path.IsSuccess);
        Assert.Contains(path.Cells, c => c.X is >= 30 and <= 34 && (c.Y == 12 || c.Y == 13 || c.Y == 35 || c.Y == 36));
        // River cannot be crossed at a non-ford row.
        var blocked = AStarPathfinder.FindPath(grid, new Point(29, 5), new Point(36, 5));
        Assert.True(blocked.IsSuccess);
        Assert.Contains(blocked.Cells, c => c.Y == 12 || c.Y == 13 || c.Y == 35 || c.Y == 36);
    }

    [Fact]
    public void SceneBindsEntitiesPrefabsShadersFontsAudioAndHud()
    {
        using var h = new RtsHarness();
        var root = ProjectRoot();
        Assert.NotNull(h.Entity("CommandCenter"));
        Assert.NotNull(h.Entity("Camp"));
        Assert.NotNull(h.Entity("HUDCanvas"));
        Assert.NotNull(h.Entity("MinimapCanvas"));
        Assert.NotNull(h.Entity("FogOverlay"));
        Assert.NotNull(h.Entity("WaterSparkle"));
        Assert.NotNull(h.Entity("EnemySpawn"));
        foreach (var unit in new[] { "Worker", "Soldier", "Archer" }) Assert.NotNull(h.Entity(unit));
        for (var i = 1; i <= 8; i++) Assert.NotNull(h.Entity($"CrystalNode{i}"));

        foreach (var prefab in new[] { "Worker", "Soldier", "Archer", "Raider", "Brute", "CrystalNode", "CrystalNodeRich", "BarracksSite", "Barracks", "CommandCenter", "Camp" })
            Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Prefabs", prefab + ".prefab")), $"Missing prefab {prefab}");

        foreach (var font in new[] { "Kenney Future.ttf", "Kenney Future Narrow.ttf", "Kenney Blocks.ttf" })
            Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Fonts", font)), $"Missing font {font}");
        foreach (var fx in new[] { "crystal_pulse.fx", "water_sparkle.fx", "fog_of_war.fx" })
            Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Effects", fx)), $"Missing effect {fx}");

        var fog = h.Entity("FogOverlay").GetComponent<ShaderComponent>()!;
        Assert.Equal("fog_of_war", fog.EffectPath);
        Assert.Equal("water_sparkle", h.Entity("WaterSparkle").GetComponent<ShaderComponent>()!.EffectPath);
        Assert.Equal("crystal_pulse", h.Entity("CrystalNode1").GetComponent<ShaderComponent>()!.EffectPath);

        // Fonts: Future for labels/panels and Blocks for numerals/title.
        var futureLabel = h.Entity("Hud_CrystalTitle").GetComponent<LabelComponent>()!;
        Assert.Equal("Kenney Future", futureLabel.FontAssetPath);
        var blocksLabel = h.Entity("Hud_CrystalCount").GetComponent<LabelComponent>()!;
        Assert.Equal("Kenney Blocks", blocksLabel.FontAssetPath);
        Assert.Equal("Kenney Blocks", h.Entity("Hud_Title").GetComponent<LabelComponent>()!.FontAssetPath);
        Assert.Equal("Kenney Blocks", h.Entity("Hud_EndTitle").GetComponent<LabelComponent>()!.FontAssetPath);
        Assert.Equal("Kenney Future Narrow", h.Entity("Hud_Controls").GetComponent<LabelComponent>()!.FontAssetPath);

        // Audio: listener on camera, spatial SFX entities + looping music.
        Assert.NotNull(h.Entity("Camera").GetComponent<AudioListenerComponent>());
        Assert.True(ComponentOf<AudioComponent>(h.Entity("MusicLoop")).IsLooping);
        Assert.True(ComponentOf<AudioComponent>(h.Entity("MusicLoop")).PlayOnStart);
        Assert.True(ComponentOf<AudioComponent>(h.Entity("SfxHit")).SpatialEnabled);
        Assert.True(ComponentOf<AudioComponent>(h.Entity("Worker")).SpatialEnabled);

        // HUD initial state.
        h.Frames(2);
        Assert.Equal("150", LabelText(h.Scene, "Hud_CrystalCount"));
        Assert.Equal("SKIRMISH", LabelText(h.Scene, "Hud_Title"));
        Assert.False(string.IsNullOrWhiteSpace(LabelText(h.Scene, "Hud_WaveTimer")));
        Assert.Contains("LMB", LabelText(h.Scene, "Hud_Controls"));
        Assert.Contains("F2 Debug Overlay", LabelText(h.Scene, "Hud_Controls"));
        Assert.NotNull(h.Entity("Hud_CmdBuild").GetComponent<ButtonComponent>());
        Assert.True(h.Entity("Hud_CrystalCount").GetComponent<LabelComponent>()!.TextSize >= 80);
        Assert.True(h.Entity("Hud_Controls").GetComponent<LabelComponent>()!.TextSize >= 36);
        Assert.True(h.Entity("Hud_CmdBuildLabel").GetComponent<LabelComponent>()!.TextSize >= 44);

        // Canvas children keep their local offsets (editor-save hierarchy contract)
        // and every rendered label stays ASCII: SpriteFont.measure throws on glyphs
        // missing from the Kenney TTFs (e.g. middle dots / em dashes), which blanks
        // the live editor viewport.
        var crystalPanel = h.Entity("Hud_CrystalPanel").GetComponent<TransformComponent>()!;
        Assert.Equal(20f, crystalPanel.X, 2);
        Assert.Equal(16f, crystalPanel.Y, 2);
        Assert.Equal(20f, crystalPanel.XOffset, 2);
        Assert.Equal(16f, crystalPanel.YOffset, 2);
        foreach (var entity in h.Scene.Entities.GetSerializableEntities())
        {
            var label = entity?.GetComponent<LabelComponent>();
            if (label == null || string.IsNullOrEmpty(label.Text)) continue;
            Assert.True(label.Text.All(ch => ch <= 127),
                $"Label '{entity!.Name}' contains non-ASCII text that Kenney fonts cannot render: {label.Text}");
        }

        // Credits and licenses.
        var credits = File.ReadAllText(Path.Combine(root, "CREDITS.md"));
        foreach (var pack in new[] { "Tiny Town", "Micro Roguelike", "Pixel UI Pack", "Kenney Fonts", "Input Prompts" })
            Assert.Contains(pack, credits);
        foreach (var file in Directory.GetFiles(Path.Combine(root, "Licenses")))
            Assert.Contains("CC0", File.ReadAllText(file));
    }

    [Fact]
    public void SelectionRectShiftAddAndCommandCardContext()
    {
        using var h = new RtsHarness();
        var selection = ScriptInScene(h.Scene, "SelectionManager");
        var worker = h.Entity("Worker");
        var soldier = h.Entity("Soldier");
        var archer = h.Entity("Archer");

        var pos = (Func<GameObject, Vector2>)(go => go.GetComponent<TransformComponent>()!.WorldPosition);
        var minX = Math.Min(pos(worker).X, Math.Min(pos(soldier).X, pos(archer).X)) - 10;
        var minY = Math.Min(pos(worker).Y, Math.Min(pos(soldier).Y, pos(archer).Y)) - 10;
        var maxX = Math.Max(pos(worker).X, Math.Max(pos(soldier).X, pos(archer).X)) + 10;
        var maxY = Math.Max(pos(worker).Y, Math.Max(pos(soldier).Y, pos(archer).Y)) + 10;
        var rectType = ScriptType("RectF");
        var rect = Activator.CreateInstance(rectType, minX, minY, maxX - minX, maxY - minY)!;
        Call(selection, "SelectInRect", rect, false);
        h.Frames(2);
        Assert.Equal(3, Prop<int>(selection, "SelectedCount"));
        Assert.Contains("Worker", LabelText(h.Scene, "Hud_SelectionName"));

        Call(selection, "ClearSelection");
        Call(selection, "SelectSingle", worker, false);
        Call(selection, "SelectSingle", soldier, true);
        h.Frames(2);
        Assert.Equal(2, Prop<int>(selection, "SelectedCount"));
        Assert.Contains("+1", LabelText(h.Scene, "Hud_SelectionName"));

        // Click-picking a building selects its footprint.
        Call(selection, "SelectClickAtWorld", pos(h.Entity("CommandCenter")), false);
        h.Frames(2);
        Assert.Equal(1, Prop<int>(selection, "SelectedCount"));
        Assert.Equal("CommandCenter", LabelText(h.Scene, "Hud_SelectionName"));

        // Command card buttons are wired through GameEvents to OrderProcessor.
        Call(selection, "SelectSingle", worker, false);
        h.Frames(2);
        var buildButton = h.Entity("Hud_CmdBuild");
        var buildTransform = buildButton.GetComponent<TransformComponent>()!;
        Assert.True(buildTransform.ScaleX > 0.001f);
        var clickPoint = buildTransform.WorldPosition + new Vector2(20, 12);
        h.Click(clickPoint);
        Assert.True(Prop<bool>(ScriptInScene(h.Scene, "RtsBuildPlacer"), "IsPlacing"));
        h.Frames(2);
        Assert.True(h.Entity("Hud_PlacementPanel").GetComponent<TransformComponent>()!.ScaleX > 0.001f);
        Assert.True(h.Entity("Hud_PlacementHint").GetComponent<TransformComponent>()!.ScaleX > 0.001f);
        h.Tap(Keys.Escape);
        Assert.False(Prop<bool>(ScriptInScene(h.Scene, "RtsBuildPlacer"), "IsPlacing"));
        h.Frames(2);
        Assert.Equal(0f, h.Entity("Hud_PlacementPanel").GetComponent<TransformComponent>()!.ScaleX);
    }

    [Fact]
    public void CommandCardHotkeysTrainAndBuildForSelectionContext()
    {
        using var h = new RtsHarness();
        var selection = ScriptInScene(h.Scene, "SelectionManager");
        var orders = ScriptInScene(h.Scene, "OrderProcessor");
        var cc = h.Entity("CommandCenter");
        SetMatchProp(h.Scene, "Crystals", 150);

        // Building selected: 1 queues a Worker and spends 50 crystals.
        Call(selection, "SelectSingle", cc, false);
        h.Frames(2);
        Assert.Contains("[1]", LabelText(h.Scene, "Hud_CmdTrainWorkerLabel"));
        h.Tap(Keys.D1);
        Assert.Equal("TrainWorker", Prop<string>(orders, "LastOrder"));
        Assert.Equal(100, (int)MatchProp(h.Scene, "Crystals")!);
        Assert.Equal(1, Prop<int>(ScriptOf(cc, "Producer"), "QueueCount"));

        // Worker selected: B starts Barracks placement and Escape cancels.
        SetMatchProp(h.Scene, "Crystals", 200);
        var worker = h.Entity("Worker");
        Call(selection, "SelectSingle", worker, false);
        h.Frames(2);
        Assert.Contains("[B]", LabelText(h.Scene, "Hud_CmdBuildLabel"));
        Assert.Contains("[X]", LabelText(h.Scene, "Hud_CmdStopLabel"));
        h.Tap(Keys.B);
        Assert.True(Prop<bool>(ScriptInScene(h.Scene, "RtsBuildPlacer"), "IsPlacing"));
        Assert.Equal("BuildBarracks", Prop<string>(orders, "LastOrder"));
        h.Tap(Keys.Escape);
        h.Frames(2);
        Assert.False(Prop<bool>(ScriptInScene(h.Scene, "RtsBuildPlacer"), "IsPlacing"));

        // Barracks selected: 2/3 queue Soldier and Archer.
        SetMatchProp(h.Scene, "Crystals", 200);
        var cell = FindWalkableCell(h.Map, 18, 36);
        var world = new Vector2(cell.X * 16f + 8f, cell.Y * 16f + 8f);
        var spawn = ScriptType("RtsRuntimeUtil").GetMethod("SpawnPrefab", BindingFlags.Public | BindingFlags.Static)!;
        var barracks = (GameObject)spawn.Invoke(null, new object?[] { h.Scene, "Barracks", world })!;
        Assert.NotNull(barracks);
        Call(selection, "SelectSingle", barracks, false);
        h.Frames(2);
        Assert.Contains("[2]", LabelText(h.Scene, "Hud_CmdTrainSoldierLabel"));
        Assert.Contains("[3]", LabelText(h.Scene, "Hud_CmdTrainArcherLabel"));
        h.Tap(Keys.D2);
        Assert.Equal("TrainSoldier", Prop<string>(orders, "LastOrder"));
        h.Tap(Keys.D3);
        Assert.Equal("TrainArcher", Prop<string>(orders, "LastOrder"));
        Assert.Equal(2, Prop<int>(ScriptOf(barracks, "Producer"), "QueueCount"));
        Assert.Equal(70, (int)MatchProp(h.Scene, "Crystals")!);
    }

    [Fact]
    public void PlayerCombatUnitsAutoAcquireEnemiesAndCanAttackBuildings()
    {
        using var h = new RtsHarness();
        var soldier = h.Entity("Soldier");
        var archer = h.Entity("Archer");
        var soldierUnit = ScriptOf(soldier, "UnitController");
        var archerUnit = ScriptOf(archer, "UnitController");
        var spawn = ScriptType("RtsRuntimeUtil").GetMethod("SpawnPrefab", BindingFlags.Public | BindingFlags.Static)!;

        // Idle Soldier sees and charges a Raider placed nearby.
        var soldierPos = soldier.GetComponent<TransformComponent>()!.WorldPosition;
        var raider = (GameObject)spawn.Invoke(null, new object?[]
        {
            h.Scene, "Raider", soldierPos + new Vector2(28f, 0f)
        })!;
        Assert.NotNull(raider);

        // Idle Archer opens fire on a Raider inside its longer range.
        var archerPos = archer.GetComponent<TransformComponent>()!.WorldPosition;
        var raider2 = (GameObject)spawn.Invoke(null, new object?[]
        {
            h.Scene, "Raider", archerPos + new Vector2(-46f, 0f)
        })!;
        Assert.NotNull(raider2);

        h.Frames(90);
        Assert.Equal("Attack", PropObj(soldierUnit, "State")!.ToString());
        Assert.Equal("Attack", PropObj(archerUnit, "State")!.ToString());
        var raiderUnit = ScriptOf(raider, "UnitController");
        var raider2Unit = ScriptOf(raider2, "UnitController");
        Assert.True(Prop<bool>(raiderUnit, "IsDead") || Prop<int>(raiderUnit, "Hp") < Prop<int>(raiderUnit, "MaxHp"));
        Assert.True(Prop<bool>(raider2Unit, "IsDead") || Prop<int>(raider2Unit, "Hp") < Prop<int>(raider2Unit, "MaxHp"));

        // Fresh melee Soldier next to the enemy Camp auto-attacks the building
        // (footprint-aware range so adjacency is enough to land hits).
        var camp = h.Entity("Camp");
        var campProducer = ScriptOf(camp, "Producer");
        var campHpBefore = Prop<int>(campProducer, "Hp");
        var campCell = FindWalkableCell(h.Map, 52, 10);
        var campAdjacent = new Vector2(campCell.X * 16f + 8f, campCell.Y * 16f + 8f);
        var attacker = (GameObject)spawn.Invoke(null, new object?[] { h.Scene, "Soldier", campAdjacent })!;
        Assert.NotNull(attacker);
        h.Frames(90);
        Assert.Equal("Attack", PropObj(ScriptOf(attacker, "UnitController"), "State")!.ToString());
        Assert.True(Prop<int>(campProducer, "Hp") < campHpBefore,
            "Melee Soldier should be able to reach the enemy Camp from an adjacent cell");
    }

    [Fact]
    public void FriendlyUnitsDoNotBlockMovingHeadOnOrToOccupiedCells()
    {
        using var h = new RtsHarness();
        var worker = h.Entity("Worker");
        var soldier = h.Entity("Soldier");
        var archer = h.Entity("Archer");
        var workerTransform = worker.GetComponent<TransformComponent>()!;
        var soldierTransform = soldier.GetComponent<TransformComponent>()!;
        var archerTransform = archer.GetComponent<TransformComponent>()!;

        var cellA = FindWalkableCell(h.Map, 14, 41);
        var cellB = FindWalkableCell(h.Map, 18, 41);
        var posA = new Vector2(cellA.X * 16f + 8f, cellA.Y * 16f + 8f);
        var posB = new Vector2(cellB.X * 16f + 8f, cellB.Y * 16f + 8f);
        workerTransform.WorldPosition = posA;
        soldierTransform.WorldPosition = posB;

        var workerUnit = ScriptOf(worker, "UnitController");
        var soldierUnit = ScriptOf(soldier, "UnitController");
        var workerPath = worker.GetComponent<PathfinderComponent>()!;
        var soldierPath = soldier.GetComponent<PathfinderComponent>()!;

        // Two friendlies ordered to swap places used to stall head-on.
        Call(workerUnit, "OrderMove", posB, false);
        Call(soldierUnit, "OrderMove", posA, false);
        for (var i = 0; i < 900 && (workerPath.State != PathState.Completed || soldierPath.State != PathState.Completed); i++)
            h.Frames(1);
        Assert.Equal(PathState.Completed, workerPath.State);
        Assert.Equal(PathState.Completed, soldierPath.State);
        Assert.True(Vector2.Distance(workerTransform.WorldPosition, posB) < 20f,
            $"Worker stalled at {workerTransform.WorldPosition}, target {posB}");
        Assert.True(Vector2.Distance(soldierTransform.WorldPosition, posA) < 20f,
            $"Soldier stalled at {soldierTransform.WorldPosition}, target {posA}");

        // Moving onto a cell occupied by a friendly also completes.
        var occupiedTarget = workerTransform.WorldPosition;
        var archerUnit = ScriptOf(archer, "UnitController");
        var archerPath = archer.GetComponent<PathfinderComponent>()!;
        Call(archerUnit, "OrderMove", occupiedTarget, false);
        for (var i = 0; i < 900 && archerPath.State != PathState.Completed; i++)
            h.Frames(1);
        Assert.Equal(PathState.Completed, archerPath.State);
        Assert.True(Vector2.Distance(archerTransform.WorldPosition, occupiedTarget) < 24f,
            $"Archer stalled at {archerTransform.WorldPosition}, target {occupiedTarget}");
    }

    [Fact]
    public void SingleUnitMoveUsesAStarAndArrives()
    {
        using var h = new RtsHarness();
        var selection = ScriptInScene(h.Scene, "SelectionManager");
        var orders = ScriptInScene(h.Scene, "OrderProcessor");
        var worker = h.Entity("Worker");
        Call(selection, "SelectSingle", worker, false);
        h.Frames(2);

        var targetCell = FindWalkableCell(h.Map, 16, 35);
        var target = new Vector2(targetCell.X * 16f + 8f, targetCell.Y * 16f + 8f);
        Call(orders, "IssueMoveForSelection", target);
        var pathfinder = worker.GetComponent<PathfinderComponent>()!;
        var flow = worker.GetComponent<FlowFieldComponent>()!;
        Assert.Equal(PathState.Pending, pathfinder.State);
        Assert.Equal(FlowFieldState.Idle, flow.State);
        Assert.Equal(0, Prop<int>(orders, "LastMoveUsedFlowField"));

        for (var i = 0; i < 600 && pathfinder.State != PathState.Completed; i++) h.Frames(1);
        Assert.Equal(PathState.Completed, pathfinder.State);
        var position = worker.GetComponent<TransformComponent>()!.WorldPosition;
        Assert.True(Vector2.Distance(position, target) < 12f, $"Worker stopped at {position}, target {target}");
    }

    [Fact]
    public void F1TogglesMultiUnitOrdersBetweenFlowFieldAndAStar()
    {
        using var h = new RtsHarness();
        var selection = ScriptInScene(h.Scene, "SelectionManager");
        var orders = ScriptInScene(h.Scene, "OrderProcessor");
        var flowSystem = h.Scene.Systems.GetSystem<FlowFieldPathfindingSystem>()!;
        var units = new[] { h.Entity("Worker"), h.Entity("Soldier"), h.Entity("Archer") };
        foreach (var u in units) Call(selection, "SelectSingle", u, false);
        // SelectSingle additive to accumulate all three.
        Call(selection, "ClearSelection");
        foreach (var u in units) Call(selection, "SelectSingle", u, true);
        h.Frames(2);
        Assert.Equal(3, Prop<int>(selection, "SelectedCount"));
        Assert.True((bool)MatchProp(h.Scene, "UseFlowFields")!);
        Assert.False((bool)MatchProp(h.Scene, "ShowDebugOverlay")!);

        var targetCell = FindWalkableCell(h.Map, 18, 36);
        var target = new Vector2(targetCell.X * 16f + 8f, targetCell.Y * 16f + 8f);
        Call(orders, "IssueMoveForSelection", target);
        Assert.Equal(3, Prop<int>(orders, "LastMoveUsedFlowField"));
        foreach (var u in units)
        {
            Assert.Equal(FlowFieldState.Pending, u.GetComponent<FlowFieldComponent>()!.State);
            Assert.NotEqual(PathState.Pending, u.GetComponent<PathfinderComponent>()!.State);
        }
        h.Frames(2);
        Assert.True(flowSystem.FieldCount >= 1);

        // F1 toggles to per-unit A*.
        h.Tap(Keys.F1);
        Assert.False((bool)MatchProp(h.Scene, "UseFlowFields")!);
        Assert.False((bool)MatchProp(h.Scene, "ShowDebugOverlay")!);
        var target2 = FindWalkableCell(h.Map, 12, 34);
        var targetWorld2 = new Vector2(target2.X * 16f + 8f, target2.Y * 16f + 8f);
        Call(orders, "IssueMoveForSelection", targetWorld2);
        Assert.Equal(0, Prop<int>(orders, "LastMoveUsedFlowField"));
        foreach (var u in units)
        {
            Assert.Equal(PathState.Pending, u.GetComponent<PathfinderComponent>()!.State);
            Assert.Equal(FlowFieldState.Idle, u.GetComponent<FlowFieldComponent>()!.State);
        }

        // Toggle back on. F1 only switches movement mode; debug routes stay hidden.
        h.Tap(Keys.F1);
        Assert.True((bool)MatchProp(h.Scene, "UseFlowFields")!);
        Assert.False((bool)MatchProp(h.Scene, "ShowDebugOverlay")!);

        // F2 toggles the optional debug overlay (field arrows + separation rings).
        h.Tap(Keys.F2);
        Assert.True((bool)MatchProp(h.Scene, "ShowDebugOverlay")!);
        h.Tap(Keys.F2);
        Assert.False((bool)MatchProp(h.Scene, "ShowDebugOverlay")!);
        Assert.Contains(h.Scene.Systems.GetRegisteredSystems(), s => s.GetType().Name == "RtsOverlaySystem");
    }

    [Fact]
    public void UnitAttackPlaysScalePopAnimationAndReturnsToNormal()
    {
        using var h = new RtsHarness();
        var soldier = h.Entity("Soldier");
        var soldierTransform = soldier.GetComponent<TransformComponent>()!;
        var spawn = ScriptType("RtsRuntimeUtil").GetMethod("SpawnPrefab", BindingFlags.Public | BindingFlags.Static)!;
        var raider = (GameObject)spawn.Invoke(null, new object?[]
        {
            h.Scene, "Raider", soldierTransform.WorldPosition + new Vector2(10f, 0f)
        })!;
        Assert.NotNull(raider);
        var unit = ScriptOf(soldier, "UnitController");
        Call(unit, "OrderAttack", raider);

        var sawActive = false;
        var maxScale = 1f;
        for (var i = 0; i < 120; i++)
        {
            h.Frames(1);
            var current = ScriptOf(soldier, "UnitController");
            if (Prop<bool>(current, "AttackAnimationActive")) sawActive = true;
            maxScale = Math.Max(maxScale, Prop<float>(current, "CurrentScaleX"));
            if (Prop<int>(current, "AttackAnimationSerial") >= 1 &&
                !Prop<bool>(current, "AttackAnimationActive") && i > 15)
                break;
        }

        Assert.True(sawActive, "Attack animation never became active");
        Assert.True(Prop<int>(ScriptOf(soldier, "UnitController"), "AttackAnimationSerial") >= 1);
        Assert.True(maxScale > 1.1f, $"Expected a visible scale pop, max scale was {maxScale}");
        Assert.InRange(Prop<float>(ScriptOf(soldier, "UnitController"), "CurrentScaleX"), 0.98f, 1.02f);
        Assert.InRange(Prop<float>(ScriptOf(soldier, "UnitController"), "CurrentScaleY"), 0.98f, 1.02f);
    }

    [Fact]
    public void HarvestDepositRoundTripAndCrystalDepletionClearsColliderTile()
    {
        using var h = new RtsHarness();
        var selection = ScriptInScene(h.Scene, "SelectionManager");
        var orders = ScriptInScene(h.Scene, "OrderProcessor");
        var worker = h.Entity("Worker");
        var node = h.Entity("CrystalNode1");
        var crystal = ScriptOf(node, "CrystalNode");
        var beforeAmount = Prop<int>(crystal, "Amount");

        Call(selection, "SelectSingle", worker, false);
        h.Frames(2);
        var nodePos = node.GetComponent<TransformComponent>()!.WorldPosition;
        Call(orders, "IssueContextualOrderAtWorld", nodePos);
        var unit = ScriptOf(worker, "UnitController");
        Assert.Equal("Harvest", PropObj(unit, "State")!.ToString());

        var crystalsBefore = (int)MatchProp(h.Scene, "Crystals")!;
        for (var i = 0; i < 900; i++)
        {
            h.Frames(1);
            if ((int)MatchProp(h.Scene, "Crystals")! > crystalsBefore) break;
        }
        Assert.True((int)MatchProp(h.Scene, "Crystals")! > crystalsBefore, "Worker did not deposit harvested crystal");
        Assert.True(Prop<int>(crystal, "Amount") < beforeAmount);
        Assert.True((int)MatchProp(h.Scene, "CrystalsMined")! > 0);
        h.Frames(2);
        Assert.True(int.Parse(LabelText(h.Scene, "Hud_CrystalCount")) > 150);

        // Depleting the node releases its engine footprint (which restores the
        // snapshotted cell) and then writes the data-driven base terrain
        // (majority walkable neighbor — sand here), bumping the map version.
        var cell = new Point(15, 39);
        Assert.True(h.Map.IsCellColliderSolid(cell.X, cell.Y));
        var versionBefore = h.Map.Version;
        Call(crystal, "TakeAmount", 999999);
        Assert.True(Prop<bool>(crystal, "IsDepleted"));
        h.Frames(3); // footprint unregister runs deferred, then the base restore lands in the script band
        Assert.False(h.Map.IsCellColliderSolid(cell.X, cell.Y));
        Assert.Equal(3, h.Map.GetGridValue(cell.X, cell.Y)); // dirt — data-driven base (tie: lowest walkable neighbor index)
        Assert.True(h.Map.Version > versionBefore);
        Assert.True(new NavigationGrid(h.Map).IsWalkable(cell.X, cell.Y));
    }

    [Fact]
    public void FlowFieldAndAStarBothRouteThroughFordsOnAuthoredMap()
    {
        using var h = new RtsHarness();
        var grid = new NavigationGrid(h.Map);
        var start = new Point(20, 10);
        var goal = new Point(45, 12);
        var astar = AStarPathfinder.FindPath(grid, start, goal);
        Assert.True(astar.IsSuccess);
        Assert.Contains(astar.Cells, c => IsFord(h.Map, c.X, c.Y));

        var field = FlowFieldPathfinder.BuildField(grid, goal);
        Assert.NotNull(field);
        var cell = start;
        var crossedFord = false;
        for (var step = 0; step < 200 && cell != field!.Target; step++)
        {
            if (IsFord(h.Map, cell.X, cell.Y)) crossedFord = true;
            var dir = field.DirectionAt(cell);
            Assert.True(dir.LengthSquared() > 0.001f, $"No direction at {cell}");
            var next = new Point(cell.X + Math.Sign(MathF.Round(dir.X)), cell.Y + Math.Sign(MathF.Round(dir.Y)));
            Assert.True(grid.IsWalkable(next.X, next.Y));
            cell = next;
        }
        Assert.True(crossedFord, "Flow field did not route through a ford");
        Assert.Equal(field!.Target, cell);
    }

    private static bool IsFord(Map map, int x, int y)
        => map.TileDataGrid[x, y] is TileDataComponent tile && tile.Tags.Contains("ford");

    private static Point FindWalkableCell(Map map, int aroundX, int aroundY)
    {
        for (var r = 0; r < 10; r++)
            for (var y = aroundY - r; y <= aroundY + r; y++)
                for (var x = aroundX - r; x <= aroundX + r; x++)
                    if (x >= 0 && y >= 0 && x < map.Width && y < map.Height && !map.IsCellColliderSolid(x, y))
                        return new Point(x, y);
        return new Point(aroundX, aroundY);
    }

    [Fact]
    public void BuildPlacementValidityCompletionPaintsColliderTilesAndProductionWorks()
    {
        using var h = new RtsHarness();
        var selection = ScriptInScene(h.Scene, "SelectionManager");
        var orders = ScriptInScene(h.Scene, "OrderProcessor");
        var placer = ScriptInScene(h.Scene, "RtsBuildPlacer");
        var worker = h.Entity("Worker");

        // Placement validity rules.
        Assert.False((bool)Call(placer, "IsPlacementCellValid", 31, 4, 3, 3)!);   // water
        Assert.False((bool)Call(placer, "IsPlacementCellValid", 8, 38, 3, 3)!);   // overlaps CommandCenter footprint
        Assert.False((bool)Call(placer, "IsPlacementCellValid", 62, 46, 4, 4)!); // out of bounds
        Assert.False((bool)Call(placer, "IsPlacementCellValid", 14, 42, 3, 3)!); // overlaps Worker

        Point? buildCell = null;
        for (var y = 32; y < 44 && buildCell == null; y++)
            for (var x = 12; x < 24 && buildCell == null; x++)
                if ((bool)Call(placer, "IsPlacementCellValid", x, y, 3, 3)!)
                    buildCell = new Point(x, y);
        Assert.NotNull(buildCell);

        Call(selection, "SelectSingle", worker, false);
        h.Frames(2);
        Call(orders, "CommandBuildBarracks");
        Assert.True(Prop<bool>(placer, "IsPlacing"));
        var crystalsBefore = (int)MatchProp(h.Scene, "Crystals")!;
        var placed = (bool)Call(placer, "TryPlaceAtCell", buildCell!.Value.X, buildCell.Value.Y)!;
        Assert.True(placed);
        Assert.False(Prop<bool>(placer, "IsPlacing"));
        Assert.Equal(crystalsBefore - 120, (int)MatchProp(h.Scene, "Crystals")!);
        var site = (GameObject)PropObj(placer, "LastPlacedEntity")!;
        Assert.NotNull(site);
        var producer = ScriptOf(site, "Producer");
        Assert.True(Prop<bool>(producer, "UnderConstruction"));
        Assert.Equal("Build", PropObj(ScriptOf(worker, "UnitController"), "State")!.ToString());

        var versionBefore = h.Map.Version;
        for (var i = 0; i < 600 && Prop<bool>(producer, "UnderConstruction"); i++)
            h.Frames(1);
        Assert.False(Prop<bool>(producer, "UnderConstruction"));
        Assert.True(Prop<int>(producer, "ConstructionCompletions") >= 1);
        h.Frames(3); // the engine occupancy system executes the deferred register on the next update
        Assert.True(h.Map.Version > versionBefore);
        for (var y = buildCell.Value.Y; y < buildCell.Value.Y + 3; y++)
            for (var x = buildCell.Value.X; x < buildCell.Value.X + 3; x++)
            {
                Assert.True(h.Map.IsCellColliderSolid(x, y), $"Cell ({x},{y}) should be a building collider");
                Assert.Equal(9, h.Map.GetGridValue(x, y));
            }
        Assert.True(new NavigationGrid(h.Map).IsBlocked(buildCell.Value.X, buildCell.Value.Y));

        // Production: select CommandCenter, train a Worker, wait for the prefab spawn.
        var cc = h.Entity("CommandCenter");
        Call(selection, "ClearSelection");
        Call(selection, "SelectSingle", cc, false);
        h.Frames(2);
        var ccProducer = ScriptOf(cc, "Producer");
        SetMatchProp(h.Scene, "Crystals", 150);
        var crystalsBeforeTrain = (int)MatchProp(h.Scene, "Crystals")!;
        Call(orders, "CommandTrainWorker");
        Assert.Equal(crystalsBeforeTrain - 50, (int)MatchProp(h.Scene, "Crystals")!);
        Assert.Equal(1, Prop<int>(ccProducer, "QueueCount"));
        var unitsBefore = (int)MatchProp(h.Scene, "UnitsTrained")!;
        for (var i = 0; i < 400 && (int)MatchProp(h.Scene, "UnitsTrained")! == unitsBefore; i++) h.Frames(1);
        Assert.Equal(unitsBefore + 1, (int)MatchProp(h.Scene, "UnitsTrained")!);
        Assert.Equal(0, Prop<int>(ccProducer, "QueueCount"));
    }

    [Fact]
    public void WaveDirectorSpawnsSharedFlowFieldGroupWithSeparationSpacing()
    {
        using var h = new RtsHarness();
        var waves = ScriptInScene(h.Scene, "WaveDirector");
        var flowSystem = h.Scene.Systems.GetSystem<FlowFieldPathfindingSystem>()!;
        int spawnedBefore = Prop<int>(waves, "SpawnedCount");
        // Drive the assertion from Waves.database so balance tuning (enemy
        // counts) does not invalidate the spacing/flow-field regression.
        var wave1Row = h.Scene.Database!.GetDatabaseByName("Waves")!.GetComponent("Wave1")!;
        var wave1Count = Prop<List<int>>(wave1Row, "UnitCounts")[0];
        Assert.True(wave1Count >= 2, "Wave1 should spawn at least two units for spacing");
        Call(waves, "TriggerNextWaveNow");
        for (var i = 0; i < 500 && Prop<int>(waves, "SpawnedCount") < spawnedBefore + wave1Count; i++)
            h.Frames(1);
        Assert.True(Prop<int>(waves, "SpawnedCount") >= spawnedBefore + wave1Count);
        Assert.True(Prop<bool>(waves, "FlowFieldOrderIssued"));
        h.Frames(2);

        var enemies = h.Scene.Entities.GetSerializableEntities()
            .Where(e => e != null && TryScriptOf(e, "UnitController") is { } s && PropObj(s, "Faction")!.ToString() == "Red")
            .ToList();
        Assert.True(enemies.Count >= wave1Count, $"Expected {wave1Count} spawned Raiders, found {enemies.Count}");
        Assert.All(enemies, e => Assert.Equal(FlowFieldState.Following, e.GetComponent<FlowFieldComponent>()!.State));
        h.Frames(2);
        Assert.True(flowSystem.FieldCount >= 1);
        Assert.Equal(1, flowSystem.FieldCount); // all wave units share one target field

        // Separation: spawned units near the camp spawn ring stay apart.
        h.Frames(30);
        var positions = enemies.Select(e => e.GetComponent<TransformComponent>()!.WorldPosition).ToList();
        for (var i = 0; i < positions.Count; i++)
            for (var j = i + 1; j < positions.Count; j++)
                Assert.True(Vector2.Distance(positions[i], positions[j]) >= 7f,
                    $"Wave units ({i},{j}) overlap after separation: {Vector2.Distance(positions[i], positions[j]):F2}");

        // Stream toward the player base via the fords (shared flow field rebuilds when map changes).
        var versionBefore = h.Map.Version;
        h.Map.SetGridValue(32, 12, 7); // block north ford temporarily
        h.Map.SetTileData(32, 12, (DataComponent)h.Map.TileDataGrid[32, 13]!.Clone());
        Assert.True(h.Map.Version > versionBefore);
        h.Frames(2);
        Assert.True(flowSystem.FieldCount >= 1);

        var waveRow = ScriptInScene(h.Scene, "WaveDirector");
        Assert.Equal(0, Prop<int>(waveRow, "CurrentWaveIndex"));
        Assert.Equal("Wave1", PropObj(waveRow, "ActiveWaveName")!.ToString());
    }

    [Fact]
    public void WinLoseOverlaysAndRestartThroughSceneChange()
    {
        using var h = new RtsHarness();
        var camp = h.Entity("Camp");
        var campProducer = ScriptOf(camp, "Producer");
        Call(campProducer, "TakeDamage", 999999, null);
        Assert.Equal("Victory", MatchProp(h.Scene, "Phase")!.ToString());
        h.Frames(2);
        var hud = ScriptInScene(h.Scene, "RtsHud");
        Assert.True(Prop<bool>(hud, "EndOverlayVisible"));
        Assert.Equal("VICTORY", PropObj(hud, "EndTitleText")!.ToString());

        // Restart via RequestSceneChange + R now requires explicit
        // confirmation (plan doc 35 §8.5): the first press only arms it, the
        // second reloads the skirmish fresh via the host.
        var oldScene = h.Scene;
        h.Tap(Keys.R, holdFrames: 1, afterFrames: 3);
        Assert.Same(oldScene, h.Scene);
        Assert.Equal("Victory", MatchProp(h.Scene, "Phase")!.ToString());
        h.Tap(Keys.R, holdFrames: 1, afterFrames: 3);
        Assert.NotSame(oldScene, h.Scene);
        Assert.Equal("Skirmish", h.Scene.SceneName);
        Assert.Equal("Playing", MatchProp(h.Scene, "Phase")!.ToString());
        Assert.Equal(150, (int)MatchProp(h.Scene, "Crystals")!);

        using var h2 = new RtsHarness();
        var cc = h2.Entity("CommandCenter");
        Call(ScriptOf(cc, "Producer"), "TakeDamage", 999999, null);
        Assert.Equal("Defeat", MatchProp(h2.Scene, "Phase")!.ToString());
        h2.Frames(2);
        var hud2 = ScriptInScene(h2.Scene, "RtsHud");
        Assert.Equal("DEFEAT", PropObj(hud2, "EndTitleText")!.ToString());
    }

    [Fact]
    public void MinimapFogCameraAndDebugOverlayWork()
    {
        using var h = new RtsHarness();
        var minimap = ScriptInScene(h.Scene, "MinimapController");
        Assert.Equal(64, Prop<int>(minimap, "ThumbnailWidth"));
        Assert.Equal(48, Prop<int>(minimap, "ThumbnailHeight"));
        Assert.Equal(192, Prop<int>(minimap, "MinimapPixelWidth"));
        Assert.Equal(144, Prop<int>(minimap, "MinimapPixelHeight"));
        var waterColor = (Color)Call(minimap, "ThumbnailColorAt", 32, 4)!;
        var grassColor = (Color)Call(minimap, "ThumbnailColorAt", 2, 46)!;
        Assert.True(waterColor.B > waterColor.R, "Water thumbnail colour should be blue");
        Assert.True(grassColor.G >= grassColor.R, "Grass thumbnail colour should be green");
        Assert.True(Prop<int>(minimap, "VisibleDotCount") > 0);

        // Minimap has a GameCamera and camera rect follows the view.
        var cameraEntity = h.Entity("Camera");
        var camera = cameraEntity.GetComponent<GameCameraComponent>()!;
        var cameraTransform = cameraEntity.GetComponent<TransformComponent>()!;
        Assert.NotNull(cameraEntity.GetComponent<AudioListenerComponent>());

        // Click-to-pan via minimap.
        var rect = (Rectangle)PropObj(minimap, "ScreenRect")!;
        var cameraBefore = cameraTransform.WorldPosition;
        var clickPoint = new Vector2(rect.X + rect.Width * 0.7f, rect.Y + rect.Height * 0.3f);
        h.Click(clickPoint);
        h.Frames(2);
        var panTarget = (Vector2?)PropObj(minimap, "LastPanTarget");
        Assert.NotNull(panTarget);
        Assert.True(Vector2.Distance(cameraTransform.WorldPosition, cameraBefore) > 1f);

        // Camera pan clamps to map bounds and wheel changes zoom.
        var rig = ScriptOf(cameraEntity, "CameraRig");
        var startZoom = camera.Zoom;
        h.Input.ScrollWheel += 120;
        h.Frames(2);
        Assert.NotEqual(startZoom, camera.Zoom);
        h.Input.ScrollWheel -= 120;
        h.Frames(2);
        h.Input.Keys.Add(Keys.D);
        h.Frames(200);
        h.Input.Keys.Remove(Keys.D);
        h.Frames(2);
        Assert.InRange(cameraTransform.WorldPosition.X, 0f, 1024f);
        Assert.InRange(cameraTransform.WorldPosition.Y, 0f, 768f);
        Assert.Equal(1024, camera.LimitRight);
        Assert.Equal(768, camera.LimitBottom);

        // Fog of war mask feed.
        var fog = ScriptOf(h.Entity("FogOverlay"), "FogMaskFeed");
        Assert.Equal(64, Prop<int>(fog, "MaskWidth"));
        Assert.Equal(48, Prop<int>(fog, "MaskHeight"));
        Assert.True(Prop<int>(fog, "UpdateCount") >= 1);
        Assert.True(Prop<int>(fog, "ExploredCellCount") > 0);
        var nearWorker = h.Entity("Worker").GetComponent<TransformComponent>()!.WorldPosition;
        var nearCell = RtsWorldToCell(h.Map, nearWorker);
        var nearColor = (Color)Call(fog, "MaskColorAt", nearCell.X, nearCell.Y)!;
        var farColor = (Color)Call(fog, "MaskColorAt", 60, 0)!;
        Assert.True(nearColor.R > 64, "Cell under the player Worker should be visible");
        Assert.True(farColor.G == 0 && farColor.R < 64, "Far corner should be unexplored");
        var updatesBefore = Prop<int>(fog, "UpdateCount");
        h.Frames(30);
        Assert.True(Prop<int>(fog, "UpdateCount") > updatesBefore, "Fog mask should refresh periodically");

        // Debug overlay system registered and flow-field debugging flag.
        Assert.Contains(h.Scene.Systems.GetRegisteredSystems(), s => s.GetType().Name == "RtsOverlaySystem");
        Assert.True((bool)MatchProp(h.Scene, "UseFlowFields")!);
    }

    [Fact]
    public void CompletedBuildingRegistersFootprintAndDestructionRestoresTiles()
    {
        using var h = new RtsHarness();
        var selection = ScriptInScene(h.Scene, "SelectionManager");
        var orders = ScriptInScene(h.Scene, "OrderProcessor");
        var placer = ScriptInScene(h.Scene, "RtsBuildPlacer");
        var worker = h.Entity("Worker");

        Point? buildCell = null;
        for (var y = 32; y < 44 && buildCell == null; y++)
            for (var x = 12; x < 24 && buildCell == null; x++)
                if ((bool)Call(placer, "IsPlacementCellValid", x, y, 3, 3)!)
                    buildCell = new Point(x, y);
        Assert.NotNull(buildCell);

        var cells = new List<Point>();
        for (var y = buildCell!.Value.Y; y < buildCell.Value.Y + 3; y++)
            for (var x = buildCell.Value.X; x < buildCell.Value.X + 3; x++)
                cells.Add(new Point(x, y));
        var baseGrid = cells.ToDictionary(c => c, c => h.Map.GetGridValue(c.X, c.Y));

        Call(selection, "SelectSingle", worker, false);
        h.Frames(2);
        Call(orders, "CommandBuildBarracks");
        var placed = (bool)Call(placer, "TryPlaceAtCell", buildCell.Value.X, buildCell.Value.Y)!;
        Assert.True(placed);
        var site = (GameObject)PropObj(placer, "LastPlacedEntity")!;
        var producer = ScriptOf(site, "Producer");

        for (var i = 0; i < 600 && Prop<bool>(producer, "UnderConstruction"); i++)
            h.Frames(1);
        Assert.False(Prop<bool>(producer, "UnderConstruction"));
        h.Frames(3); // the occupancy system executes the deferred register on the next update

        // The engine footprint component owns the occupancy: structure tiles,
        // solid cells, and a registered footprint anchored at the placement cell.
        var footprint = ComponentOf<GridFootprintOccupancyComponent>(site);
        Assert.True(footprint.IsRegistered);
        Assert.Equal((buildCell.Value.X, buildCell.Value.Y), footprint.AnchorCell);
        foreach (var c in cells)
        {
            Assert.Equal(9, h.Map.GetGridValue(c.X, c.Y));
            Assert.True(h.Map.IsCellColliderSolid(c.X, c.Y), $"Cell ({c.X},{c.Y}) should be solid while the building stands");
        }

        // Destroying the building releases the occupancy and restores the
        // pre-construction tiles verbatim (no leftover invisible colliders).
        var versionBefore = h.Map.Version;
        Call(producer, "TakeDamage", 999999, null);
        h.Frames(3);
        Assert.True(Prop<bool>(producer, "IsDestroyed"));
        Assert.False(footprint.IsRegistered);
        foreach (var c in cells)
        {
            Assert.Equal(baseGrid[c], h.Map.GetGridValue(c.X, c.Y));
            Assert.False(h.Map.IsCellColliderSolid(c.X, c.Y), $"Cell ({c.X},{c.Y}) should be walkable after destruction");
        }
        Assert.True(h.Map.Version > versionBefore);
        Assert.True(new NavigationGrid(h.Map).IsWalkable(buildCell.Value.X, buildCell.Value.Y));
    }

    [Fact]
    public void DestroyedBuildingRefreshesStaleMinimapTerrain()
    {
        using var h = new RtsHarness();
        var selection = ScriptInScene(h.Scene, "SelectionManager");
        var orders = ScriptInScene(h.Scene, "OrderProcessor");
        var placer = ScriptInScene(h.Scene, "RtsBuildPlacer");
        var minimap = ScriptInScene(h.Scene, "MinimapController");
        var worker = h.Entity("Worker");

        Point? buildCell = null;
        for (var y = 32; y < 44 && buildCell == null; y++)
            for (var x = 12; x < 24 && buildCell == null; x++)
                if ((bool)Call(placer, "IsPlacementCellValid", x, y, 3, 3)!)
                    buildCell = new Point(x, y);
        Assert.NotNull(buildCell);

        Call(selection, "SelectSingle", worker, false);
        h.Frames(2);
        Call(orders, "CommandBuildBarracks");
        var placed = (bool)Call(placer, "TryPlaceAtCell", buildCell!.Value.X, buildCell.Value.Y)!;
        Assert.True(placed);
        var site = (GameObject)PropObj(placer, "LastPlacedEntity")!;
        var producer = ScriptOf(site, "Producer");
        for (var i = 0; i < 600 && Prop<bool>(producer, "UnderConstruction"); i++)
            h.Frames(1);
        h.Frames(20); // stale-terrain rebuild is throttled to 0.25s of drifted map version
        var rebuildsBefore = Prop<int>(minimap, "ThumbnailRebuildCount");

        Call(producer, "TakeDamage", 999999, null);
        h.Frames(20);
        Assert.True(Prop<int>(minimap, "ThumbnailRebuildCount") > rebuildsBefore,
            "Minimap terrain thumbnail should refresh after the footprint cells change");
    }

    [Fact]
    public void PlacementWithMissingPrefabRefundsInsteadOfConsuming()
    {
        using var h = new RtsHarness();
        var placer = ScriptInScene(h.Scene, "RtsBuildPlacer");

        // Bind a row whose prefabs do not exist, bypassing BeginPlacement.
        var rowType = ScriptType("RtsBuildingDataComponent");
        var row = Activator.CreateInstance(rowType)!;
        rowType.GetProperty("DisplayName")!.SetValue(row, "MissingBuilding");
        rowType.GetProperty("Cost")!.SetValue(row, 40);
        placer.GetType().GetProperty("FootprintW")!.SetValue(placer, 2);
        placer.GetType().GetProperty("FootprintH")!.SetValue(placer, 2);
        placer.GetType().GetField("_row", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(placer, row);

        Point? buildCell = null;
        for (var y = 20; y < 32 && buildCell == null; y++)
            for (var x = 12; x < 24 && buildCell == null; x++)
                if ((bool)Call(placer, "IsPlacementCellValid", x, y, 2, 2)!)
                    buildCell = new Point(x, y);
        Assert.NotNull(buildCell);

        SetMatchProp(h.Scene, "Crystals", 150);
        var placed = (bool)Call(placer, "TryPlaceAtCell", buildCell!.Value.X, buildCell.Value.Y)!;
        Assert.False(placed);
        Assert.Equal(150, (int)MatchProp(h.Scene, "Crystals")!); // refund, never consume
        Assert.Null(PropObj(placer, "LastPlacedEntity"));
    }

    [Fact]
    public void ZoomActionsAreEdgeTriggeredPerPress()
    {
        using var h = new RtsHarness();
        var cameraEntity = h.Entity("Camera");
        var camera = cameraEntity.GetComponent<GameCameraComponent>()!;
        var rig = ScriptOf(cameraEntity, "CameraRig");
        var step = Prop<float>(rig, "ZoomStep");
        h.Frames(2);

        // Holding E for many frames zooms exactly one step for the whole hold.
        var zoomBefore = camera.Zoom;
        h.Input.Keys.Add(Keys.E);
        h.Frames(8);
        h.Input.Keys.Remove(Keys.E);
        h.Frames(2);
        Assert.Equal(zoomBefore + step, camera.Zoom, 3f);

        // A second press steps again; Q steps back down, once per press.
        zoomBefore = camera.Zoom;
        h.Tap(Keys.E);
        Assert.Equal(zoomBefore + step, camera.Zoom, 3f);

        zoomBefore = camera.Zoom;
        h.Input.Keys.Add(Keys.Q);
        h.Frames(8);
        h.Input.Keys.Remove(Keys.Q);
        h.Frames(2);
        Assert.Equal(zoomBefore - step, camera.Zoom, 3f);
    }

    // -------------------------------------------------- DataLink adoption

    [Fact]
    public void DataLinkBindingsReplaceTemplateRowSlots()
    {
        using var h = new RtsHarness();

        // Single-binding consumers (units, buildings, crystal nodes) bind their
        // database rows through the plain engine component keyed by
        // DatabaseName/RowName/AssetID (doc 35 §4.1).
        var workerLink = ComponentOf<DataLinkComponent>(h.Entity("Worker"));
        Assert.Equal("Units", workerLink.DatabaseName);
        Assert.Equal("Worker", workerLink.RowName);
        Assert.Equal("RtsUnitDataComponent", workerLink.Resolve()!.GetType().Name);

        var soldierLink = ComponentOf<DataLinkComponent>(h.Entity("Soldier"));
        Assert.Equal("Units", soldierLink.DatabaseName);
        Assert.Equal("Soldier", soldierLink.RowName);
        Assert.Equal("RtsUnitDataComponent", soldierLink.Resolve()!.GetType().Name);

        var commandLink = ComponentOf<DataLinkComponent>(h.Entity("CommandCenter"));
        Assert.Equal("Buildings", commandLink.DatabaseName);
        Assert.Equal("CommandCenter", commandLink.RowName);
        Assert.Equal("RtsBuildingDataComponent", commandLink.Resolve()!.GetType().Name);

        var crystalLink = ComponentOf<DataLinkComponent>(h.Entity("CrystalNode1"));
        Assert.Equal("Resources", crystalLink.DatabaseName);
        Assert.Equal("CrystalNodeRich", crystalLink.RowName);
        Assert.Equal("RtsResourceNodeDataComponent", crystalLink.Resolve()!.GetType().Name);

        // The duplicated template slot component is gone from the gameplay assembly.
        var gameplayTypes = GameplayAssembly().GetTypes();
        Assert.DoesNotContain(gameplayTypes, t => t.Name == "RtsDataRowSlotComponent");
    }

    // -------------------------------------------------- Health adoption

    [Fact]
    public void BuildingHealthUsesSharedHealthComponentWithClampAndSingleDeathNotification()
    {
        using var h = new RtsHarness();
        var camp = h.Entity("Camp");
        var producer = ScriptOf(camp, "Producer");
        var maxHp = Prop<int>(producer, "MaxHp");

        // The building entity carries the shared HealthComponent (script-driven
        // adoption) initialized from the building row and already at full health.
        var health = ComponentOf<HealthComponent>(camp);
        Assert.Equal(maxHp, (int)health.MaxHealth);
        Assert.Equal(maxHp, (int)health.CurrentHealth);
        Assert.Equal(maxHp, Prop<int>(producer, "Hp"));

        int deaths = 0;
        health.Died += () => deaths++;

        // Damage flows through the component; the int Hp mirror stays in sync
        // for the HUD/selection UI.
        Call(producer, "TakeDamage", 100, null);
        Assert.Equal(maxHp - 100, (int)health.CurrentHealth);
        Assert.Equal(maxHp - 100, Prop<int>(producer, "Hp"));
        Assert.False(Prop<bool>(producer, "IsDestroyed"));

        // Overkill damage clamps to zero; the one-shot death notification runs
        // the template teardown (destroy + victory routing) exactly once.
        Call(producer, "TakeDamage", 999999, null);
        Assert.Equal(0, (int)health.CurrentHealth);
        Assert.True(health.IsDead);
        Assert.Equal(1, deaths);
        Assert.True(Prop<bool>(producer, "IsDestroyed"));

        // Template-local victory rule rode the notification (Camp is the
        // victory target).
        Assert.Equal("Victory", MatchProp(h.Scene, "Phase")!.ToString());

        // The dead component ignores further damage — no repeat notification,
        // no second teardown.
        Call(producer, "TakeDamage", 10, null);
        Assert.Equal(1, deaths);
    }

    // ------------------------------------------------------------------
    // Professional shell (plan doc 35 §8)
    // ------------------------------------------------------------------

    private static object RtsHudScript(GameScene scene) => ScriptInScene(scene, "RtsHud");

    private static GameObject RequireEntity(GameScene scene, string name)
        => RtsUtilFind(scene, name) ?? throw new InvalidOperationException($"Entity '{name}' missing");

    private static float StaticPropF(string typeName, string name)
    {
        var type = ScriptType(typeName)
            ?? throw new InvalidOperationException($"{typeName} missing");
        return Convert.ToSingle(type.GetProperty(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null));
    }

    [Fact]
    public void PauseGatesSimulationAndResumeRestoresExactly()
    {
        using var h = new RtsHarness();
        var scene = h.Scene;
        var hud = RtsHudScript(scene);
        var waves = ScriptInScene(scene, "WaveDirector");
        var canvas = RequireEntity(scene, "HUDCanvas").GetComponent<UICanvasComponent>()!;
        h.Frames(30); // let the skirmish run

        var timerBefore = Prop<float>(waves, "NextWaveTimer");
        Assert.False(Prop<bool>(hud, "IsPaused"));
        Assert.False(canvas.FocusNavigationEnabled);

        // P (Menu action) opens the shell; the simulation scripts freeze.
        h.Tap(Keys.P, holdFrames: 1, afterFrames: 2);
        Assert.True(Prop<bool>(hud, "IsPaused"));
        Assert.Equal("pause", Prop<string>(hud, "ShellScreen"));
        Assert.True(canvas.FocusNavigationEnabled);
        Assert.True(RequireEntity(scene, "PausePanel").GetComponent<PanelComponent>()!.IsActive);
        Assert.Contains("PAUSED", LabelText(scene, "PauseTitle"));

        h.Frames(240);
        Assert.Equal(timerBefore, Prop<float>(waves, "NextWaveTimer"), 5);
        Assert.Equal(150, (int)MatchProp(scene, "Crystals")!);

        // Resume restores exactly: overlay hidden, focus off, sim runs again.
        h.Tap(Keys.P, holdFrames: 1, afterFrames: 2);
        Assert.False(Prop<bool>(hud, "IsPaused"));
        Assert.Equal("none", Prop<string>(hud, "ShellScreen"));
        Assert.False(canvas.FocusNavigationEnabled);
        Assert.False(RequireEntity(scene, "PausePanel").GetComponent<PanelComponent>()!.IsActive);

        h.Frames(60);
        Assert.NotEqual(timerBefore, Prop<float>(waves, "NextWaveTimer"));
    }

    [Fact]
    public void PauseOverlayIsKeyboardNavigableAndResumesViaFocus()
    {
        using var h = new RtsHarness();
        var scene = h.Scene;
        var hud = RtsHudScript(scene);
        var canvas = RequireEntity(scene, "HUDCanvas").GetComponent<UICanvasComponent>()!;

        // Keep the scripted pointer off the shell rect: the mouse-to-focus
        // sync (§3.4) would otherwise grab focus before the key edge.
        h.Input.MousePosition = new Vector2(5f, 5f);

        h.Tap(Keys.P, holdFrames: 1, afterFrames: 2);
        Assert.True(Prop<bool>(hud, "IsPaused"));

        // One Down edge enters focus at the first shell button (draw order:
        // the pause overlay is built before any other runtime HUD button);
        // Enter submits it — Resume — through the engine focus fallbacks.
        h.Tap(Keys.Down, holdFrames: 1, afterFrames: 1);
        var resumeButton = RequireEntity(scene, "PauseResumeButton").GetComponent<ButtonComponent>()!;
        Assert.Equal(resumeButton, canvas.FocusedElement);

        h.Tap(Keys.Enter, holdFrames: 1, afterFrames: 2);
        Assert.False(Prop<bool>(hud, "IsPaused"));
        Assert.False(canvas.FocusNavigationEnabled);
    }

    [Fact]
    public void PauseControlsScreenTextDerivesFromActiveBindings()
    {
        // The persistent rebind facility writes the session profile under the
        // project root; only clean up what this test created.
        var profilePath = Path.Combine(ProjectRoot(), "Config", "InputActionOverrides.yaml");
        var profileExisted = File.Exists(profilePath);
        var originalStopBindings = Input.Current?.ActionMap?.TryGet("Stop", out var stopAction) == true
            ? stopAction.Bindings.Select(b => new InputBinding(b.Device, b.Code, b.Sign, b.Modifiers)).ToArray()
            : Array.Empty<InputBinding>();
        try
        {
            using var h = new RtsHarness();
            var scene = h.Scene;
            var hud = RtsHudScript(scene);

            h.Tap(Keys.P, holdFrames: 1, afterFrames: 2);
            Call(hud, "ShellAction", "controls");
            h.Frames(1);
            var controlsText = LabelText(scene, "PauseControlsText");
            Assert.Contains("Stop:", controlsText);
            Assert.Contains("Pause:", controlsText);

            // Rebinding through the shell capture updates the generated text
            // and persists to the session rebind profile (doc 35 §7).
            Call(hud, "ShellAction", "back");
            Call(hud, "ShellAction", "options");
            Call(hud, "ShellAction", "rebind-stop");
            h.Frames(1);
            Assert.Equal("Stop", Prop<string>(hud, "PendingRebindAction"));

            h.Tap(Keys.Escape, holdFrames: 1, afterFrames: 2); // Esc cancels, does not resume
            Assert.Null(Prop<string?>(hud, "PendingRebindAction"));
            Assert.True(Prop<bool>(hud, "IsPaused"));

            Call(hud, "ShellAction", "rebind-stop");
            h.Tap(Keys.K, holdFrames: 1, afterFrames: 2);
            Assert.Null(Prop<string?>(hud, "PendingRebindAction"));
            Call(hud, "ShellAction", "back");
            Call(hud, "ShellAction", "controls");
            h.Frames(1);
            var rebound = LabelText(scene, "PauseControlsText");
            Assert.Contains("Stop: K", rebound);
            Assert.True(File.Exists(profilePath), "rebind override profile was not persisted");
            Assert.Equal("K", Input.Current!.ActionMap!.TryGet("Stop", out var reboundStop)
                ? reboundStop.Bindings[0].Code : string.Empty);
        }
        finally
        {
            // Restore the authored Stop binding so later tests are unaffected,
            // then remove the profile this test created.
            if (originalStopBindings.Length > 0)
                Input.RebindAction("Stop", originalStopBindings);
            if (!profileExisted && File.Exists(profilePath))
            {
                File.Delete(profilePath);
                var configDir = Path.GetDirectoryName(profilePath);
                if (configDir != null && Directory.Exists(configDir) && !Directory.EnumerateFileSystemEntries(configDir).Any())
                    Directory.Delete(configDir);
            }
        }
    }

    [Fact]
    public void PauseOptionsVolumeButtonsDriveMasterBus()
    {
        using var h = new RtsHarness();
        var scene = h.Scene;
        var hud = RtsHudScript(scene);

        h.Tap(Keys.P, holdFrames: 1, afterFrames: 2);
        Assert.Equal("pause", Prop<string>(hud, "ShellScreen"));

        Call(hud, "ShellAction", "options");
        h.Frames(1);
        Assert.Equal("options", Prop<string>(hud, "ShellScreen"));

        Call(hud, "ShellAction", "master-down");
        Call(hud, "ShellAction", "master-down");
        Assert.Equal(0.8f, StaticPropF("RtsShellSettings", "MasterVolume"), 3);
        Assert.Contains("Master 80%", LabelText(scene, "PauseMasterLabel"));

        var mixer = scene.Systems.GetSystem<AudioSystem>()?.Mixer;
        var master = mixer?.FindBus(AudioMixer.MasterBusName);
        if (master != null)
            Assert.Equal(StaticPropF("RtsShellSettings", "MasterVolume"), master.Gain, 3);

        Call(hud, "ShellAction", "back");
        Call(hud, "ShellAction", "resume");
        h.Frames(2);
        Assert.False(Prop<bool>(hud, "IsPaused"));
    }

    [Fact]
    public void PauseQuitRequiresConfirmationAndStaysInEditorHosts()
    {
        using var h = new RtsHarness();
        var scene = h.Scene;
        var hud = RtsHudScript(scene);

        h.Tap(Keys.P, holdFrames: 1, afterFrames: 2);

        // First press only arms the confirmation (doc 35 §8.5).
        Call(hud, "ShellAction", "quit");
        Assert.Contains("QUIT?", LabelText(scene, "PauseQuitLabel"));
        Assert.True(Prop<bool>(hud, "IsPaused"));

        // The headless test host is not the standalone desktop host, so the
        // second press cannot exit the process — it reports and unpauses.
        Call(hud, "ShellAction", "quit");
        h.Frames(2);
        Assert.False(Prop<bool>(hud, "IsPaused"));
        Assert.Contains("standalone desktop host", LabelText(scene, "PauseQuitLabel"));
    }

    private static Point RtsWorldToCell(Map map, Vector2 world)
        => new((int)MathF.Floor(world.X / map.TileSize), (int)MathF.Floor(world.Y / map.TileSize));
}
