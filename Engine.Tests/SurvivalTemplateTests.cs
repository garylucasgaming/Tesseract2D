using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Managers;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay.Pathfinding;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using GameComponent = Engine.Core.ECS.GameComponent;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Headless end-to-end verification for the Survival template
/// (Templates/Survival, docs/templates/33-survival-template.md). Loads the
/// authored World scene, databases, noise graphs and gameplay assembly and
/// drives them through GameHost.RunFrames with a scripted input source so
/// worldgen, gathering, crafting, tech, stats, building, z-level travel, cave
/// chasing, day/night raids and the HUD are asserted without a graphics device.
/// </summary>
public sealed class SurvivalTemplateTests
{
    private static string ProjectRoot()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var projectRoot = Path.Combine(root, "Templates", "Survival");
        Assert.True(Directory.Exists(projectRoot), $"Template project not found at {projectRoot}");
        return projectRoot;
    }

    private static string GameplayAssemblyPath()
        => Path.Combine(ProjectRoot(), "Source", "Survival.Gameplay", "bin", "Debug", "net8.0", "Survival.Gameplay.dll");

    private static void EnsureGameplayAssemblyBuilt()
    {
        lock (TemplateBuildGate.BuildLock)
        {
            var root = ProjectRoot();
            var dll = GameplayAssemblyPath();
            var scriptsDir = Path.Combine(root, "Content", "Assets", "Scripts");
            var csFiles = Directory.GetFiles(scriptsDir, "*.cs");
            var newestScript = csFiles.Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
            if (File.Exists(dll) && File.GetLastWriteTimeUtc(dll) >= newestScript)
                return;

            var csproj = Path.Combine(root, "Source", "Survival.Gameplay", "Survival.Gameplay.csproj");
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
                var tail = string.Join("\n", output.Split('\n').Select(l => l.TrimEnd())
                    .Where(l => l.Length > 0).TakeLast(15));
                throw new InvalidOperationException(
                    $"Building Survival.Gameplay failed (exit {process.ExitCode}).\n{tail}");
            }
        }
    }

    private static Assembly LoadGameplayAssembly()
    {
        EnsureGameplayAssemblyBuilt();
        var dll = GameplayAssemblyPath();
        Assert.True(File.Exists(dll), $"Gameplay assembly not built at {dll}");
        var existing = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "Survival.Gameplay");
        var assembly = existing ?? Assembly.LoadFrom(dll);
        // Register this gameplay assembly as the project's context so file
        // loads resolve same-named component types against the owning project
        // (see TypeResolver).
        TypeResolver.RegisterContextAssembly(ProjectRoot(), assembly);
        return assembly;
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
        public Vector2 MousePosition { get; set; }
        public bool LeftButtonDown { get; set; }

        public InputSnapshot Snapshot() => new(
            MousePosition,
            leftButtonDown: LeftButtonDown,
            new KeyboardState(Keys.ToArray()),
            gamePadState: GamePad,
            hasFocus: true);
    }

    private sealed class SurvivalHarness : IDisposable
    {
        public string Root { get; }
        public EngineContext Context { get; }
        public GameHost Host { get; }
        public InputScript Input { get; }
        public SessionGlobals Session { get; }
        public DatabaseManager Database { get; }
        public GameScene Scene => Host.Scene!;

        public SurvivalHarness(int initialFrames = 2)
        {
            LoadGameplayAssembly();
            TypeResolver.ClearCache();
            Root = ProjectRoot();
            Context = new EngineContext { CurrentProjectRoot = Root, PlayState = true };
            Context.CurrentProjectManifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(Root));
            Input = new InputScript();
            Session = new SessionGlobals(Context, new ScriptedInputSource(() => Input.Snapshot()));
            Session.SetViewport(new Viewport(0, 0, 1280, 720));
            Host = new GameHost(Context, Session, new NullFrameRenderer());
            Database = new DatabaseManager();
            Database.LoadAllDatabasesFromFolder(Context.DatabasePath);
            Host.LoadScene(Path.Combine(Root, "Content", "Assets", "Scenes", "World.scene"), Database);
            Host.Render();
            if (initialFrames > 0)
                Host.RunFrames(initialFrames, 1f / 60f);
        }

        public void Frames(int count, float dt = 1f / 60f) => Host.RunFrames(count, dt);

        public void ClickWorld(Vector2 displayWorldPoint)
        {
            var cam = Scene.HasActiveCamera ? Scene.ActiveCamera : Session.EditorCamera;
            Input.MousePosition = cam.WorldToScreen(displayWorldPoint, Session.Viewport);
            Input.LeftButtonDown = true;
            Frames(1);
            Input.LeftButtonDown = false;
            Frames(1);
        }

        public void ClickScreen(Vector2 screenPoint)
        {
            Input.MousePosition = screenPoint;
            Input.LeftButtonDown = true;
            Frames(1);
            Input.LeftButtonDown = false;
            Frames(1);
        }

        public void PressFor(int frames, params Keys[] keys)
        {
            foreach (var key in keys) Input.Keys.Add(key);
            Frames(frames);
            foreach (var key in keys) Input.Keys.Remove(key);
            Frames(2);
        }

        public void Dispose() => Host.Shutdown();
    }

    // ------------------------------------------------------------------ helpers

    private static GameComponent? ComponentNamed(GameObject? entity, string typeName)
        => entity?.Components.Values.FirstOrDefault(c => c.GetType().Name == typeName);

    private static GameComponent RequireComponent(GameObject? entity, string typeName)
        => ComponentNamed(entity, typeName) ?? throw new InvalidOperationException(
            $"{typeName} missing on {entity?.Name ?? "null"}");

    private static GameObject RequireEntity(GameScene scene, string name)
        => FindEntity(scene, name) ?? throw new InvalidOperationException($"Entity '{name}' missing");

    private static GameObject? FindEntity(GameScene? scene, string name)
    {
        if (scene?.Entities == null || string.IsNullOrEmpty(name))
            return null;
        var direct = scene.Entities.FindByName(name);
        if (direct != null) return direct;
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null) continue;
            if (entity.Name == name) return entity;
            foreach (var child in entity.GetAllChildren())
                if (child != null && child.Name == name) return child;
        }
        return null;
    }

    private static object Script(GameScene scene, string typeName)
    {
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null) continue;
            var comp = ComponentNamed(entity, typeName);
            if (comp != null) return comp;
        }
        throw new InvalidOperationException($"No {typeName} script found in scene");
    }

    private static object? PropObj(object target, string name)
    {
        var type = target.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null) return prop.GetValue(target);
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{type.Name}.{name} missing");
        return field.GetValue(target);
    }

    private static T Prop<T>(object target, string name) => (T)PropObj(target, name)!;

    private static void SetProp(object target, string name, object? value)
    {
        var type = target.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null && prop.CanWrite)
        {
            prop.SetValue(target, value);
            return;
        }
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{type.Name}.{name} missing");
        field.SetValue(target, value);
    }

    private static object? Call(object target, string method, params object?[] args)
    {
        var candidates = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == method && m.GetParameters().Length == args.Length).ToList();
        if (candidates.Count == 0)
            throw new InvalidOperationException($"{target.GetType().Name}.{method}/{args.Length} missing");
        return candidates[0].Invoke(target, args);
    }

    private static string LabelText(GameScene scene, string name)
        => FindEntity(scene, name)?.GetComponent<LabelComponent>()?.Text ?? string.Empty;

    private static Vector2 CellCenter(Map map, int x, int y)
    {
        var tile = MathF.Max(1f, map.TileSize);
        return map.Origin + new Vector2((x + 0.5f) * tile, (y + 0.5f) * tile);
    }

    private static object WorldGenScript(GameScene scene) => Script(scene, "WorldGen");

    private static object WorldSource(GameScene scene)
        => PropObj(WorldGenScript(scene), "Source") is { } source
            ? source
            : throw new InvalidOperationException("WorldGen.Source is null");

    private static List<Point> SlopeColumns(GameScene scene)
        => Prop<List<Point>>(WorldGenScript(scene), "SlopeColumns");

    private static TileDataComponent? SourceTile(object source, int x, int y, int z)
        => Call(source, "GetTile", x, y, z) as TileDataComponent;

    private static bool SourceWalkable(object source, int x, int y, int z)
        => (bool)Call(source, "IsWalkable", x, y, z)!;

    private static bool SourceSlope(object source, int x, int y, int z)
        => (bool)Call(source, "IsSlope", x, y, z)!;

    private static Vector2 LogicalCenter(GameScene scene, int x, int y)
        => LogicalCenter(WorldSource(scene), x, y);

    private static Vector2 LogicalCenter(object source, int x, int y)
        => (Vector2)Call(source, "CellCenter", x, y)!;

    private static Point? LogicalToCell(GameScene scene, Vector2 logicalPosition)
    {
        var result = Call(WorldSource(scene), "WorldToCell", logicalPosition);
        return result is Point p ? p : null;
    }

    private static void SetEntityLogical(GameScene scene, GameObject entity, int z, Vector2 logicalPosition)
    {
        var zComp = ZComp(entity);
        SetProp(zComp, "Z", z);
        SetProp(zComp, "LogicalPosition", logicalPosition);
        Call(Script(scene, "ZLevelController"), "RefreshView");
    }

    private static GameComponent ZComp(GameObject entity)
        => ComponentNamed(entity, "ZLevelComponent")
           ?? throw new InvalidOperationException($"{entity.Name} missing ZLevelComponent");

    private static int ZValue(GameObject entity) => Prop<int>(ZComp(entity), "Z");

    private static bool ZVisible(GameObject entity) => Prop<bool>(ZComp(entity), "IsVisible");

    private static Vector2 LogicalOf(GameScene scene, GameObject entity)
        => Prop<Vector2>(ZComp(entity), "LogicalPosition");

    private static Point? WorldToCell(Map map, Vector2 world)
    {
        var rel = world - map.Origin;
        var tile = MathF.Max(1f, map.TileSize);
        var x = (int)MathF.Floor(rel.X / tile);
        var y = (int)MathF.Floor(rel.Y / tile);
        if (x < 0 || x >= map.Width || y < 0 || y >= map.Height) return null;
        return new Point(x, y);
    }

    private static bool IsWalkableCell(Map map, int x, int y)
    {
        if (x < 0 || y < 0 || x >= map.Width || y >= map.Height) return false;
        if (map.IsCellColliderSolid(x, y)) return false;
        var tile = map.GetTileData(x, y) as TileDataComponent;
        if (tile == null) return false;
        var tags = tile.Tags ?? new List<string>();
        return !tags.Any(t => t.Equals("water", StringComparison.OrdinalIgnoreCase)
                           || t.Equals("lava", StringComparison.OrdinalIgnoreCase)
                           || t.Equals("wall", StringComparison.OrdinalIgnoreCase));
    }

    private static List<GameObject> FindEntitiesWithComponent(GameScene scene, string componentTypeName)
        => scene.Entities.GetSerializableEntities()
            .Where(e => e != null && !e._isDestroyed && ComponentNamed(e, componentTypeName) != null)
            .ToList();

    private static List<GameObject> ResourceNodes(GameScene scene, int? z = null, string? row = null)
    {
        return FindEntitiesWithComponent(scene, "ResourceNodeComponent")
            .Where(e =>
            {
                var node = ComponentNamed(e, "ResourceNodeComponent")!;
                if (z.HasValue && Prop<int>(node, "Z") != z.Value) return false;
                if (row != null && !string.Equals(Prop<string>(node, "RowName"), row, StringComparison.OrdinalIgnoreCase))
                    return false;
                return true;
            })
            .ToList();
    }

    private static List<GameObject> EnemyEntities(GameScene scene)
        => FindEntitiesWithComponent(scene, "EnemyBrain");

    private static (int X, int Y) FindWalkablePair(GameScene scene, object source, int z, Vector2 nearLogical, int width)
    {
        var cell = LogicalToCell(scene, nearLogical) ?? new Point(32, 24);
        for (var radius = 1; radius < 12; radius++)
        {
            for (var dy = -radius; dy <= radius; dy++)
            {
                for (var dx = -radius; dx <= radius; dx++)
                {
                    var x = cell.X + dx;
                    var y = cell.Y + dy;
                    var ok = true;
                    for (var i = 0; i < width; i++)
                        ok &= SourceWalkable(source, x + i, y, z) && !SourceSlope(source, x + i, y, z);
                    if (ok) return (x, y);
                }
            }
        }
        throw new InvalidOperationException("No walkable placement cells found");
    }

    private static string CaptureWorld(GameScene scene)
    {
        var source = WorldSource(scene);
        var sb = new System.Text.StringBuilder();
        for (var z = 0; z < 8; z++)
        {
            sb.Append('z').Append(z).Append('|');
            for (var y = 0; y < 48; y++)
            {
                for (var x = 0; x < 64; x++)
                {
                    sb.Append(SourceTile(source, x, y, z)?.DisplayName ?? ".");
                    sb.Append(',');
                    sb.Append(Call(source, "GetGridValue", x, y, z));
                    sb.Append(';');
                }
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ tests

    [Fact]
    public void ManifestAndProjectConfigDescribeSurvivalWorld()
    {
        var root = ProjectRoot();
        var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
        Assert.Equal(new[] { "Content/Assets/Scenes/World.scene" }, manifest.RegisteredScenes);
        Assert.Equal("Content/Assets/Scenes/World.scene", manifest.StartupScene);
        Assert.Equal(1280, manifest.Rendering.TargetWidth);
        Assert.Equal(720, manifest.Rendering.TargetHeight);
        Assert.Equal("DesktopGL", manifest.Rendering.GraphicsBackend);
        var config = File.ReadAllText(Path.Combine(root, "ProjectSettings", "ProjectConfig.json"));
        Assert.Contains("Survival", config);
    }

    [Fact]
    public void InputMapExposesSurvivalActionsAndBindings()
    {
        var path = Path.Combine(ProjectRoot(), "Content", "GameplayInput.inputactions");
        var map = GameplayInputActionMapSerializer.Load(path);
        foreach (var action in new[]
                 {
                     "MoveX", "MoveY", "Interact", "Attack", "Inventory", "Crafting", "Craft",
                     "Tech", "Stats", "Build", "Place", "ViewZUp", "ViewZDown", "Cancel"
                 })
        {
            Assert.True(map.TryGet(action, out _), $"Missing input action {action}");
        }

        map.TryGet("MoveX", out var moveX);
        Assert.Contains(moveX.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "A" && b.Sign < 0);
        Assert.Contains(moveX.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "D" && b.Sign > 0);
        map.TryGet("MoveY", out var moveY);
        Assert.Contains(moveY.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "W" && b.Sign < 0);
        map.TryGet("Interact", out var interact);
        Assert.Contains(interact.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "E");
        map.TryGet("Attack", out var attack);
        Assert.Contains(attack.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Z");
        map.TryGet("Crafting", out var crafting);
        Assert.Contains(crafting.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "V");
        map.TryGet("ViewZUp", out var viewUp);
        Assert.Contains(viewUp.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "OemPeriod");
        map.TryGet("ViewZDown", out var viewDown);
        Assert.Contains(viewDown.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "OemComma");

        // doc 35 §6.4: no two actions may share a gamepad binding code — the
        // D-pad/right-stick/right-shoulder conflicts were resolved by
        // reassigning CycleTech -> LeftStick, BuyTech -> DPadLeft and making
        // ViewZ keyboard-only.
        var duplicateGamepadCodes = map.Actions
            .SelectMany(a => a.Bindings.Select(b => (Action: a, Binding: b)))
            .Where(x => x.Binding.Device == InputDevice.Gamepad)
            .GroupBy(x => x.Binding.Code, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(x => x.Action.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .ToList();
        Assert.True(duplicateGamepadCodes.Count == 0,
            "Conflicting gamepad bindings: " +
            string.Join(", ", duplicateGamepadCodes.Select(g => $"{g.Key}: {string.Join("/", g.Select(x => x.Action.Name).Distinct())}")));
    }

    [Fact]
    public void DatabasesHoldTypedTuningRowsAndValidCrossReferences()
    {
        using var h = new SurvivalHarness(0);
        var db = h.Scene.Database;

        var terrain = db.GetDatabaseByName("TerrainTiles")!;
        Assert.Equal("TileDataComponent", terrain.DatabaseType);
        Assert.Equal(12, terrain.ComponentDatabase.Count);
        Assert.All(terrain.ComponentDatabase.Values, r =>
        {
            var tile = Assert.IsType<TileDataComponent>(r);
            Assert.NotEmpty(tile.Tags);
            Assert.True(tile.TileSize > 0);
            Assert.False(tile.IsSlope);
        });
        Assert.True(((TileDataComponent)terrain.GetComponent("Water")!).hasCollider);
        Assert.False(((TileDataComponent)terrain.GetComponent("Grass")!).hasCollider);

        var resources = db.GetDatabaseByName("Resources")!;
        Assert.Equal("ResourceNodeDataComponent", resources.DatabaseType);
        Assert.Equal(8, resources.ComponentDatabase.Count);
        foreach (var required in new[] { "Tree", "StoneOutcrop", "FiberBush", "BerryBush", "CopperVein", "IronVein", "Mushroom", "RichIronVein" })
            Assert.NotNull(resources.GetComponent(required));
        Assert.True(Prop<int>(resources.GetComponent("StoneOutcrop")!, "RequiredToolTier") >= 1);
        Assert.True(Prop<int>(resources.GetComponent("IronVein")!, "RequiredToolTier") >= 3);
        Assert.True(Prop<int>(resources.GetComponent("RichIronVein")!, "YieldCount") >
                    Prop<int>(resources.GetComponent("IronVein")!, "YieldCount"));

        var items = db.GetDatabaseByName("Items")!;
        Assert.Equal("ItemDataComponent", items.DatabaseType);
        Assert.Equal(23, items.ComponentDatabase.Count);
        Assert.Equal("Tool", Prop<string>(items.GetComponent("WoodAxe")!, "Kind"));
        Assert.Equal("Weapon", Prop<string>(items.GetComponent("IronSword")!, "Kind"));
        Assert.Equal("Food", Prop<string>(items.GetComponent("RoastedMushroom")!, "Kind"));
        Assert.Equal(4, Prop<int>(items.GetComponent("IronSword")!, "ToolTier"));

        var recipes = db.GetDatabaseByName("Recipes")!;
        Assert.Equal("RecipeDataComponent", recipes.DatabaseType);
        Assert.Equal(16, recipes.ComponentDatabase.Count);
        Assert.Equal("None", Prop<string>(recipes.GetComponent("WoodPickaxe")!, "Station"));
        Assert.Equal("Workbench", Prop<string>(recipes.GetComponent("StonePickaxe")!, "Station"));
        Assert.Equal("Furnace", Prop<string>(recipes.GetComponent("CopperIngot")!, "Station"));
        Assert.Equal("Campfire", Prop<string>(recipes.GetComponent("RoastedMushroom")!, "Station"));

        var buildings = db.GetDatabaseByName("Buildings")!;
        Assert.Equal("BuildingDataComponent", buildings.DatabaseType);
        Assert.Equal(5, buildings.ComponentDatabase.Count);
        Assert.True(Prop<bool>(buildings.GetComponent("Campfire")!, "ProvidesLight"));
        Assert.Equal("Workbench", Prop<string>(buildings.GetComponent("Workbench")!, "Station"));
        Assert.Equal(2, Prop<int>(buildings.GetComponent("Furnace")!, "FootprintW"));

        var tech = db.GetDatabaseByName("Tech")!;
        Assert.Equal("TechDataComponent", tech.DatabaseType);
        Assert.Equal(8, tech.ComponentDatabase.Count);
        var recipeNames = recipes.ComponentDatabase.Values.Select(r => r.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var buildingNames = buildings.ComponentDatabase.Values.Select(r => r.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var techNames = tech.ComponentDatabase.Values.Select(r => r.DisplayName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in tech.ComponentDatabase.Values)
        {
            var prereqs = Prop<List<string>>(row, "Prerequisites");
            var unlocks = Prop<List<string>>(row, "Unlocks");
            Assert.All(prereqs, p => Assert.Contains(p, techNames));
            Assert.All(unlocks, u => Assert.True(recipeNames.Contains(u) || buildingNames.Contains(u),
                $"Tech {row.DisplayName} unlocks unknown content '{u}'"));
        }
        foreach (var row in recipes.ComponentDatabase.Values.Concat(buildings.ComponentDatabase.Values))
        {
            var required = PropObj(row, "RequiredTech") as string ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(required))
                Assert.Contains(required, techNames);
        }

        var enemies = db.GetDatabaseByName("Enemies")!;
        Assert.Equal("SurvivalEnemyDataComponent", enemies.DatabaseType);
        Assert.Equal(4, enemies.ComponentDatabase.Count);
        foreach (var row in enemies.ComponentDatabase.Values)
            Assert.NotEmpty(Prop<List<string>>(row, "LootItems"));
        Assert.True(Prop<bool>(enemies.GetComponent("Raider")!, "NightRaid"));
        Assert.False(Prop<bool>(enemies.GetComponent("CaveCrawler")!, "NightRaid"));

        var stats = db.GetDatabaseByName("Stats")!;
        Assert.Equal("StatDataComponent", stats.DatabaseType);
        Assert.Equal(4, stats.ComponentDatabase.Count);
        foreach (var stat in new[] { "MaxHealth", "MoveSpeed", "GatherYield", "DamageMult" })
            Assert.NotNull(stats.GetComponent(stat));
    }

    [Fact]
    public void EditedDatabasesRoundTripOnScratchCopies()
    {
        // doc 35 §6.4 inert-feature removal edited Items/Buildings/Tech rows;
        // verify load → save → load round-trips on scratch copies, never the
        // originals.
        var scratchRoot = Directory.Exists(@"D:\Temp\opencode")
            ? Path.Combine(@"D:\Temp\opencode", "survival-db-roundtrip")
            : Path.Combine(Path.GetTempPath(), "survival-db-roundtrip");
        Directory.CreateDirectory(scratchRoot);
        var expectations = new (string File, int Rows)[]
        {
            ("Items.database", 23),
            ("Buildings.database", 5),
            ("Tech.database", 8),
        };

        foreach (var (fileName, expectedRows) in expectations)
        {
            var scratchPath = Path.Combine(scratchRoot, fileName);
            File.Copy(
                Path.Combine(ProjectRoot(), "Content", "Assets", "Databases", fileName),
                scratchPath, overwrite: true);

            var loaded = DatabaseSerializer.LoadDatabase(scratchPath)
                ?? throw new InvalidOperationException($"{fileName} failed to load");
            Assert.Equal(expectedRows, loaded.ComponentDatabase.Count);

            var roundTripped = DatabaseSerializer.LoadDatabaseFromString(
                DatabaseSerializer.SaveDatabaseToString(loaded), sourceName: fileName);
            Assert.NotNull(roundTripped);
            Assert.Equal(expectedRows, roundTripped!.ComponentDatabase.Count);
            var namesBefore = loaded.ComponentDatabase.Values.Select(r => r.DisplayName).OrderBy(n => n).ToList();
            var namesAfter = roundTripped.ComponentDatabase.Values.Select(r => r.DisplayName).OrderBy(n => n).ToList();
            Assert.Equal(namesBefore, namesAfter);
        }
    }

    [Fact]
    public void SceneLoadsFiveStackedDisplayMapsAndNoiseGraphsSample3D()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        Assert.Equal(5, scene.SceneMaps.Count);
        var source = WorldSource(scene);
        for (var d = 0; d < 5; d++)
        {
            var map = scene.SceneMaps[d];
            Assert.Equal($"Display{d}", map.MapName);
            Assert.Equal(64, map.Width);
            Assert.Equal(48, map.Height);
            Assert.Equal(16, map.TileSize);
            Assert.Equal("TerrainTiles", map.TileDatabaseName);
            Assert.NotNull(map.TileDatabase);
            Assert.Same(source, map.TileSource);
            Assert.Equal(7 - d, map.SliceZ);
            Assert.Equal(new Vector2(d * 5f, d * 6f), map.Origin);
            Assert.Equal(4 - d, map.LayerOrder);
            Assert.True(map.IsEnabled);
        }
        Assert.True(scene.SceneMaps[0].Opacity > scene.SceneMaps[4].Opacity);
        Assert.Equal(0, scene.ActiveMapIndex);
        Assert.Equal(7, Prop<int>(Script(scene, "ZLevelController"), "ViewZ"));

        foreach (var key in new[] { "worldgen/terrain3d", "worldgen/ores", "worldgen/shafts" })
        {
            var graph = NoiseGraph.TryLoad(key, h.Context);
            Assert.NotNull(graph);
            Assert.NotNull(NoiseGraph.ValidateRootOutput(graph!, key));
            var sampler = new NoiseGraphSampler(graph!, h.Context);
            var v2 = sampler.Sample01(3.5f, 7.25f);
            var v3a = sampler.Sample01(3.5f, 7.25f, 0.25f);
            var v3b = sampler.Sample01(3.5f, 7.25f, 2.25f);
            Assert.InRange(v2, 0f, 1f);
            Assert.InRange(v3a, 0f, 1f);
            Assert.InRange(v3b, 0f, 1f);
            Assert.NotEqual(v3a, v3b);
        }

        Assert.NotNull(FindEntity(scene, "World"));
        Assert.NotNull(ComponentNamed(FindEntity(scene, "NoiseTerrain"), "NoiseComponent"));
    }

    [Fact]
    public void WorldGenFillsEightNoiseLayersWithSlopeCells()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var source = WorldSource(scene);
        var world = WorldGenScript(scene);
        Assert.True(Prop<bool>(world, "Generated"));
        Assert.Null(SourceTile(source, 0, 0, 8));

        var slopes = SlopeColumns(scene);
        Assert.True(slopes.Count >= 3, $"Expected at least 3 slope columns, got {slopes.Count}");
        foreach (var slope in slopes)
        {
            for (var z = 0; z < 8; z++)
            {
                var tile = SourceTile(source, slope.X, slope.Y, z);
                Assert.NotNull(tile);
                Assert.True(tile!.IsSlope, $"Slope cell ({slope.X},{slope.Y}) z{z} not flagged");
                Assert.Contains("slope", tile.Tags);
                Assert.True(SourceSlope(source, slope.X, slope.Y, z));
                Assert.True(SourceWalkable(source, slope.X, slope.Y, z));
            }
        }

        int CountTiles(int z, string rowName)
        {
            var count = 0;
            for (var y = 0; y < 48; y++)
                for (var x = 0; x < 64; x++)
                    if (SourceTile(source, x, y, z)?.DisplayName == rowName) count++;
            return count;
        }

        // Surface z7: grass + collider water/stone.
        Assert.True(CountTiles(7, "Grass") > 200);
        Assert.True(CountTiles(7, "Water") > 20);
        Assert.True(CountTiles(7, "Stone") > 20);
        // Cavern band z3..6: rock + walkable carved floor with ores somewhere.
        foreach (var z in Enumerable.Range(3, 4))
        {
            Assert.True(CountTiles(z, "CaveRock") > 200, $"CaveRock count low at z{z}");
            Assert.True(CountTiles(z, "CaveFloor") > 50, $"CaveFloor count low at z{z}");
        }
        Assert.Contains(Enumerable.Range(3, 4), z => CountTiles(z, "CopperOre") > 0);
        Assert.Contains(Enumerable.Range(3, 4), z => CountTiles(z, "IronOre") > 0);
        // Magma band z0..2: lava + rock + richest ore.
        Assert.True(Enumerable.Range(0, 3).Sum(z => CountTiles(z, "Lava")) > 20);
        Assert.Contains(Enumerable.Range(0, 3), z => CountTiles(z, "IronOre") > 0);

        // Non-slope cells keep the flag false and the database rows stay pristine.
        var anyNormal = false;
        for (var y = 0; y < 48 && !anyNormal; y++)
            for (var x = 0; x < 64 && !anyNormal; x++)
            {
                var tile = SourceTile(source, x, y, 7);
                if (tile != null && !tile.IsSlope)
                {
                    anyNormal = true;
                    Assert.False(SourceSlope(source, x, y, 7));
                }
            }
        Assert.True(anyNormal);

        // Layered nav crosses from the surface spawn to the deepest layer via slopes.
        var spawn = Prop<Point>(world, "SpawnCell");
        Assert.True(SourceWalkable(source, spawn.X, spawn.Y, 7));
        var player = RequireEntity(scene, "Player");
        Assert.Equal(7, ZValue(player));
        Assert.Equal(LogicalCenter(scene, spawn.X, spawn.Y), LogicalOf(scene, player));

        var nav = Assert.IsType<LayeredNavigationGrid>(Call(source, "GetNavigationGrid"));
        var deepSlope = slopes[0];
        var path = nav.FindPath(new LayeredCell(spawn.X, spawn.Y, 7), new LayeredCell(deepSlope.X, deepSlope.Y, 0));
        Assert.NotNull(path);
        Assert.Equal(7, path![0].Z);
        Assert.Equal(0, path[^1].Z);
        Assert.Contains(path, c => c.Z == 4);

        // Every cell has a nonzero visual slice index (grid value 0 = empty cell,
        // so the old grass slice 0 bug would punch transparent holes in the layer).
        for (var z = 0; z < 8; z++)
            for (var y = 0; y < 48; y++)
                for (var x = 0; x < 64; x++)
                    Assert.True((int)Call(source, "GetGridValue", x, y, z) > 0,
                        $"Cell ({x},{y}) z{z} painted with empty visual index 0");

        // Natural fauna spawned across bands.
        Assert.Contains(EnemyEntities(scene), e => Prop<string>(ComponentNamed(e, "EnemyBrain")!, "RowName") == "CaveCrawler");
        Assert.Contains(EnemyEntities(scene), e => Prop<string>(ComponentNamed(e, "EnemyBrain")!, "RowName") == "DeepStalker");
        Assert.Contains(ResourceNodes(scene), e => ZValue(e) == 7);

        // Only entities on the top/current viewed slice are visible.
        var topNode = ResourceNodes(scene, 7, "Tree").First();
        Assert.True(ZVisible(topNode));
        Assert.False(ZVisible(ResourceNodes(scene, null, "RichIronVein").First()));

        // Runtime-spawned world sprites are authored at one tile size/scale and
        // centered on their logical cell (scene.Spawn Transform defaults are 4x).
        foreach (var spawned in new[] { ResourceNodes(scene).First(), EnemyEntities(scene).First() })
        {
            var transform = spawned.GetComponent<TransformComponent>()!;
            Assert.Equal(Vector2.One, transform.Scale);
            Assert.Equal(new Vector2(16f, 16f), transform.Size);
            Assert.Equal(TransformComponent.TransformOrigin.Center, transform.Origin);
        }
    }

    [Fact]
    public void WorldGenIsDeterministicAndRegenerableFromSeed()
    {
        string first;
        using (var h = new SurvivalHarness(2))
        {
            var world = Script(h.Scene, "WorldGen");
            first = CaptureWorld(h.Scene);
            Assert.True((bool)Call(world, "Generate", 1337)!);
            Assert.Equal(first, CaptureWorld(h.Scene));
            var originalNodes = ResourceNodes(h.Scene).Count;
            Assert.True(originalNodes > 20);
            Assert.Equal(originalNodes, ResourceNodes(h.Scene).Count);

            Assert.True((bool)Call(world, "Generate", 4242)!);
            var other = CaptureWorld(h.Scene);
            Assert.NotEqual(first, other);

            Assert.True((bool)Call(world, "Generate", 1337)!);
            Assert.Equal(first, CaptureWorld(h.Scene));
            Assert.Equal(originalNodes, ResourceNodes(h.Scene).Count);
        }

        using (var h2 = new SurvivalHarness(2))
        {
            Assert.Equal(first, CaptureWorld(h2.Scene));
        }
    }

    [Fact]
    public void ResourceNodesSpawnPerZWithDepletionAndRespawn()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var inv = Script(scene, "InventoryController");
        var harvester = Script(scene, "Harvester");
        var stats = Script(scene, "StatsController");

        Assert.NotEmpty(ResourceNodes(scene, 7, "Tree"));
        Assert.NotEmpty(ResourceNodes(scene, 7, "StoneOutcrop"));
        Assert.NotEmpty(ResourceNodes(scene, 7, "FiberBush"));
        Assert.NotEmpty(ResourceNodes(scene, 7, "BerryBush"));
        Assert.NotEmpty(ResourceNodes(scene, null, "Mushroom"));
        Assert.NotEmpty(ResourceNodes(scene, null, "CopperVein"));
        Assert.NotEmpty(ResourceNodes(scene, null, "RichIronVein"));

        var tree = ResourceNodes(scene, 7, "Tree").First();
        var treeComp = ComponentNamed(tree, "ResourceNodeComponent")!;
        Assert.True(Prop<int>(inv, "DistinctItemCount") >= 1);
        // Player starts with a WoodAxe only (no wood yet).
        Assert.Equal(1, (int)Call(inv, "Count", "WoodAxe")!);
        Assert.Equal(0, (int)Call(inv, "Count", "Wood")!);

        var success = 0;
        for (var i = 0; i < 20 && !Prop<bool>(treeComp, "IsDepleted"); i++)
        {
            if ((bool)Call(harvester, "TryGather", tree)!) success++;
        }
        Assert.True(success >= 1);
        Assert.True(Prop<bool>(treeComp, "IsDepleted"));
        Assert.True((int)Call(inv, "Count", "Wood")! >= 2);
        Assert.True(Prop<int>(stats, "Xp") >= 0);
        Assert.True(Prop<float>(stats, "Health") > 0);

        // Fast-forward the respawn timer and run frames.
        SetProp(treeComp, "RespawnRemaining", 0.03f);
        h.Frames(4);
        Assert.False(Prop<bool>(treeComp, "IsDepleted"));
        Assert.True(Prop<float>(treeComp, "CurrentHp") > 0);
    }

    [Fact]
    public void GatheringEnforcesToolTierAndTierImprovesYield()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var inv = Script(scene, "InventoryController");
        var harvester = Script(scene, "Harvester");

        // Stone outcrop needs a pickaxe; the starting WoodAxe is not enough.
        var stone = ResourceNodes(scene, 7, "StoneOutcrop").First();
        Assert.False((bool)Call(harvester, "TryGather", stone)!);
        Assert.Contains("Pickaxe", Prop<string>(harvester, "LastGatherMessage"));
        var stoneComp = ComponentNamed(stone, "ResourceNodeComponent")!;
        Assert.Equal(Prop<float>(stoneComp, "MaxHp"), Prop<float>(stoneComp, "CurrentHp"));

        // WoodPickaxe satisfies tier 1; depletes and yields Stone.
        Assert.True((bool)Call(inv, "AddItem", "WoodPickaxe", 1)!);
        for (var i = 0; i < 20 && !Prop<bool>(stoneComp, "IsDepleted"); i++)
            Call(harvester, "TryGather", stone);
        Assert.True(Prop<bool>(stoneComp, "IsDepleted"));
        Assert.True((int)Call(inv, "Count", "Stone")! >= 2);

        // Cavern copper requires tier 2: WoodPickaxe fails, StonePickaxe succeeds.
        var copper = ResourceNodes(scene, null, "CopperVein").First();
        Assert.False((bool)Call(harvester, "TryGather", copper)!);
        Assert.True((bool)Call(inv, "AddItem", "StonePickaxe", 1)!);
        Assert.True((bool)Call(harvester, "TryGather", copper)!);
        var copperComp = ComponentNamed(copper, "ResourceNodeComponent")!;
        for (var i = 0; i < 20 && !Prop<bool>(copperComp, "IsDepleted"); i++)
            Call(harvester, "TryGather", copper);
        Assert.True((int)Call(inv, "Count", "CopperOre")! >= 2);

        // Iron vein needs tier 3: copper pickaxe unlocks it.
        var iron = ResourceNodes(scene, null, "IronVein").First();
        Assert.False((bool)Call(harvester, "TryGather", iron)!);
        Assert.True((bool)Call(inv, "AddItem", "CopperPickaxe", 1)!);
        Assert.True((bool)Call(harvester, "TryGather", iron)!);

        // Better tier increases per-swing damage and deplete yield.
        var tree1 = ResourceNodes(scene, 7, "Tree").First();
        var tree1Comp = ComponentNamed(tree1, "ResourceNodeComponent")!;
        (float, int) DepleteTree(GameObject node)
        {
            var before = Prop<float>(ComponentNamed(node, "ResourceNodeComponent")!, "CurrentHp");
            var hits = 0;
            while (!Prop<bool>(ComponentNamed(node, "ResourceNodeComponent")!, "IsDepleted") && hits < 20)
            {
                Call(harvester, "TryGather", node);
                hits++;
            }
            return (before, hits);
        }
        var woodBefore = (int)Call(inv, "Count", "Wood")!;
        var tree2 = ResourceNodes(scene, 7, "Tree").Skip(1).First();
        _ = DepleteTree(tree2);
        var lowYield = (int)Call(inv, "Count", "Wood")! - woodBefore;
        Assert.True(lowYield >= 2);
        Assert.True((bool)Call(inv, "AddItem", "IronAxe", 1)!);
        var woodBefore2 = (int)Call(inv, "Count", "Wood")!;
        var tree3 = ResourceNodes(scene, 7, "Tree").Skip(2).First();
        _ = DepleteTree(tree3);
        var highYield = (int)Call(inv, "Count", "Wood")! - woodBefore2;
        Assert.True(highYield > lowYield, $"Expected tier bonus yield {highYield} > {lowYield}");
        Assert.True(Prop<float>(tree1Comp, "CurrentHp") <= Prop<float>(tree1Comp, "MaxHp"));
    }

    [Fact]
    public void CraftingRoundTripRequiresStationAndTech()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var inv = Script(scene, "InventoryController");
        var stats = Script(scene, "StatsController");
        var tech = Script(scene, "TechController");
        var crafter = Script(scene, "Crafter");
        var builder = Script(scene, "BuildPlacer");

        Assert.True((bool)Call(inv, "AddItem", "Wood", 10)!);
        var xpBefore = Prop<int>(stats, "Xp");
        SetProp(crafter, "SelectedRecipe", "WoodPickaxe");
        Assert.True((bool)Call(crafter, "Craft", "WoodPickaxe")!);
        Assert.True(Prop<bool>(crafter, "IsCrafting"));
        h.Frames(50);
        Assert.False(Prop<bool>(crafter, "IsCrafting"));
        Assert.Equal(1, (int)Call(inv, "Count", "WoodPickaxe")!);
        Assert.Equal(7, (int)Call(inv, "Count", "Wood")!);
        Assert.True(Prop<int>(stats, "Xp") > xpBefore);

        // StonePickaxe needs both StoneTools tech and a nearby Workbench.
        Assert.False((bool)Call(crafter, "Craft", "StonePickaxe")!);
        Call(tech, "AddTechPoints", 2);
        Assert.True((bool)Call(tech, "Purchase", "StoneTools")!);
        Assert.True((bool)Call(tech, "IsRecipeUnlocked", "StonePickaxe")!);
        Assert.True((bool)Call(inv, "AddItem", "Stone", 10)!);
        Assert.True((bool)Call(inv, "AddItem", "Wood", 10)!);
        Assert.False((bool)Call(crafter, "Craft", "StonePickaxe")!);
        Assert.Contains("Workbench", Prop<string>(crafter, "LastMessage"));

        // Place a Workbench next to the player, then crafting succeeds end-to-end.
        var source = WorldSource(scene);
        var playerLogical = LogicalOf(scene, RequireEntity(scene, "Player"));
        var (wx, wy) = FindWalkablePair(scene, source, 7, playerLogical, 2);
        Assert.True((bool)Call(builder, "TryPlace", "Workbench", LogicalCenter(scene, wx, wy), 7)!);
        Assert.True((bool)Call(builder, "HasStationNearPlayer", "Workbench", 96f)!);
        var stonesBefore = (int)Call(inv, "Count", "Stone")!;
        Assert.True((bool)Call(crafter, "Craft", "StonePickaxe")!);
        h.Frames(70);
        Assert.Equal(1, (int)Call(inv, "Count", "StonePickaxe")!);
        Assert.Equal(stonesBefore - 3, (int)Call(inv, "Count", "Stone")!);

        // Furnace recipe is tech- and station-gated too.
        Assert.False((bool)Call(crafter, "Craft", "CopperIngot")!);
        Assert.Contains("CopperWorking", Prop<string>(crafter, "LastMessage"));
    }

    [Fact]
    public void TechPurchaseEnforcesPointsAndPrerequisites()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var stats = Script(scene, "StatsController");
        var tech = Script(scene, "TechController");
        var builder = Script(scene, "BuildPlacer");

        Assert.Equal(0, Prop<int>(tech, "TechPoints"));
        Assert.False((bool)Call(tech, "Purchase", "BasicConstruction")!);
        Assert.Equal(0, Prop<int>(stats, "StatPoints"));

        // A level-up grants +1 tech point and +2 stat points.
        Call(stats, "AddXp", Prop<int>(stats, "XpToNext"));
        Assert.Equal(2, Prop<int>(stats, "Level"));
        Assert.Equal(1, Prop<int>(tech, "TechPoints"));
        Assert.Equal(2, Prop<int>(stats, "StatPoints"));
        Assert.True((bool)Call(tech, "Purchase", "BasicConstruction")!);
        Assert.Equal(0, Prop<int>(tech, "TechPoints"));
        Assert.True((bool)Call(tech, "IsBuildingUnlocked", "Wall")!);
        Assert.True((bool)Call(tech, "IsBuildingUnlocked", "Campfire")!);
        Assert.False((bool)Call(tech, "IsBuildingUnlocked", "Furnace")!);

        // Prerequisites are enforced independently of points.
        Call(tech, "AddTechPoints", 10);
        Assert.False((bool)Call(tech, "Purchase", "CopperWorking")!);
        Assert.Contains("StoneTools", Prop<string>(tech, "LastMessage"));
        Assert.False((bool)Call(tech, "Purchase", "IronWorking")!);
        Assert.Contains("CopperWorking", Prop<string>(tech, "LastMessage"));
        Assert.True((bool)Call(tech, "Purchase", "StoneTools")!);
        Assert.True((bool)Call(tech, "IsRecipeUnlocked", "StoneAxe")!);
        Assert.False((bool)Call(tech, "IsRecipeUnlocked", "CopperAxe")!);
        Assert.True((bool)Call(tech, "Purchase", "CopperWorking")!);
        Assert.True((bool)Call(tech, "IsRecipeUnlocked", "CopperAxe")!);
        Assert.True((bool)Call(tech, "Purchase", "IronWorking")!);
        Assert.True((bool)Call(tech, "IsRecipeUnlocked", "IronSword")!);
        Assert.True((bool)Call(tech, "Purchase", "Smithing")!);
        Assert.True((bool)Call(tech, "IsBuildingUnlocked", "Furnace")!);
        Assert.Equal(10 - 1 - 2 - 3 - 2, Prop<int>(tech, "TechPoints"));
        Assert.True((bool)builder.GetType().GetProperty("SelectedBuilding")!.CanWrite);
    }

    [Fact]
    public void LevelingGrantsPointsAndStatsAllocateWithCap()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var stats = Script(scene, "StatsController");
        var hud = Script(scene, "SurvivalHud");

        Assert.Equal(1, Prop<int>(stats, "Level"));
        Assert.Equal(0, Prop<int>(stats, "Xp"));
        Assert.Equal(20, Prop<int>(stats, "XpToNext"));
        Assert.Equal(100, Prop<int>(stats, "MaxHealth"));
        Assert.Equal(120f, Prop<float>(stats, "MoveSpeed"), 3);
        Assert.Equal(1f, Prop<float>(stats, "GatherYield"), 3);
        Assert.Equal(1f, Prop<float>(stats, "DamageMult"), 3);

        Call(stats, "AddXp", 20);
        Assert.Equal(2, Prop<int>(stats, "Level"));
        Assert.Equal(2, Prop<int>(stats, "StatPoints"));
        Assert.Equal(1, Prop<int>(stats, "TechPoints"));
        Assert.Equal(35, Prop<int>(stats, "XpToNext"));
        Call(stats, "AddXp", 35);
        Assert.Equal(3, Prop<int>(stats, "Level"));
        Assert.Equal(4, Prop<int>(stats, "StatPoints"));
        Assert.Equal(2, Prop<int>(stats, "TechPoints"));

        Assert.True((bool)Call(stats, "SpendStat", "MaxHealth")!);
        Assert.True((bool)Call(stats, "SpendStat", "MoveSpeed")!);
        Assert.True((bool)Call(stats, "SpendStat", "GatherYield")!);
        Assert.True((bool)Call(stats, "SpendStat", "DamageMult")!);
        Assert.Equal(110, Prop<int>(stats, "MaxHealth"));
        Assert.Equal(125f, Prop<float>(stats, "MoveSpeed"), 3);
        Assert.Equal(1.1f, Prop<float>(stats, "GatherYield"), 3);
        Assert.Equal(1.1f, Prop<float>(stats, "DamageMult"), 3);
        Assert.Equal(0, Prop<int>(stats, "StatPoints"));
        Assert.False((bool)Call(stats, "SpendStat", "MaxHealth")!);

        h.Frames(2);
        Call(hud, "SetPanelOpen", "stats", true);
        h.Frames(2);
        Assert.Contains("Lv 3", LabelText(scene, "HpLabel"));
        Assert.Contains("Stat Points: 0", LabelText(scene, "PointsLabel"));
        Assert.Contains("MaxHealth", LabelText(scene, "StatsLabel"));

        // Cap enforcement: accumulate enough points across levels and spend to the cap.
        for (var i = 0; i < 20; i++)
            Call(stats, "AddXp", Prop<int>(stats, "XpToNext"));
        var spent = 0;
        while ((bool)Call(stats, "SpendStat", "MaxHealth")!)
            spent++;
        Assert.True(spent >= 1);
        Assert.Equal(20, (int)Call(stats, "AllocatedPoints", "MaxHealth")!);
    }

    [Fact]
    public void MoveSpeedPurchaseAffectsEffectiveMovement()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var stats = Script(scene, "StatsController");
        var clickMove = Script(scene, "ClickMoveController");
        var player = RequireEntity(scene, "Player");
        var source = WorldSource(scene);
        var spawnCell = Prop<Point>(Script(scene, "WorldGen"), "SpawnCell");

        // Longest straight walkable run (any of the four directions) from the
        // spawn cell on the surface; long enough that one second of movement
        // never reaches the destination.
        (Point Cell, int Length) bestRun = default;
        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            var length = 0;
            while (true)
            {
                var x = spawnCell.X + dx * (length + 1);
                var y = spawnCell.Y + dy * (length + 1);
                if (x < 0 || x >= 64 || y < 0 || y >= 48) break;
                if (!SourceWalkable(source, x, y, 7) || SourceSlope(source, x, y, 7)) break;
                length++;
            }
            if (length > bestRun.Length)
                bestRun = (new Point(spawnCell.X + dx * length, spawnCell.Y + dy * length), length);
        }
        Assert.True(bestRun.Length * 16 >= 140,
            $"need a >=140px straight run from spawn, got {bestRun.Length} cells");
        var start = LogicalCenter(source, spawnCell.X, spawnCell.Y);

        // Baseline: exactly one second at base speed (Stats MoveSpeed = 120).
        SetEntityLogical(scene, player, 7, start);
        Assert.True((bool)Call(clickMove, "MoveToCell", bestRun.Cell.X, bestRun.Cell.Y, 7)!);
        h.Frames(60);
        var baseDistance = Vector2.Distance(start, LogicalOf(scene, player));

        // Level up and spend two stat points on MoveSpeed: 120 + 2*5 = 130.
        Call(stats, "AddXp", Prop<int>(stats, "XpToNext"));
        Assert.True((bool)Call(stats, "SpendStat", "MoveSpeed")!);
        Assert.True((bool)Call(stats, "SpendStat", "MoveSpeed")!);
        Assert.Equal(130f, Prop<float>(stats, "MoveSpeed"), 3);

        SetEntityLogical(scene, player, 7, start);
        Assert.True((bool)Call(clickMove, "MoveToCell", bestRun.Cell.X, bestRun.Cell.Y, 7)!);
        h.Frames(60);
        var boostedDistance = Vector2.Distance(start, LogicalOf(scene, player));

        Assert.True(baseDistance > 100f, $"expected ~120px in 1s at base speed, got {baseDistance}");
        Assert.True(boostedDistance - baseDistance >= 8f,
            $"+10 MoveSpeed should add ~10px over 1s (base {baseDistance:0.##}, boosted {boostedDistance:0.##})");
    }

    [Fact]
    public void DeathRespawnsAtSpawnWithHalfXpPenalty()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var stats = Script(scene, "StatsController");
        var clickMove = Script(scene, "ClickMoveController");
        var player = RequireEntity(scene, "Player");
        var source = WorldSource(scene);
        var spawnCell = Prop<Point>(Script(scene, "WorldGen"), "SpawnCell");

        Call(stats, "AddXp", 30); // level 2 with 10 XP banked toward a 35 threshold
        Assert.Equal(2, Prop<int>(stats, "Level"));
        Assert.Equal(10, Prop<int>(stats, "Xp"));
        var spawnLogical = LogicalCenter(source, spawnCell.X, spawnCell.Y);

        // Walk somewhere away from spawn, then die mid-journey.
        Point away = default;
        foreach (var (dx, dy) in new[] { (1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (-1, -1) })
        {
            var x = spawnCell.X + dx;
            var y = spawnCell.Y + dy;
            if (SourceWalkable(source, x, y, 7) && !SourceSlope(source, x, y, 7))
            {
                away = new Point(x, y);
                break;
            }
        }
        Assert.NotEqual(default, away);
        SetEntityLogical(scene, player, 7, LogicalCenter(source, away.X, away.Y));
        Assert.True((bool)Call(clickMove, "MoveToCell", spawnCell.X, spawnCell.Y, 7)!);
        Call(stats, "TakeDamage", 999);

        Assert.Equal(Prop<int>(stats, "MaxHealth"), (int)Prop<float>(stats, "Health"));
        Assert.Equal(5, Prop<int>(stats, "Xp")); // half of the 10 banked XP
        Assert.Equal(2, Prop<int>(stats, "Level"));
        Assert.Equal(1, Prop<int>(stats, "Deaths"));
        Assert.Equal(7, ZValue(player));
        var respawn = LogicalOf(scene, player);
        Assert.True(Vector2.Distance(respawn, spawnLogical) < 1f,
            $"respawned at {respawn}, expected spawn {spawnLogical}");
        Assert.False(Prop<bool>(clickMove, "Moving")); // move order cancelled
    }

    [Fact]
    public void BuildingPlacementPaintsCollidersConsumesCostAndProvidesStations()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var inv = Script(scene, "InventoryController");
        var tech = Script(scene, "TechController");
        var builder = Script(scene, "BuildPlacer");
        Call(tech, "AddTechPoints", 3);
        Assert.True((bool)Call(tech, "Purchase", "BasicConstruction")!);
        Assert.True((bool)Call(inv, "AddItem", "Wood", 40)!);

        var map = scene.SceneMaps[0];
        var source = WorldSource(scene);
        var playerLogical = LogicalOf(scene, RequireEntity(scene, "Player"));
        var cell = LogicalToCell(scene, playerLogical)!.Value;
        // Find a walkable wall target adjacent to the player (not the player cell itself).
        Point wallCell = default;
        var found = false;
        for (var dy = -2; dy <= 2 && !found; dy++)
            for (var dx = -2; dx <= 2 && !found; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                var x = cell.X + dx;
                var y = cell.Y + dy;
                if (SourceWalkable(source, x, y, 7) && !SourceSlope(source, x, y, 7))
                {
                    wallCell = new Point(x, y);
                    found = true;
                }
            }
        Assert.True(found);
        var worldPos = LogicalCenter(scene, wallCell.X, wallCell.Y);
        var oldVersion = map.Version;
        var woodBefore = (int)Call(inv, "Count", "Wood")!;
        Assert.True((bool)Call(builder, "TryPlace", "Wall", worldPos, 7)!);
        Assert.Equal(woodBefore - 2, (int)Call(inv, "Count", "Wood")!);
        Assert.True(map.IsCellColliderSolid(wallCell.X, wallCell.Y));
        Assert.True(map.Version > oldVersion);
        Assert.Contains("wall", ((TileDataComponent)map.GetTileData(wallCell.X, wallCell.Y)!).Tags);
        Assert.Equal(1, Prop<int>(builder, "PlacedBuildingCount"));
        Assert.NotNull(FindEntity(scene, $"Building_Wall_7_{wallCell.X}_{wallCell.Y}"));
        Assert.False((bool)Call(builder, "TryPlace", "Wall", worldPos, 7)!);

        // Campfire provides light and a nearby station.
        var (cx, cy) = FindWalkablePair(scene, source, 7, playerLogical, 1);
        var campPos = LogicalCenter(scene, cx, cy);
        Assert.True((bool)Call(builder, "TryPlace", "Campfire", campPos, 7)!);
        var campfire = FindEntity(scene, $"Building_Campfire_7_{cx}_{cy}");
        Assert.NotNull(campfire);
        Assert.NotNull(campfire!.GetComponent<PointLight2D>());
        Assert.True((bool)Call(builder, "HasStationNearPlayer", "Campfire", 96f)!);

        // Locked buildings are rejected before any cost is consumed.
        var woodBeforeLocked = (int)Call(inv, "Count", "Wood")!;
        Assert.False((bool)Call(builder, "TryPlace", "Furnace", campPos, 7)!);
        Assert.Equal(woodBeforeLocked, (int)Call(inv, "Count", "Wood")!);
    }

    [Fact]
    public void HudClosedPanelsSkipSceneScansAndPanelRefresh()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var hud = Script(scene, "SurvivalHud");

        // First frames cache the seven controller references once.
        h.Frames(60);
        var scansAfterWarmup = Prop<int>(hud, "ControllerScans");
        Assert.True(scansAfterWarmup > 0 && scansAfterWarmup <= 14,
            $"expected a single cache-fill scan burst, got {scansAfterWarmup}");
        Assert.Equal(0, Prop<int>(hud, "PanelRefreshCount"));

        // Two more seconds with every panel closed: no further scans, no
        // closed-panel content refreshes, and the always-on labels still tick.
        h.Frames(120);
        Assert.Equal(scansAfterWarmup, Prop<int>(hud, "ControllerScans"));
        Assert.Equal(0, Prop<int>(hud, "PanelRefreshCount"));
        Assert.Contains("HP", LabelText(scene, "HpLabel"));
        // Authored placeholder text stays; no live panel content is written
        // while the panels are closed.
        Assert.DoesNotContain("unlocks:", LabelText(scene, "TechLabel"));
        Assert.DoesNotContain("Selected:", LabelText(scene, "StatsLabel"));

        // Opening the inventory panel builds and refreshes its content.
        Call(hud, "SetPanelOpen", "inventory", true);
        h.Frames(3);
        Assert.True((bool)Call(hud, "IsPanelOpen", "inventory")!);
        Assert.True(Prop<int>(hud, "PanelRefreshCount") >= 1);
        Assert.Contains("Inventory:", LabelText(scene, "InventoryItemsLabel"));
        Assert.NotEqual(string.Empty, LabelText(scene, "RecipeButton0"));
    }

    [Fact]
    public void PauseStopsWorldScriptsAndResumeRestoresExactly()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var hud = Script(scene, "SurvivalHud");
        var cycle = Script(scene, "DayNightCycle");
        var zc = Script(scene, "ZLevelController");
        var canvas = RequireEntity(scene, "HUDCanvas").GetComponent<UICanvasComponent>()!;
        h.Frames(120); // let the world run

        var todBefore = Prop<float>(cycle, "TimeOfDay");
        var dayBefore = Prop<int>(cycle, "DayNumber");
        Assert.False(Prop<bool>(hud, "IsPaused"));
        Assert.False(canvas.FocusNavigationEnabled);

        // Escape (Menu action) opens the pause overlay through the scene
        // runtime flag; the shell screen shows and focus navigation activates.
        h.PressFor(1, Keys.Escape);
        h.Frames(2);
        Assert.True(Prop<bool>(hud, "IsPaused"));
        Assert.Equal("pause", Prop<string>(hud, "ShellScreen"));
        Assert.True(canvas.FocusNavigationEnabled);
        Assert.True(RequireEntity(scene, "PausePanel").GetComponent<PanelComponent>()!.IsActive);
        Assert.Contains("PAUSED", LabelText(scene, "PauseTitle"));

        // Every world-simulation script freezes: the day/night clock does not
        // advance one bit while the overlay owns gameplay. (Snapshot taken
        // after the pause took hold; the transition frame itself may tick.)
        var todFrozen = Prop<float>(cycle, "TimeOfDay");
        var dayFrozen = Prop<int>(cycle, "DayNumber");
        h.Frames(240);
        Assert.Equal(todFrozen, Prop<float>(cycle, "TimeOfDay"), 5);
        Assert.Equal(dayFrozen, Prop<int>(cycle, "DayNumber"));

        // Resume restores exactly: overlay hidden, focus navigation disabled
        // and gameplay actions enabled again (view-z stepping works).
        h.PressFor(1, Keys.Escape);
        h.Frames(2);
        Assert.False(Prop<bool>(hud, "IsPaused"));
        Assert.Equal("none", Prop<string>(hud, "ShellScreen"));
        Assert.False(canvas.FocusNavigationEnabled);
        Assert.False(RequireEntity(scene, "PausePanel").GetComponent<PanelComponent>()!.IsActive);

        var viewZBefore = Prop<int>(zc, "ViewZ");
        h.PressFor(1, Keys.OemComma);
        h.Frames(2);
        Assert.Equal(viewZBefore - 1, Prop<int>(zc, "ViewZ"));

        h.Frames(120);
        Assert.NotEqual(todBefore, Prop<float>(cycle, "TimeOfDay"));
    }

    [Fact]
    public void PauseOverlayIsKeyboardNavigableAndResumesViaFocus()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var hud = Script(scene, "SurvivalHud");
        var canvas = RequireEntity(scene, "HUDCanvas").GetComponent<UICanvasComponent>()!;

        h.PressFor(1, Keys.Escape);
        h.Frames(2);
        Assert.True(Prop<bool>(hud, "IsPaused"));

        // One Down edge enters focus at the first shell button (draw order:
        // the pause overlay is built before any other runtime HUD button);
        // Enter submits it — Resume — through the engine focus fallbacks.
        h.PressFor(1, Keys.Down);
        h.Frames(1);
        var resumeButton = RequireEntity(scene, "PauseResumeButton").GetComponent<ButtonComponent>()!;
        Assert.Equal(resumeButton, canvas.FocusedElement);

        h.PressFor(1, Keys.Enter);
        h.Frames(2);
        Assert.False(Prop<bool>(hud, "IsPaused"));
        Assert.False(canvas.FocusNavigationEnabled);

        // Quit requires explicit confirmation (doc 35 §8.5). In this test host
        // (not the standalone desktop host) the confirmed press only unpauses
        // with an explanatory message; the editor owns the play session.
        h.PressFor(1, Keys.Escape);
        h.Frames(2);
        Assert.True(Prop<bool>(hud, "IsPaused"));
        Call(hud, "ShellMenuAction", "quit");
        Assert.Contains("QUIT?", LabelText(scene, "PauseQuitLabel"));
        Call(hud, "ShellMenuAction", "quit");
        Assert.Contains("standalone desktop host", LabelText(scene, "PauseQuitLabel"));
        Assert.False(Prop<bool>(hud, "IsPaused"));
    }

    [Fact]
    public void PauseControlsScreenTextDerivesFromActiveBindings()
    {
        // The persistent rebind facility writes the session profile under the
        // project root; only clean up what this test created.
        var profilePath = Path.Combine(ProjectRoot(), "Config", "InputActionOverrides.yaml");
        var profileExisted = File.Exists(profilePath);
        try
        {
            using var h = new SurvivalHarness(2);
            var scene = h.Scene;
            var hud = Script(scene, "SurvivalHud");

            // The authored HUD hint line is binding-derived too, not static.
            Assert.Contains("Move:", LabelText(scene, "ControlsLabel"));
            Assert.Contains("Interact:", LabelText(scene, "ControlsLabel"));

            h.PressFor(1, Keys.Escape);
            h.Frames(2);
            Call(hud, "ShellMenuAction", "controls");
            h.Frames(2);
            var controlsText = LabelText(scene, "PauseControlsText");
            Assert.Contains("Interact: E", controlsText);
            Assert.Contains("Pad: Gamepad A", controlsText);
            Assert.Contains("Menu / pause:", controlsText);

            // Rebinding through the shell capture updates the generated text
            // and persists to the session rebind profile (doc 35 §7).
            Call(hud, "ShellMenuAction", "rebind-interact");
            h.Frames(1);
            Assert.Equal("Interact", Prop<string>(hud, "PendingRebindAction"));

            h.PressFor(1, Keys.Escape);
            h.Frames(2);
            Assert.Null(PropObj(hud, "PendingRebindAction")); // Esc cancels, does not resume
            Assert.True(Prop<bool>(hud, "IsPaused"));

            Call(hud, "ShellMenuAction", "rebind-interact");
            h.PressFor(1, Keys.K);
            h.Frames(2);
            Assert.Null(PropObj(hud, "PendingRebindAction"));
            var rebound = LabelText(scene, "PauseControlsText");
            Assert.Contains("Interact: K", rebound);
            Assert.DoesNotContain("Interact: E", rebound);
            Assert.True(File.Exists(profilePath), "rebind override profile was not persisted");
            Assert.Equal("K", Input.Current!.ActionMap!.TryGet("Interact", out var interact)
                ? interact.Bindings[0].Code : string.Empty);

            // The rebound action actually fires: press K while paused? No —
            // the pause context disables it; assert on the live map instead.
            Call(hud, "ShellMenuAction", "resume");
            h.Frames(2);
            Assert.False(Prop<bool>(hud, "IsPaused"));
        }
        finally
        {
            if(!profileExisted && File.Exists(profilePath))
            {
                File.Delete(profilePath);
                var configDir = Path.GetDirectoryName(profilePath);
                if(configDir != null && Directory.Exists(configDir) && !Directory.EnumerateFileSystemEntries(configDir).Any())
                    Directory.Delete(configDir);
            }
        }
    }

    [Fact]
    public void PauseOptionsVolumeButtonsDriveVoices()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var hud = Script(scene, "SurvivalHud");
        var music = RequireEntity(scene, "MusicWorld").GetComponent<AudioComponent>()!;
        var sfx = RequireEntity(scene, "SfxChop").GetComponent<AudioComponent>()!;
        // Shell settings are process-static: reset to the authored defaults so
        // this test is independent of ordering.
        var settingsType = hud.GetType().Assembly.GetType("SurvivalShellSettings")!;
        foreach(var name in new[] { "SetMasterVolume", "SetMusicVolume", "SetSfxVolume" })
            settingsType.GetMethod(name)!.Invoke(null, new object[] { 1f });
        // Authored mix baselines are preserved: settings scale, not overwrite.
        var musicBase = music.Volume;
        var sfxBase = sfx.Volume;
        Assert.Equal(0.13f, musicBase, 3);
        Assert.Equal(0.5f, sfxBase, 3);

        h.PressFor(1, Keys.Escape);
        h.Frames(2);
        Assert.Equal("pause", Prop<string>(hud, "ShellScreen"));
        Assert.Equal(musicBase, music.Volume, 3);

        Call(hud, "ShellMenuAction", "options");
        h.Frames(1);
        Assert.Equal("options", Prop<string>(hud, "ShellScreen"));
        Assert.Contains("Music 100%", LabelText(scene, "PauseMusicLabel"));

        Call(hud, "ShellMenuAction", "music-down");
        Call(hud, "ShellMenuAction", "music-down");
        Call(hud, "ShellMenuAction", "sfx-down");
        h.Frames(2);
        Assert.Equal(musicBase * 0.8f, music.Volume, 3);
        Assert.Equal(sfxBase * 0.9f, sfx.Volume, 3);
        Assert.Contains("Music 80%", LabelText(scene, "PauseMusicLabel"));
        Assert.Contains("Sfx 90%", LabelText(scene, "PauseSfxLabel"));

        // The applied levels survive an unpause/pause cycle (settings live
        // outside the overlay) and the authored baseline is never re-captured
        // after an adjustment.
        Call(hud, "ShellMenuAction", "back");
        Call(hud, "ShellMenuAction", "resume");
        h.Frames(2);
        Assert.False(Prop<bool>(hud, "IsPaused"));
        h.PressFor(1, Keys.Escape);
        h.Frames(2);
        Assert.Equal(musicBase * 0.8f, music.Volume, 3);
        Assert.Equal(sfxBase * 0.9f, sfx.Volume, 3);
    }

    [Fact]
    public void ViewZStepsSliceStackWithoutMovingPlayer()
    {        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var zc = Script(scene, "ZLevelController");
        var player = RequireEntity(scene, "Player");
        var zComp = ZComp(player);
        var startLogical = Prop<Vector2>(ZComp(player), "LogicalPosition");
        Assert.Equal(7, ZValue(player));
        Assert.Equal(7, Prop<int>(zc, "ViewZ"));
        Assert.Equal("music_world", Prop<string>(zc, "ActiveMusicKey"));
        Assert.Single(FindEntitiesWithComponent(scene, "AudioComponent")
            .Where(e => e.GetComponent<AudioComponent>()!.IsLooping));

        // ',' moves the viewed slice stack down one level. Player is untouched.
        h.PressFor(1, Keys.OemComma);
        h.Frames(2);
        Assert.Equal(6, Prop<int>(zc, "ViewZ"));
        Assert.Equal(7, ZValue(player));
        Assert.Equal(startLogical, LogicalOf(scene, player));
        Assert.False(ZVisible(player));
        Assert.Equal("music_world", Prop<string>(zc, "ActiveMusicKey"));
        for (var d = 0; d < 5; d++)
        {
            Assert.Equal(6 - d, scene.SceneMaps[d].SliceZ);
            Assert.True(scene.SceneMaps[d].IsEnabled);
            Assert.Equal(new Vector2(d * 5f, d * 6f), scene.SceneMaps[d].Origin);
        }
        // Audio never switches or restarts as the viewed z steps.
        Assert.Equal("music_world", Prop<string>(zc, "ActiveMusicKey"));

        // Down to the magma boundary z2: below-zero slices disable and magma music plays.
        for (var i = 0; i < 4; i++)
        {
            h.PressFor(1, Keys.OemComma);
            h.Frames(1);
        }
        Assert.Equal(2, Prop<int>(zc, "ViewZ"));
        Assert.Equal("music_world", Prop<string>(zc, "ActiveMusicKey"));
        Assert.True(scene.SceneMaps[0].IsEnabled);
        Assert.True(scene.SceneMaps[2].IsEnabled);
        Assert.False(scene.SceneMaps[3].IsEnabled);
        Assert.False(scene.SceneMaps[4].IsEnabled);
        Assert.Equal(-1, scene.SceneMaps[3].SliceZ);
        Assert.Equal(7, ZValue(player));
        Assert.Equal(startLogical, LogicalOf(scene, player));

        // '.' raises the viewed stack; view z4 shows slices 4..0 all enabled.
        h.PressFor(1, Keys.OemPeriod);
        h.PressFor(1, Keys.OemPeriod);
        h.Frames(2);
        Assert.Equal(4, Prop<int>(zc, "ViewZ"));
        Assert.Equal("music_world", Prop<string>(zc, "ActiveMusicKey"));
        for (var d = 0; d < 5; d++)
            Assert.Equal(4 - d, scene.SceneMaps[d].SliceZ);
        Assert.True(scene.SceneMaps[4].IsEnabled);

        // Clamp back to the surface top: player becomes visible again at slot 0.
        for (var i = 0; i < 10; i++)
        {
            h.PressFor(1, Keys.OemPeriod);
            h.Frames(1);
        }
        Assert.Equal(7, Prop<int>(zc, "ViewZ"));
        Assert.True(ZVisible(player));
        Assert.Equal(7, ZValue(player));
        Assert.Equal(startLogical, LogicalOf(scene, player));
        Assert.Equal(startLogical, player.GetComponent<TransformComponent>()!.WorldPosition);
        Assert.Equal("music_world", Prop<string>(zc, "ActiveMusicKey"));
        Assert.False((bool)Call(zc, "SetViewZ", 99)!);
    }

    [Fact]
    public void PointAndClickPathCrossesZLevelsViaSlopes()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var source = WorldSource(scene);
        var zc = Script(scene, "ZLevelController");
        var player = RequireEntity(scene, "Player");
        var zComp = ZComp(player);
        var click = ComponentNamed(RequireEntity(scene, "MoveController"), "ClickMoveController")!;
        var slopes = SlopeColumns(scene);
        var mainSlope = slopes[0];

        // Move from the surface spawn down to z4 through slope cells.
        var (tx4, ty4) = FindWalkablePair(scene, source, 4, LogicalCenter(scene, mainSlope.X, mainSlope.Y), 1);
        Assert.True((bool)Call(click, "MoveToCell", tx4, ty4, 4)!);
        Assert.True(Prop<bool>(click, "Moving"));
        var path = Prop<List<LayeredCell>>(click, "CurrentPath");
        Assert.Equal(7, path[0].Z);
        Assert.Equal(4, path[^1].Z);
        Assert.Contains(path, c => c.Z == 6);
        for (var i = 1; i < path.Count; i++)
        {
            if (path[i].Z == path[i - 1].Z) continue;
            Assert.Equal(path[i - 1].X, path[i].X);
            Assert.Equal(path[i - 1].Y, path[i].Y);
            Assert.True(SourceSlope(source, path[i].X, path[i].Y, path[i].Z));
            Assert.True(SourceSlope(source, path[i - 1].X, path[i - 1].Y, path[i - 1].Z));
        }

        RunUntil(h, () => !Prop<bool>(click, "Moving"), 900);
        Assert.Equal(4, ZValue(player));
        Assert.Equal(LogicalCenter(scene, tx4, ty4), LogicalOf(scene, player));
        // Player is hidden while its layer is below the viewed top slice, and
        // the view z never followed the player's real z.
        Assert.Equal(7, Prop<int>(zc, "ViewZ"));
        Assert.False(ZVisible(player));
        Assert.Equal(LogicalCenter(scene, tx4, ty4) + scene.SceneMaps[3].Origin,
            player.GetComponent<TransformComponent>()!.WorldPosition);

        // User flow: player on z4, view up two levels to z6, click top slice on z6.
        Assert.True((bool)Call(zc, "SetViewZ", 4)!);
        Assert.True((bool)Call(zc, "StepViewZ", 1)!);
        Assert.True((bool)Call(zc, "StepViewZ", 1)!);
        Assert.Equal(6, Prop<int>(zc, "ViewZ"));
        Assert.Equal(4, ZValue(player));
        var beforeClickLogical = LogicalOf(scene, player);

        var (tx6, ty6) = FindWalkablePair(scene, source, 6, LogicalCenter(scene, mainSlope.X, mainSlope.Y), 1);
        var topMap = scene.SceneMaps[0];
        var clickDisplayPoint = topMap.Origin + LogicalCenter(scene, tx6, ty6);
        h.ClickWorld(clickDisplayPoint);

        Assert.Equal(6, Prop<int>(click, "DestinationZ"));
        Assert.Equal(new Point(tx6, ty6), Prop<Point>(click, "DestinationCell"));
        RunUntil(h, () => !Prop<bool>(click, "Moving"), 900);
        Assert.Equal(6, ZValue(player));
        Assert.Equal(LogicalCenter(scene, tx6, ty6), LogicalOf(scene, player));
        Assert.Equal(6, Prop<int>(zc, "ViewZ"));
        Assert.True(ZVisible(player));
        Assert.Equal(LogicalCenter(scene, tx6, ty6), player.GetComponent<TransformComponent>()!.WorldPosition);

        // Blocked / out-of-bounds destinations refuse without moving the player.
        Assert.False((bool)Call(click, "MoveToCell", -1, 0, 7)!);
        var waterX = -1;
        var waterY = -1;
        for (var y = 0; y < 48 && waterX < 0; y++)
            for (var x = 0; x < 64 && waterX < 0; x++)
                if (SourceTile(source, x, y, 7)?.DisplayName == "Water")
                {
                    waterX = x;
                    waterY = y;
                }
        Assert.True(waterX >= 0);
        Assert.False((bool)Call(click, "MoveToCell", waterX, waterY, 7)!);
        Assert.False(Prop<bool>(click, "Moving"));
    }

    [Fact]
    public void EnemyChasesOnOffViewLayerViaLayeredNav()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var source = WorldSource(scene);
        var zc = Script(scene, "ZLevelController");
        var player = RequireEntity(scene, "Player");
        Assert.Equal(7, Prop<int>(zc, "ViewZ"));

        var slopes = SlopeColumns(scene);
        var mainSlope = slopes[0];
        var stalker = EnemyEntities(scene).First(e => Prop<string>(ComponentNamed(e, "EnemyBrain")!, "RowName") == "DeepStalker");
        var brain = ComponentNamed(stalker, "EnemyBrain")!;
        var (sx, sy) = FindWalkablePair(scene, source, 1, LogicalCenter(scene, mainSlope.X, mainSlope.Y), 1);
        var (tx, ty) = FindWalkablePair(scene, source, 1, LogicalCenter(scene, sx + 5, sy), 1);
        if (tx == sx && ty == sy)
        {
            tx = Math.Clamp(sx + 3, 1, 62);
        }
        SetEntityLogical(scene, stalker, 1, LogicalCenter(scene, sx, sy));
        var start = LogicalOf(scene, stalker);
        Assert.False(ZVisible(stalker)); // z1 is off the viewed z7..z3 stack
        Call(brain, "SetForcedTarget", LogicalCenter(scene, tx, ty), 1);
        h.Frames(120);

        Assert.Equal(1, ZValue(stalker));
        Assert.Equal(7, Prop<int>(zc, "ViewZ"));
        Assert.True(LogicalOf(scene, stalker) != start, "DeepStalker should move on its off-view z1 layer");
        Assert.True(Prop<int>(brain, "PathCellCount") > 0);
        Assert.Equal(7, ZValue(player));
    }
    [Fact]
    public void DayNightCycleChangesAmbientAndNightfallSpawnsRaidPack()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var cycle = Script(scene, "DayNightCycle");
        var raid = Script(scene, "RaidDirector");
        var ambient = FindEntitiesWithComponent(scene, "AmbientLight2D").FirstOrDefault()?.GetComponent<AmbientLight2D>();
        var surface = scene.SceneMaps[0];

        Assert.NotNull(ambient);
        var dayIntensity = ambient!.Intensity;
        var dayColor = ambient.Color;
        Assert.False(Prop<bool>(cycle, "IsNight"));
        Assert.Equal(0, Prop<int>(raid, "ActiveRaiderCount"));

        Call(cycle, "SetTimeOfDay", 0.749f, false);
        h.Frames(10);
        Assert.True(Prop<bool>(cycle, "IsNight"));
        Assert.Equal(1, Prop<int>(cycle, "NightfallCount"));
        Assert.True(ambient.Intensity < dayIntensity);
        Assert.NotEqual(dayColor, ambient.Color);
        Assert.True(Prop<bool>(raid, "RaidSpawnedThisNight"));
        Assert.Equal(3, Prop<int>(raid, "ActiveRaiderCount"));
        Assert.Equal("Nightfall", Prop<string>(cycle, "LastMessage"));

        var raiders = EnemyEntities(scene).Where(e => Prop<bool>(ComponentNamed(e, "EnemyBrain")!, "NightRaid")).ToList();
        Assert.Equal(3, raiders.Count);
        Assert.All(raiders, r =>
        {
            var cell = WorldToCell(surface, r.GetComponent<TransformComponent>()!.WorldPosition)!.Value;
            Assert.True(cell.X >= surface.Width - 3, $"Raider spawned at edge, got {cell}");
            Assert.Equal(7, Prop<int>(ComponentNamed(r, "EnemyBrain")!, "Z"));
            Assert.Equal(7, ZValue(r));
            Assert.True(ZVisible(r)); // z7 is the viewed top slice
        });
        h.Frames(8);
        Assert.Contains(raiders, r =>
        {
            var brain = ComponentNamed(r, "EnemyBrain")!;
            return Prop<int>(brain, "PathCellCount") > 0;
        });

        // Dawn clears the raid flag and brightens the ambient light again.
        Call(cycle, "SetTimeOfDay", 0.2f, true);
        Assert.False(Prop<bool>(cycle, "IsNight"));
        Assert.False(Prop<bool>(raid, "RaidSpawnedThisNight"));
        Assert.True(ambient.Intensity > 0.8f);
    }

    [Fact]
    public void NightRaidPathingRoutesAroundPlacedWallAndNavGridRebuilds()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var inv = Script(scene, "InventoryController");
        var tech = Script(scene, "TechController");
        var builder = Script(scene, "BuildPlacer");
        var raid = Script(scene, "RaidDirector");
        var source = WorldSource(scene);
        Call(tech, "AddTechPoints", 2);
        Assert.True((bool)Call(tech, "Purchase", "BasicConstruction")!);
        Assert.True((bool)Call(inv, "AddItem", "Wood", 40)!);

        var spawned = (int)Call(raid, "SpawnRaid")!;
        Assert.Equal(3, spawned);
        var raider = EnemyEntities(scene)
            .First(e => Prop<bool>(ComponentNamed(e, "EnemyBrain")!, "NightRaid"));
        var brain = ComponentNamed(raider, "EnemyBrain")!;
        h.Frames(8);
        var oldPath = Prop<List<LayeredCell>>(brain, "CurrentPath").ToList();
        Assert.True(oldPath.Count > 1, $"Expected an initial raid path, got {oldPath.Count} cells");
        Assert.Equal(7, oldPath[0].Z);

        var map = scene.SceneMaps[0];
        var playerEntity = RequireEntity(scene, "Player");
        var playerPos = LogicalOf(scene, playerEntity);
        var oldVersion = map.Version;
        LayeredCell? placedCell = null;
        var placed = false;
        // Pick an intermediate walkable cell along the current path and build a wall on it.
        foreach (var waypoint in oldPath.Skip(1).Take(Math.Max(0, oldPath.Count - 2)))
        {
            if (waypoint.Z != 7) continue;
            var tile = SourceTile(source, waypoint.X, waypoint.Y, waypoint.Z);
            if (tile == null || tile.hasCollider || tile.IsSlope) continue;
            if (Vector2.Distance(LogicalCenter(scene, waypoint.X, waypoint.Y), playerPos) < 24f) continue;
            if (!(bool)Call(builder, "TryPlace", "Wall", LogicalCenter(scene, waypoint.X, waypoint.Y), waypoint.Z)!) continue;
            placedCell = waypoint;
            placed = true;
            break;
        }
        Assert.True(placed, "Could not place a wall on an intermediate path cell");
        var wall = placedCell!.Value;
        Assert.False(SourceWalkable(source, wall.X, wall.Y, wall.Z));
        Assert.True(map.IsCellColliderSolid(wall.X, wall.Y));
        Assert.True(map.Version > oldVersion);

        // Force a fresh request; the world's layered nav grid was invalidated by SetCell.
        Call(brain, "SetForcedTarget", playerPos, 7);
        h.Frames(8);
        var newPath = Prop<List<LayeredCell>>(brain, "CurrentPath").ToList();
        Assert.NotEmpty(newPath);
        Assert.DoesNotContain(newPath, c => c.X == wall.X && c.Y == wall.Y && c.Z == wall.Z);
    }

    [Fact]
    public void NightRaidersDamageAndDestroyBuildingsWhenPlayerUnreachable()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var inv = Script(scene, "InventoryController");
        var tech = Script(scene, "TechController");
        var builder = Script(scene, "BuildPlacer");
        var raid = Script(scene, "RaidDirector");
        var source = WorldSource(scene);
        Call(tech, "AddTechPoints", 2);
        Assert.True((bool)Call(tech, "Purchase", "BasicConstruction")!);
        Assert.True((bool)Call(inv, "AddItem", "Wood", 40)!);

        var spawned = (int)Call(raid, "SpawnRaid")!;
        Assert.Equal(3, spawned);
        var raider = EnemyEntities(scene)
            .First(e => Prop<bool>(ComponentNamed(e, "EnemyBrain")!, "NightRaid"));
        var raiderCell = LogicalToCell(scene, LogicalOf(scene, raider))!.Value;

        // Place a wall on a walkable, non-slope cell next to the raider.
        Point wallCell = default;
        foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, 1) })
        {
            var x = raiderCell.X + dx;
            var y = raiderCell.Y + dy;
            if (x < 1 || y < 1 || x >= 63 || y >= 47) continue;
            if (SourceWalkable(source, x, y, 7) && !SourceSlope(source, x, y, 7))
            {
                wallCell = new Point(x, y);
                break;
            }
        }
        Assert.NotEqual(default, wallCell);
        var originalTile = SourceTile(source, wallCell.X, wallCell.Y, 7)!.DisplayName;
        Assert.True((bool)Call(builder, "TryPlace", "Wall",
            LogicalCenter(source, wallCell.X, wallCell.Y), 7)!);
        var wallEntity = FindEntitiesWithComponent(scene, "BuildingInstanceComponent")
            .First(e => e.Name.StartsWith("Building_Wall_7_", StringComparison.Ordinal));
        var wall = ComponentNamed(wallEntity, "BuildingInstanceComponent")!;
        Assert.Equal(originalTile, Prop<List<string>>(wall, "OriginalTileRows")[0]);
        Assert.False(SourceWalkable(source, wallCell.X, wallCell.Y, 7));

        // The player leaves the surface layer: raiders switch to the nearest
        // building on their layer, walk back to it and chip away at it.
        SetEntityLogical(scene, RequireEntity(scene, "Player"), 4, LogicalCenter(scene, 32, 24));
        h.Frames(300);
        var hp = Prop<float>(wall, "CurrentHp");
        Assert.True(hp < Prop<float>(wall, "MaxHp") && hp > 0f,
            $"raiders should damage but not yet destroy the wall, hp={hp}");

        // One more hit finishes it: the footprint reverts to the original tile.
        SetProp(wall, "CurrentHp", 5f);
        h.Frames(150);
        Assert.True(wallEntity._isDestroyed, "0-HP building should be destroyed");
        Assert.True(SourceWalkable(source, wallCell.X, wallCell.Y, 7));
        Assert.Equal(originalTile, SourceTile(source, wallCell.X, wallCell.Y, 7)!.DisplayName);
    }

    [Fact]
    public void CombatKillsGrantLootXpAndEnemiesDamagePlayer()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var inv = Script(scene, "InventoryController");
        var stats = Script(scene, "StatsController");
        var harvester = Script(scene, "Harvester");
        var raid = Script(scene, "RaidDirector");
        Call(raid, "SpawnRaid");
        h.Frames(2);

        var raider = EnemyEntities(scene).First(e =>
            Prop<string>(ComponentNamed(e, "EnemyBrain")!, "RowName") == "Raider");
        var brain = ComponentNamed(raider, "EnemyBrain")!;
        var row = Prop<DataComponent>(brain, "Row");
        var lootItems = Prop<List<string>>(row, "LootItems");
        var lootCounts = Prop<List<int>>(row, "LootCounts");
        var xpReward = Prop<int>(brain, "XpReward");

        var beforeCounts = lootItems.Select(i => (int)Call(inv, "Count", i)!).ToList();
        var xpBefore = Prop<int>(stats, "Xp");
        var attacks = 0;
        while (!Prop<bool>(brain, "IsDead") && attacks < 100)
        {
            Assert.True((bool)Call(harvester, "TryAttack", raider)!);
            attacks++;
        }
        Assert.True(Prop<bool>(brain, "IsDead"));
        Assert.Equal(0, Prop<int>(brain, "CurrentHp"));
        for (var i = 0; i < lootItems.Count; i++)
            Assert.True((int)Call(inv, "Count", lootItems[i])! >= beforeCounts[i] + (lootCounts != null && i < lootCounts.Count ? lootCounts[i] : 1));
        Assert.True(Prop<int>(stats, "Xp") > xpBefore || Prop<int>(stats, "Level") > 1);
        Assert.True(xpReward > 0);

        // A second raider attacks the player in melee range on the same layer.
        var attacker = EnemyEntities(scene)
            .First(e => Prop<string>(ComponentNamed(e, "EnemyBrain")!, "RowName") == "Raider" && !Prop<bool>(ComponentNamed(e, "EnemyBrain")!, "IsDead"));
        var playerEntity = RequireEntity(scene, "Player");
        var attackerZ = ZValue(attacker);
        var attackerLogical = LogicalOf(scene, attacker);
        SetEntityLogical(scene, playerEntity, attackerZ, attackerLogical + new Vector2(10f, 0f));
        var healthBefore = Prop<float>(stats, "Health");
        h.Frames(90);
        Assert.True(Prop<float>(stats, "Health") < healthBefore,
            $"Enemy should damage player: health {healthBefore} -> {Prop<float>(stats, "Health")}");
    }

    [Fact]
    public void HudPanelsAndControlsReflectLiveState()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var hud = Script(scene, "SurvivalHud");
        var inv = Script(scene, "InventoryController");

        Assert.NotEqual("", LabelText(scene, "HpLabel"));
        Assert.Contains("HP", LabelText(scene, "HpLabel"));
        Assert.Contains("Lv 1", LabelText(scene, "HpLabel"));
        Assert.Contains("Tech Points", LabelText(scene, "PointsLabel"));
        Assert.Contains("Stat Points", LabelText(scene, "PointsLabel"));
        Assert.Contains("Day 1", LabelText(scene, "ClockLabel"));
        Assert.Contains("Surface", LabelText(scene, "ClockLabel"));
        Assert.Contains("z7", LabelText(scene, "ClockLabel"));
        // doc 35 §8.4: the controls hint line is generated from the ACTIVE
        // bindings, not static text.
        Assert.Contains("Move:", LabelText(scene, "ControlsLabel"));
        Assert.Contains("Interact:", LabelText(scene, "ControlsLabel"));
        Assert.Contains("View Z down:", LabelText(scene, "ControlsLabel"));
        Assert.Contains("Inventory:", LabelText(scene, "ControlsLabel"));
        Assert.Contains("Build:", LabelText(scene, "ControlsLabel"));
        Assert.Contains("BUILD MENU", LabelText(scene, "BuildTitleLabel"));

        // doc 35 §6.4: panel content refreshes only while its panel is open.
        Call(hud, "SetPanelOpen", "inventory", true);
        h.Frames(1);
        Assert.Contains("WoodAxe x1", LabelText(scene, "InventoryItemsLabel"));
        Call(hud, "SetPanelOpen", "tech", true);
        h.Frames(1);
        Assert.Contains("StoneTools", LabelText(scene, "TechLabel"));
        Call(hud, "SetPanelOpen", "stats", true);
        h.Frames(1);
        Assert.Contains("MaxHealth", LabelText(scene, "StatsLabel"));
        Call(hud, "SetPanelOpen", "build", true);
        h.Frames(1);

        var inventoryPanel = RequireEntity(scene, "InventoryPanel");
        Assert.NotNull(inventoryPanel.GetComponent<PanelComponent>());

        // HUD readability/layout: labels are legible sizes, panels fit the 1280x720 screen.
        foreach (var labelName in new[]
                 {
                     "HpLabel", "PointsLabel", "ClockLabel", "StatusLabel", "ControlsLabel",
                     "InventoryTitleLabel", "InventoryItemsLabel",
                     "TechTitleLabel", "TechLabel", "StatsTitleLabel", "StatsLabel", "BuildTitleLabel"
                 })
        {
            var label = RequireEntity(scene, labelName).GetComponent<LabelComponent>()!;
            // Content fonts bake at 12px and the canvas scales by TextSize/48, so
            // TextSize 44+ is the readable minimum (rendered ~11px+ glyphs).
            Assert.True(label.TextSize >= 44f, $"{labelName} TextSize {label.TextSize} is too small to read");
        }
        foreach (var panelName in new[]
                 {
                     "HudTopPanel", "ControlsPanel", "InventoryPanel", "TechPanel",
                     "StatsPanel", "BuildPanel"
                 })
        {
            var tr = RequireEntity(scene, panelName).GetComponent<TransformComponent>()!;
            Assert.True(tr.X >= 0 && tr.Y >= 0 && tr.X + tr.SizeX <= 1280 && tr.Y + tr.SizeY <= 720,
                $"{panelName} at ({tr.X},{tr.Y}) size {tr.SizeX}x{tr.SizeY} leaves the 1280x720 HUD");
            var sprite = RequireEntity(scene, panelName).GetComponent<SpriteComponent>()!;
            Assert.StartsWith("ui_hud_", sprite.TexturePath);
        }

        // Crafting is integrated into the inventory panel as 16 recipe buttons.
        for (var i = 0; i < 16; i++)
        {
            var buttonEntity = RequireEntity(scene, $"RecipeButton{i}");
            Assert.NotNull(buttonEntity.GetComponent<ButtonComponent>());
            Assert.NotNull(ComponentNamed(buttonEntity, "RecipeButtonComponent"));
            var label = buttonEntity.GetComponent<LabelComponent>()!;
            Assert.True(label.TextSize >= 44f);
            var tr = buttonEntity.GetComponent<TransformComponent>()!;
            Assert.True(tr.X >= 160 && tr.X + tr.SizeX <= 1120 && tr.Y >= 118 && tr.Y + tr.SizeY <= 606,
                $"RecipeButton{i} at ({tr.X},{tr.Y}) {tr.SizeX}x{tr.SizeY} leaves the inventory panel");
        }

        // Building is integrated into the B menu as 8 clickable building buttons.
        for (var i = 0; i < 8; i++)
        {
            var buttonEntity = RequireEntity(scene, $"BuildButton{i}");
            Assert.NotNull(buttonEntity.GetComponent<ButtonComponent>());
            Assert.NotNull(ComponentNamed(buttonEntity, "BuildButtonComponent"));
            var label = buttonEntity.GetComponent<LabelComponent>()!;
            Assert.True(label.TextSize >= 44f);
            var tr = buttonEntity.GetComponent<TransformComponent>()!;
            Assert.True(tr.X >= 250 && tr.X + tr.SizeX <= 1030 && tr.Y >= 150 && tr.Y + tr.SizeY <= 510,
                $"BuildButton{i} at ({tr.X},{tr.Y}) {tr.SizeX}x{tr.SizeY} leaves the build panel");
        }
        Assert.Contains("Workbench", LabelText(scene, "BuildButton0") + LabelText(scene, "BuildButton1") +
                                     LabelText(scene, "BuildButton2") + LabelText(scene, "BuildButton3") +
                                     LabelText(scene, "BuildButton4") + LabelText(scene, "BuildButton5"));

        // Panels toggle via input actions and script helpers.
        Assert.False((bool)Call(hud, "IsPanelOpen", "inventory")!);
        h.PressFor(1, Keys.I);
        Assert.True((bool)Call(hud, "IsPanelOpen", "inventory")!);
        Assert.Equal(Vector2.One, RequireEntity(scene, "InventoryPanel").GetComponent<TransformComponent>()!.Scale);
        h.PressFor(1, Keys.Escape);
        Assert.False((bool)Call(hud, "IsPanelOpen", "inventory")!);
        Assert.Equal(Vector2.Zero, RequireEntity(scene, "InventoryPanel").GetComponent<TransformComponent>()!.Scale);

        // Inventory content follows AddItem only while the panel is open.
        h.PressFor(1, Keys.I);
        Assert.True((bool)Call(inv, "AddItem", "Stone", 3)!);
        h.Frames(2);
        Assert.Contains("Stone x3", LabelText(scene, "InventoryItemsLabel"));
        Assert.Contains("HP", LabelText(scene, "HpLabel"));
    }

    [Fact]
    public void InventoryCraftingButtonsSortCraftableFirstAndClickCrafts()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var hud = Script(scene, "SurvivalHud");
        var inv = Script(scene, "InventoryController");
        var crafter = Script(scene, "Crafter");

        Assert.False((bool)Call(hud, "IsPanelOpen", "inventory")!);
        Call(hud, "SetPanelOpen", "inventory", true);
        h.Frames(2);

        // No wood yet: WoodAxe/WoodPickaxe/WoodSword need items, Stone* need tech.
        var lockedTexts = Enumerable.Range(0, 16).Select(i => LabelText(scene, $"RecipeButton{i}")).ToList();
        Assert.All(lockedTexts, t => Assert.False(string.IsNullOrWhiteSpace(t)));
        Assert.DoesNotContain(lockedTexts, t => t.Contains("]  CRAFT"));

        // Adding wood makes the three wood recipes craftable; they sort to the top.
        Assert.True((bool)Call(inv, "AddItem", "Wood", 10)!);
        h.Frames(2);
        var texts = Enumerable.Range(0, 16).Select(i => LabelText(scene, $"RecipeButton{i}")).ToList();
        Assert.Contains("WoodAxe", texts[0]);
        Assert.Contains("WoodPickaxe", texts[1]);
        Assert.Contains("WoodSword", texts[2]);
        for (var i = 0; i < 3; i++)
        {
            Assert.Contains("CRAFT", texts[i]);
            Assert.Equal("ui_hud_recipe_ready",
                RequireEntity(scene, $"RecipeButton{i}").GetComponent<SpriteComponent>()!.TexturePath);
        }
        Assert.DoesNotContain("CRAFT", texts[3]);
        Assert.Equal("ui_hud_recipe_locked",
            RequireEntity(scene, "RecipeButton3").GetComponent<SpriteComponent>()!.TexturePath);

        // Find the WoodPickaxe button and fire its click event, then let the craft finish.
        var buttonEntity = RequireEntity(scene, "RecipeButton1");
        var recipeComp = ComponentNamed(buttonEntity, "RecipeButtonComponent")!;
        Assert.Equal("WoodPickaxe", Prop<string>(recipeComp, "RecipeName"));
        var button = buttonEntity.GetComponent<ButtonComponent>()!;
        Assert.NotNull(button.Clicked);
        var buttonTr = buttonEntity.GetComponent<TransformComponent>()!;
        h.ClickScreen(new Vector2(buttonTr.X + buttonTr.SizeX / 2f, buttonTr.Y + buttonTr.SizeY / 2f));
        Assert.True(Prop<bool>(crafter, "IsCrafting"), Prop<string>(crafter, "LastMessage"));
        Assert.Equal("WoodPickaxe", Prop<string>(crafter, "SelectedRecipe"));
        Assert.Contains("CRAFTING", LabelText(scene, "RecipeButton1"));
        h.Frames(60);
        Assert.False(Prop<bool>(crafter, "IsCrafting"));
        Assert.Equal(7, (int)Call(inv, "Count", "Wood")!);
        Assert.Equal(1, (int)Call(inv, "Count", "WoodPickaxe")!);
    }

    [Fact]
    public void BuildMenuButtonsSortBuildableFirstAndClickBuildsNearPlayer()
    {
        using var h = new SurvivalHarness(2);
        var scene = h.Scene;
        var hud = Script(scene, "SurvivalHud");
        var inv = Script(scene, "InventoryController");
        var tech = Script(scene, "TechController");
        var builder = Script(scene, "BuildPlacer");

        Assert.False((bool)Call(hud, "IsPanelOpen", "build")!);
        h.PressFor(1, Keys.B);
        Assert.True((bool)Call(hud, "IsPanelOpen", "build")!);
        Assert.Equal(Vector2.One, RequireEntity(scene, "BuildPanel").GetComponent<TransformComponent>()!.Scale);
        h.Frames(2);

        // Initially every building is locked or unaffordable.
        var initialTexts = Enumerable.Range(0, 6).Select(i => LabelText(scene, $"BuildButton{i}")).ToList();
        Assert.DoesNotContain(initialTexts, t => t.Contains("  BUILD"));

        // Wood + BasicConstruction makes Campfire, Wall and Workbench buildable; they sort to the top.
        Call(tech, "AddTechPoints", 2);
        Assert.True((bool)Call(tech, "Purchase", "BasicConstruction")!);
        Assert.True((bool)Call(inv, "AddItem", "Wood", 20)!);
        h.Frames(2);
        var texts = Enumerable.Range(0, 6).Select(i => LabelText(scene, $"BuildButton{i}")).ToList();
        Assert.Contains("Campfire", texts[0]);
        Assert.Contains("Wall", texts[1]);
        Assert.Contains("Workbench", texts[2]);
        for (var i = 0; i < 3; i++)
        {
            Assert.Contains("  BUILD", texts[i]);
            Assert.Equal("ui_hud_build_ready",
                RequireEntity(scene, $"BuildButton{i}").GetComponent<SpriteComponent>()!.TexturePath);
        }
        Assert.DoesNotContain("  BUILD", texts[3]);
        Assert.Equal("ui_hud_build_locked",
            RequireEntity(scene, "BuildButton3").GetComponent<SpriteComponent>()!.TexturePath);
        Assert.Contains("TECH LOCK", texts[3]);

        // Clicking Wall places it near the player, consumes Wood x2 and spawns the building.
        var wallButton = RequireEntity(scene, "BuildButton1");
        var buildComp = ComponentNamed(wallButton, "BuildButtonComponent")!;
        Assert.Equal("Wall", Prop<string>(buildComp, "BuildingName"));
        var woodBefore = (int)Call(inv, "Count", "Wood")!;
        var placedBefore = Prop<int>(builder, "PlacedBuildingCount");
        var button = wallButton.GetComponent<ButtonComponent>()!;
        Assert.NotNull(button.Clicked);
        var wallTr = wallButton.GetComponent<TransformComponent>()!;
        h.ClickScreen(new Vector2(wallTr.X + wallTr.SizeX / 2f, wallTr.Y + wallTr.SizeY / 2f));
        Assert.Equal(placedBefore + 1, Prop<int>(builder, "PlacedBuildingCount"));
        Assert.Equal(woodBefore - 2, (int)Call(inv, "Count", "Wood")!);
        Assert.Contains("Placed Wall", Prop<string>(builder, "LastMessage"));
        Assert.Contains(FindEntitiesWithComponent(scene, "BuildingInstanceComponent"), e =>
            e.Name.StartsWith("Building_Wall_7_", StringComparison.Ordinal));

        // Clicking a locked building does nothing and consumes nothing.
        var lockedButton = RequireEntity(scene, "BuildButton3");
        var woodAfterWall = (int)Call(inv, "Count", "Wood")!;
        var placedAfterWall = Prop<int>(builder, "PlacedBuildingCount");
        var lockedTr = lockedButton.GetComponent<TransformComponent>()!;
        h.ClickScreen(new Vector2(lockedTr.X + lockedTr.SizeX / 2f, lockedTr.Y + lockedTr.SizeY / 2f));
        Assert.Equal(woodAfterWall, (int)Call(inv, "Count", "Wood")!);
        Assert.Equal(placedAfterWall, Prop<int>(builder, "PlacedBuildingCount"));
        Assert.Contains("tech", Prop<string>(builder, "LastMessage").ToLowerInvariant());
    }

    [Fact]
    public void FontsAudioTexturesSpritesheetsLicensesAndCreditsArePresent()
    {
        var root = ProjectRoot();
        foreach (var font in new[] { "Kenney Future.ttf", "Kenney Future Narrow.ttf", "Kenney Blocks.ttf" })
        {
            var path = Path.Combine(root, "Content", "Assets", "Fonts", font);
            Assert.True(File.Exists(path) && new FileInfo(path).Length > 0, $"Missing font {font}");
        }
        foreach (var audio in new[]
                 {
                     "music_world.wav", "sfx_chop.wav", "sfx_mine.wav",
                     "sfx_craft.wav", "sfx_build.wav", "sfx_levelup.wav", "sfx_combat.wav",
                     "sfx_hurt.wav", "sfx_pickup.wav"
                 })
        {
            var path = Path.Combine(root, "Content", "Assets", "Audio", audio);
            Assert.True(File.Exists(path) && new FileInfo(path).Length > 1000, $"Missing audio {audio}");
        }
        foreach (var sheetName in new[] { "terrain_tiles", "units", "nodes", "icons", "ui_panel" })
        {
            var sheet = SpritesheetSerializer.Load(Path.Combine(root, "Content", "Assets", "Spritesheets", sheetName + ".sprsheet"));
            Assert.NotNull(sheet);
            Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Textures", sheet.TexturePath + ".png")));
        }
        foreach (var uiTex in new[]
                 {
                     "ui_hud_top", "ui_hud_controls", "ui_hud_inventory", "ui_hud_panel_tall",
                     "ui_hud_panel_small", "ui_hud_panel_build", "ui_hud_slot",
                     "ui_hud_recipe_ready", "ui_hud_recipe_locked",
                     "ui_hud_build_ready", "ui_hud_build_locked"
                 })
        {
            var path = Path.Combine(root, "Content", "Assets", "Textures", uiTex + ".png");
            Assert.True(File.Exists(path) && new FileInfo(path).Length > 500, $"Missing modern HUD texture {uiTex}.png");
        }

        var credits = File.ReadAllText(Path.Combine(root, "CREDITS.md"));
        Assert.Contains("CC0", credits);
        foreach (var expected in new[] { "Kenney", "Tiny Town", "Tiny Dungeon", "Micro Roguelike", "UI Pack", "Fonts", "Chequered Ink", "Clement Panchout" })
            Assert.Contains(expected, credits);
        var licensesDir = Path.Combine(root, "Licenses");
        Assert.True(Directory.Exists(licensesDir));
        Assert.NotEmpty(Directory.GetFiles(licensesDir, "*.txt"));
        Assert.Contains(Directory.GetFiles(licensesDir, "*.txt"),
            f => Path.GetFileName(f).Contains("tiny-town", StringComparison.OrdinalIgnoreCase));

        using var h = new SurvivalHarness(0);
        foreach (var entity in FindEntitiesWithComponent(h.Scene, "AudioComponent"))
        {
            var audio = entity.GetComponent<AudioComponent>()!;
            var wav = Path.Combine(root, "Content", "Assets", "Audio", audio.SoundPath + ".wav");
            Assert.True(File.Exists(wav), $"AudioComponent '{entity.Name}' references missing {audio.SoundPath}");
        }
        foreach (var labelEntity in FindEntitiesWithComponent(h.Scene, "LabelComponent"))
        {
            var label = labelEntity.GetComponent<LabelComponent>()!;
            if (string.IsNullOrWhiteSpace(label.FontAssetPath)) continue;
            var ttf = Path.Combine(root, "Content", "Assets", "Fonts", label.FontAssetPath + ".ttf");
            Assert.True(File.Exists(ttf), $"Label '{labelEntity.Name}' references missing font {label.FontAssetPath}");
        }
    }

    private static void RunUntil(SurvivalHarness h, Func<bool> condition, int maxFrames)
    {
        for (var frame = 0; frame < maxFrames; frame++)
        {
            if (condition()) return;
            h.Frames(1);
        }
        Assert.True(condition(), "Timed out waiting for condition");
    }
}
