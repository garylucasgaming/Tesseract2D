using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Managers;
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
/// Scripted end-to-end verification for the isometric tactical template
/// (Templates/IsoTactics, docs/templates/27-isometric-tactical-template.md).
/// Loads the authored SunderedBridge scene, map sidecar, databases and HUD
/// through GameHost.RunFrames with a scripted input source.
/// </summary>
public sealed class IsoTacticsTemplateTests
{
    private static string ProjectRoot()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var projectRoot = Path.Combine(root, "Templates", "IsoTactics");
        Assert.True(Directory.Exists(projectRoot), $"Template project not found at {projectRoot}");
        return projectRoot;
    }

    private static string GameplayAssemblyPath()
        => Path.Combine(ProjectRoot(), "Source", "IsoTactics.Gameplay", "bin",
            "Debug", "net8.0", "IsoTactics.Gameplay.dll");

    private static void EnsureGameplayAssemblyBuilt()
    {
        lock (typeof(IsoTacticsTemplateTests))
        {
            var root = ProjectRoot();
            var dll = GameplayAssemblyPath();
            var scriptsDir = Path.Combine(root, "Content", "Assets", "Scripts");
            var newestScript = Directory.GetFiles(scriptsDir, "*.cs")
                .Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty(DateTime.MinValue).Max();
            if (File.Exists(dll) && File.GetLastWriteTimeUtc(dll) >= newestScript)
                return;

            var csproj = Path.Combine(root, "Source", "IsoTactics.Gameplay", "IsoTactics.Gameplay.csproj");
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
                    $"Building the template's IsoTactics.Gameplay assembly failed (exit {process.ExitCode}). Build tail:\n{tail}");
            }
        }
    }

    private static Assembly GameplayAssembly()
    {
        EnsureGameplayAssemblyBuilt();
        var dll = GameplayAssemblyPath();
        Assert.True(File.Exists(dll), $"Gameplay assembly not built at {dll}");
        var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "IsoTactics.Gameplay");
        return loaded ?? Assembly.LoadFrom(dll);
    }

    private static void ResetRuntime()
    {
        var type = GameplayAssembly().GetType("IsoTacticsRuntime")!;
        type.GetMethod("Reset", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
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
        public Vector2 Mouse { get; set; } = Vector2.Zero;
        public bool LeftDown { get; set; }

        public InputSnapshot Snapshot() => new(
            Mouse,
            leftButtonDown: LeftDown,
            new KeyboardState(Keys.ToArray()),
            gamePadState: GamePad,
            hasFocus: true);
    }

    private sealed class IsoHarness : IDisposable
    {
        public GameHost Host { get; }
        public InputScript Input { get; }
        public EngineContext Context { get; }
        public GameScene Scene => Host.Scene!;
        public object Turn => IsoTacticsRuntimeActive();

        public IsoHarness()
        {
            GameplayAssembly();
            ResetRuntime();
            var root = ProjectRoot();
            Context = new EngineContext { CurrentProjectRoot = root, PlayState = true };
            Context.CurrentProjectManifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
            Input = new InputScript();
            var session = new SessionGlobals(Context, new ScriptedInputSource(() => Input.Snapshot()));
            Host = new GameHost(Context, session, new NullFrameRenderer());
            var database = new DatabaseManager();
            database.LoadAllDatabasesFromFolder(Context.DatabasePath);
            Host.LoadScene(Path.Combine(root, "Content", "Assets", "Scenes", "SunderedBridge.scene"), database);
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

        public void SpeedUpTurnSystem()
        {
            SetField(Turn, "EnemyThinkSeconds", 0.04f);
            SetField(Turn, "MoveSecondsPerCell", 0.015f);
            SetField(Turn, "AttackDuration", 0.07f);
            SetField(Turn, "AttackHitTime", 0.02f);
        }

        public void Dispose()
        {
            Host.Shutdown();
            ResetRuntime();
        }
    }

    private static object IsoTacticsRuntimeActive()
    {
        var type = GameplayAssembly().GetType("IsoTacticsRuntime")!;
        var active = type.GetProperty("Active", BindingFlags.Public | BindingFlags.Static)!.GetValue(null);
        Assert.NotNull(active);
        return active!;
    }

    private static object? PropObj(object target, string name)
    {
        var type = target.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null)
            return prop.GetValue(target);
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
        return field?.GetValue(target);
    }

    private static T Prop<T>(object target, string name)
    {
        var value = PropObj(target, name);
        Assert.NotNull(value);
        return (T)value!;
    }

    private static void SetField(object target, string name, object value)
    {
        var field = target.GetType().GetField(name, BindingFlags.Public | BindingFlags.Instance)
                    ?? throw new InvalidOperationException($"Field {name} not found on {target.GetType().Name}");
        field.SetValue(target, value);
    }

    private static object? Call(object target, string name, params object?[] args)
        => target.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.Instance)!.Invoke(target, args);

    private static object? CallStatic(Type type, string name, params object?[] args)
        => type.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, args);

    private static string PhaseOf(object turn) => PropObj(turn, "Phase")!.ToString()!;
    private static string StepOf(object turn) => PropObj(turn, "Step")!.ToString()!;
    private static object? ActiveUnit(object turn) => PropObj(turn, "ActiveUnit");
    private static string UnitName(object? unit) => unit == null ? "<none>" : Prop<string>(unit, "DisplayName");
    private static int UnitHp(object? unit) => unit == null ? 0 : Prop<int>(unit, "Hp");
    private static int UnitX(object unit) => Prop<int>(unit, "X");
    private static int UnitY(object unit) => Prop<int>(unit, "Y");

    private static List<object> UnitObjects(object turn)
        => ((System.Collections.IEnumerable)PropObj(turn, "Units")!).Cast<object>().ToList();

    [Fact]
    public void Manifest_BootProject_AndInputMap_AreAuthored()
    {
        var root = ProjectRoot();
        var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
        Assert.Equal("IsoTactics", manifest.ProjectName);
        Assert.Equal("Content/Assets/Scenes/SunderedBridge.scene", manifest.StartupScene);
        Assert.Contains("Content/Assets/Scenes/SunderedBridge.scene", manifest.RegisteredScenes);
        Assert.Equal(1280, manifest.Rendering.TargetWidth);
        Assert.Equal(720, manifest.Rendering.TargetHeight);
        Assert.Equal("DesktopGL", manifest.Rendering.GraphicsBackend);

        var inputMap = File.ReadAllText(Path.Combine(root, "Content", "GameplayInput.inputactions"));
        foreach (var action in new[] { "MoveX", "MoveY", "Confirm", "Attack", "Wait", "Cancel", "Restart" })
            Assert.Contains($"Name: {action}", inputMap);

        Assert.True(File.Exists(Path.Combine(root, "Source", "IsoTactics.Desktop", "Program.cs")));
        Assert.Contains("IsoTactics.Gameplay", File.ReadAllText(Path.Combine(root, "Source", "IsoTactics.Desktop", "Program.cs")));
        Assert.True(File.Exists(Path.Combine(root, "Source", "IsoTactics.Gameplay", "IsoTactics.Gameplay.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "IsoTactics.sln")));
        Assert.True(File.Exists(Path.Combine(root, "ProjectSettings", "ProjectConfig.json")));
    }

    [Fact]
    public void Databases_DefineSixUnitRows_AndTwentyTerrainTiles()
    {
        GameplayAssembly();
        var root = ProjectRoot();
        var unitsPath = Path.Combine(root, "Content", "Assets", "Databases", "Units.database");
        var units = DatabaseSerializer.LoadDatabase(unitsPath, strict: true);
        Assert.Equal("UnitDataComponent", units.DatabaseType);
        Assert.Equal(6, units.ComponentDatabase.Count);

        foreach (var row in new[] { "Warden", "Ranger", "Pyromancer", "Raider", "Hexbow", "Brute" })
            Assert.NotNull(units.GetComponent(row));

        var warden = units.GetComponent("Warden");
        Assert.Equal("Player", PropObj(warden, "Team"));
        Assert.Equal(30, PropObj(warden, "MaxHp"));
        Assert.Equal("Enemy", PropObj(units.GetComponent("Brute"), "Team"));

        var tiles = DatabaseSerializer.LoadDatabase(
            Path.Combine(root, "Content", "Assets", "Databases", "TerrainTiles.database"), strict: true);
        Assert.Equal("TileDataComponent", tiles.DatabaseType);
        Assert.Equal(20, tiles.ComponentDatabase.Count);
        Assert.Equal(true, PropObj(tiles.GetComponent("water_a"), "hasCollider"));
        Assert.Equal(false, PropObj(tiles.GetComponent("bridge_a"), "hasCollider"));
        Assert.Equal(false, PropObj(tiles.GetComponent("grass_plain"), "hasCollider"));
    }

    [Fact]
    public void Map_IsIsometric_WithTerrainDatabase_AndIsoCollision()
    {
        using var harness = new IsoHarness();
        var scene = harness.Scene;
        Assert.Single(scene.SceneMaps);
        var map = scene.SceneMaps[0];
        Assert.Equal(MapGridType.Isometric, map.GridType);
        Assert.Equal(11, map.Width);
        Assert.Equal(9, map.Height);
        Assert.Equal(96, map.TileSize);
        Assert.Equal("SunderedBridgeMap", map.MapName);
        Assert.Equal("iso_tiles", map.TileSetPath);
        Assert.Equal("TerrainTiles", map.TileDatabaseName);
        Assert.NotNull(map.TileDatabase);
        Assert.Equal(20, map.TileDatabase!.ComponentDatabase.Count);

        // (4,3) and (5,3) are the plank bridge; surrounding cells are water colliders.
        Assert.False(map.IsCellColliderSolid(4, 3));
        Assert.False(map.IsCellColliderSolid(5, 3));
        Assert.True(map.IsCellColliderSolid(3, 2));
        Assert.True(map.IsCellColliderSolid(6, 4));
        Assert.True(map.IsCellColliderSolid(0, 2));

        var nav = new NavigationGrid(map);
        Assert.True(nav.IsWalkable(4, 3));
        Assert.False(nav.IsWalkable(3, 2));
        var path = AStarPathfinder.FindPath(nav, new Point(3, 4), new Point(7, 2), new AStarOptions { AllowDiagonals = false });
        Assert.Equal(PathStatus.Success, path.Status);
        Assert.Contains(new Point(4, 3), path.Cells);
        Assert.Contains(new Point(5, 3), path.Cells);
    }

    [Fact]
    public void TurnSystem_StartsRoundOne_InitiativeOrder_WithIsoCellAnchors()
    {
        using var harness = new IsoHarness();
        var turn = harness.Turn;
        Assert.Equal("PlayerPhase", PhaseOf(turn));
        Assert.Equal("SelectingMove", StepOf(turn));
        Assert.Equal(1, Prop<int>(turn, "Round"));
        Assert.Equal("Ranger", UnitName(ActiveUnit(turn)));

        var units = UnitObjects(turn);
        Assert.Equal(7, units.Count);
        Assert.Equal(3, units.Count(u => Prop<bool>(u, "IsPlayer")));
        Assert.Equal(4, units.Count(u => !Prop<bool>(u, "IsPlayer")));

        var queue = ((System.Collections.IEnumerable)PropObj(turn, "RoundQueue")!).Cast<object>().Select(UnitName).ToList();
        Assert.Equal(new[] { "Ranger", "Raider", "Raider", "Warden", "Pyromancer", "Hexbow", "Brute" }, queue);

        // Iso depth-merge anchor: unit WorldPosition.Y must equal its diamond centre.
        var map = harness.Scene.SceneMaps[0];
        var entityOrder = new[] { "Ranger", "Raider_A", "Raider_B", "Warden", "Pyromancer", "Hexbow", "Brute" };
        for (var i = 0; i < entityOrder.Length; i++)
        {
            var go = harness.Scene.Entities.FindByName(entityOrder[i])!;
            var unitComp = go.Components.Values.First(c => c.GetType().Name == "TacticalUnit");
            var transform = go.GetComponent<TransformComponent>()!;
            var tx = UnitX(unitComp);
            var ty = UnitY(unitComp);
            var expected = MapGridMath.CellToWorld(MapGridType.Isometric, tx, ty, map.TileSize, map.TileSize)
                           + new Vector2(map.TileSize * 0.5f) + map.Origin;
            Assert.Equal(expected.X, transform.WorldPosition.X, 3);
            Assert.Equal(expected.Y, transform.WorldPosition.Y, 3);
        }

        Assert.NotEmpty(Prop<IReadOnlyList<Point>>(turn, "MoveCells"));
        Assert.Equal(new Point(UnitX(ActiveUnit(turn)!), UnitY(ActiveUnit(turn)!)),
            new Point(Prop<int>(turn, "CursorX"), Prop<int>(turn, "CursorY")));
    }

    [Fact]
    public void MoveRange_ExcludesWaterAndOccupiedCells()
    {
        using var harness = new IsoHarness();
        var turn = harness.Turn;
        var move = Prop<IReadOnlyList<Point>>(turn, "MoveCells");
        Assert.DoesNotContain(new Point(3, 2), move);   // water
        Assert.DoesNotContain(new Point(2, 4), move);   // Pyromancer occupies it
        Assert.DoesNotContain(new Point(3, 4), move);   // Warden occupies it
        Assert.Contains(new Point(2, 5), move);         // open path cell

        Assert.False((bool)Call(turn, "TryBeginPlayerMove", 3, 2)!);   // water
        Assert.False((bool)Call(turn, "TryBeginPlayerMove", 2, 4)!);   // occupied by Pyromancer
        Assert.Equal("SelectingMove", StepOf(turn));
    }

    [Fact]
    public void PlayerMovesAlongIsoPath_ThenWaits_AndEnemyTurnBegins()
    {
        using var harness = new IsoHarness();
        harness.SpeedUpTurnSystem();
        var turn = harness.Turn;

        Assert.True((bool)Call(turn, "TryBeginPlayerMove", 2, 4)! == false); // occupied, sanity
        Assert.True((bool)Call(turn, "TryBeginPlayerMove", 2, 5)!);
        Assert.Equal("Moving", StepOf(turn));

        harness.Frames(30);
        var transform = harness.Scene.Entities.FindByName("Ranger")!.GetComponent<TransformComponent>()!;
        var map = harness.Scene.SceneMaps[0];
        var expected = MapGridMath.CellToWorld(MapGridType.Isometric, 2, 5, map.TileSize, map.TileSize)
                       + new Vector2(map.TileSize * 0.5f) + map.Origin;
        var unitComp = harness.Scene.Entities.FindByName("Ranger")!.Components.Values
            .First(c => c.GetType().Name == "TacticalUnit");
        Assert.Equal(2, UnitX(unitComp));
        Assert.Equal(5, UnitY(unitComp));
        Assert.Equal(expected.X, transform.WorldPosition.X, 2);
        Assert.Equal(expected.Y, transform.WorldPosition.Y, 2);
        Assert.Equal("ChoosingAction", StepOf(turn));
        Assert.True(Prop<bool>(turn, "ShowActionButtons"));

        Assert.True((bool)Call(turn, "ChooseWait")!);
        Assert.Equal("EnemyPhase", PhaseOf(turn));
        Assert.Equal("Raider", UnitName(ActiveUnit(turn)));

        harness.Frames(240);
        Assert.True(Prop<int>(turn, "EnemyActionsTaken") >= 1);
        // Play returns to a player unit after the raiders finish their turns.
        Assert.True(PhaseOf(turn) == "PlayerPhase" || Prop<int>(turn, "Round") > 1);
        Assert.Contains(UnitObjects(turn).Select(UnitName), n => n == "Warden" || n == "Pyromancer");
    }

    [Fact]
    public void SelectingMoveWithKeyboardEnter_MovesCursorHeroSkip_OpensActionMenu()
    {
        using var harness = new IsoHarness();
        harness.SpeedUpTurnSystem();
        var turn = harness.Turn;
        harness.Tap(Keys.Enter);
        harness.Frames(2);
        Assert.Equal("ChoosingAction", StepOf(turn));
        Assert.True(Prop<bool>(turn, "ShowActionButtons"));
        Assert.True((bool)Call(turn, "TryChooseAttack")! == false); // Ranger starts out of range
        Assert.Equal("ChoosingAction", StepOf(turn));
    }

    [Fact]
    public void MouseClicks_IsoCellAndWaitButton_DriveTheSameTurnFlow()
    {
        using var harness = new IsoHarness();
        harness.SpeedUpTurnSystem();
        var turn = harness.Turn;
        var map = harness.Scene.SceneMaps[0];
        var viewport = new Viewport(0, 0, 1280, 720);
        var camera = harness.Scene.ActiveCamera;

        var targetCell = MapGridMath.CellToWorld(MapGridType.Isometric, 2, 5, map.TileSize, map.TileSize)
                         + new Vector2(map.TileSize * 0.5f) + map.Origin;
        var clickPoint = camera.WorldToScreen(targetCell, viewport);
        harness.Input.Mouse = clickPoint;
        harness.Input.LeftDown = true;
        harness.Frames(2);
        harness.Input.LeftDown = false;
        harness.Frames(24);

        var ranger = harness.Scene.Entities.FindByName("Ranger")!;
        var unit = ranger.Components.Values.First(c => c.GetType().Name == "TacticalUnit");
        Assert.Equal(2, UnitX(unit));
        Assert.Equal(5, UnitY(unit));
        Assert.Equal("ChoosingAction", StepOf(turn));

        // Click the Wait button in the HUD action bar.
        harness.Input.Mouse = new Vector2(788f, 685f);
        harness.Input.LeftDown = true;
        harness.Frames(2);
        harness.Input.LeftDown = false;
        harness.Frames(2);
        Assert.Equal("EnemyPhase", PhaseOf(turn));
    }

    [Fact]
    public void FullEncounter_IsWinnable_ByAutoPlayer_AndCanRestart()
    {
        using var harness = new IsoHarness();
        harness.SpeedUpTurnSystem();
        var turn = harness.Turn;

        var guard = 0;
        while (PhaseOf(turn) != "Victory" && PhaseOf(turn) != "Defeat" && guard++ < 4000)
        {
            if (PhaseOf(turn) == "PlayerPhase" &&
                (StepOf(turn) == "SelectingMove" || StepOf(turn) == "ChoosingAction" || StepOf(turn) == "SelectingTarget"))
            {
                Call(turn, "AutoPlayPlayerTurn");
            }
            harness.Frames(2);
        }

        Assert.True(guard < 4000, "Encounter did not resolve in the step budget");
        Assert.Equal("Victory", PhaseOf(turn));
        Assert.Equal("BattleOver", StepOf(turn));
        Assert.All(UnitObjects(turn).Where(u => !Prop<bool>(u, "IsPlayer")), u => Assert.False(Prop<bool>(u, "IsAlive")));
        Assert.True(Prop<int>(turn, "AttacksResolved") >= 4);
        Assert.True(Prop<int>(turn, "Round") >= 2);
        Assert.NotEmpty(Prop<string>(turn, "LastEventMessage"));

        harness.Frames(3);
        var scene = harness.Scene;
        Assert.Equal("VICTORY", scene.Entities.FindByName("Hud_EndTitle")!.GetComponent<LabelComponent>()!.Text);
        Assert.True(scene.Entities.FindByName("Hud_EndTitle")!.GetComponent<TransformComponent>()!.ScaleX > 0.5f);
        Assert.Equal("VICTORY", scene.Entities.FindByName("Hud_PhaseLabel")!.GetComponent<LabelComponent>()!.Text);
        Assert.Contains("raiders slain", scene.Entities.FindByName("Hud_EndStats")!.GetComponent<LabelComponent>()!.Text);

        // ENTER on the battle-over overlay restarts the same encounter in place.
        harness.Tap(Keys.Enter);
        harness.Frames(3);
        Assert.Equal("PlayerPhase", PhaseOf(turn));
        Assert.Equal(1, Prop<int>(turn, "Round"));
        Assert.Equal("Ranger", UnitName(ActiveUnit(turn)));
        Assert.All(UnitObjects(turn), u => Assert.True(Prop<bool>(u, "IsAlive")));
        Assert.Equal(30, UnitHp(UnitObjects(turn).First(u => UnitName(u) == "Warden")));
        Assert.Equal(0, Prop<int>(turn, "AttacksResolved"));
        Assert.Equal(0f, scene.Entities.FindByName("Hud_EndTitle")!.GetComponent<TransformComponent>()!.ScaleX);
    }

    [Fact]
    public void FogOverlay_WaterGlint_UseShaders_AndNoSelectionRingSpriteExists()
    {
        using var harness = new IsoHarness();
        var scene = harness.Scene;
        var fog = scene.Entities.FindByName("FogOverlay")!;
        var fogShader = fog.GetComponent<ShaderComponent>()!;
        Assert.Equal("fog_of_war", fogShader.EffectPath);
        var glint = scene.Entities.FindByName("WaterGlint")!;
        Assert.Equal("water_shimmer", glint.GetComponent<ShaderComponent>()!.EffectPath);
        // The cursor highlight is drawn directly from line segments by
        // TurnSystem.Render; there is no world-space ring sprite that could
        // leave a second box around the selected tile/unit.
        Assert.Null(scene.Entities.FindByName("SelectionRing"));

        // Find the template's FogOfWarSystem through the gameplay assembly type.
        var fogType = GameplayAssembly().GetType("FogOfWarSystem")!;
        var fogInstance = harness.Scene.Systems.GetSystem(fogType);
        Assert.NotNull(fogInstance);
        Assert.True(Prop<bool>(fogInstance!, "HasOverlay"));
        Assert.Equal("fog_of_war", Prop<string>(fogInstance!, "OverlayEffectPath"));
        Assert.True(Prop<int>(fogInstance!, "ExploredCellCount") > 0);

        var root = ProjectRoot();
        var fogFx = File.ReadAllText(Path.Combine(root, "Content", "Assets", "Effects", "fog_of_war.fx"));
        Assert.Contains("FogMask", fogFx);
        Assert.Contains("EngineTime", fogFx);
        Assert.Contains("SpriteDrawing", fogFx);
        Assert.DoesNotContain("FogMask", File.ReadAllText(Path.Combine(root, "Content", "Assets", "Scenes", "SunderedBridge.scene")));
        Assert.Contains("EngineTime", File.ReadAllText(Path.Combine(root, "Content", "Assets", "Effects", "water_shimmer.fx")));
        // selection_pulse.fx stays as an optional effect sample.
        Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Effects", "selection_pulse.fx")));
    }

    [Fact]
    public void Hud_IsDrivenByTurnSystem_WithKenneyFonts_AndPolishText()
    {
        using var harness = new IsoHarness();
        harness.SpeedUpTurnSystem();
        var scene = harness.Scene;
        var canvas = scene.Entities.FindByName("HUDCanvas")!;
        var ui = canvas.GetComponent<UICanvasComponent>()!;
        Assert.Equal(UISpace.Screen, ui.Space);
        Assert.Contains(canvas.Components.Values, c => c.GetType().Name == "TacticalHud");

        harness.Frames(3);
        Assert.Equal("PLAYER PHASE", scene.Entities.FindByName("Hud_PhaseLabel")!.GetComponent<LabelComponent>()!.Text);
        Assert.Contains("ROUND 1", scene.Entities.FindByName("Hud_RoundLabel")!.GetComponent<LabelComponent>()!.Text);
        Assert.Equal("Ranger", scene.Entities.FindByName("Hud_TurnName0")!.GetComponent<LabelComponent>()!.Text);
        Assert.Equal("Squad  |  INIT 11", scene.Entities.FindByName("Hud_TurnMeta0")!.GetComponent<LabelComponent>()!.Text);
        Assert.False(string.IsNullOrWhiteSpace(scene.Entities.FindByName("Hud_PromptLabel")!.GetComponent<LabelComponent>()!.Text));
        Assert.Equal("Kenney Future", scene.Entities.FindByName("Hud_PromptLabel")!.GetComponent<LabelComponent>()!.FontAssetPath);
        Assert.Equal("Kenney Blocks", scene.Entities.FindByName("Hud_Title")!.GetComponent<LabelComponent>()!.FontAssetPath);
        Assert.Equal("EMBERWATCH", scene.Entities.FindByName("Hud_Title")!.GetComponent<LabelComponent>()!.Text);

        // End overlay stays hidden during play.
        var endTitle = scene.Entities.FindByName("Hud_EndTitle")!;
        Assert.Equal(0f, endTitle.GetComponent<TransformComponent>()!.ScaleX);

        // Roster cards show live HP and highlight the active unit.
        Assert.Contains("30/30", scene.Entities.FindByName("Hud_SquadHpText0")!.GetComponent<LabelComponent>()!.Text);
        var activeMarker = scene.Entities.FindByName("Hud_SquadMarker1")!;
        Assert.True(activeMarker.GetComponent<TransformComponent>()!.ScaleX > 0.5f);

        // Regression: SliceIndex's setter re-arms the sprite load pass even for
        // the same value. Re-assigning portrait slices every frame made the HUD
        // dirty the content-load version continuously (texture reload churn that
        // could corrupt sprites); steady-state frames must stay quiet.
        harness.Frames(6);
        var loadVersion = scene.Systems.ContentLoadVersion;
        harness.Frames(12);
        Assert.Equal(loadVersion, scene.Systems.ContentLoadVersion);
    }

    [Fact]
    public void Camera_TargetsFixedTacticalLayout()
    {
        using var harness = new IsoHarness();
        var camera = harness.Scene.Entities.FindByName("Camera")!.GetComponent<GameCameraComponent>()!;
        Assert.True(camera.IsPrimary);
        Assert.InRange(camera.Zoom, 0.60f, 0.64f);
        Assert.Equal(96f, harness.Scene.Entities.FindByName("Camera")!.GetComponent<TransformComponent>()!.X, 2);
        Assert.Equal(430f, harness.Scene.Entities.FindByName("Camera")!.GetComponent<TransformComponent>()!.Y, 2);
    }

    [Fact]
    public void Assets_Audio_Fonts_AndLicenses_ArePresent()
    {
        var root = ProjectRoot();
        var assets = Path.Combine(root, "Content", "Assets");
        foreach (var tex in new[]
                 {
                     "iso_tiles", "units", "portraits", "fx_white", "fx_ring", "water_glint",
                     "ui_topbar", "ui_panel_left", "ui_panel_right", "ui_actionbar", "ui_card", "ui_card_small",
                     "ui_card_active", "ui_card_dead", "ui_card_small_active",
                     "ui_hp_bg", "ui_hp_fill", "ui_hp_fill_warn", "ui_hp_fill_low",
                     "ui_button_attack", "ui_button_wait", "ui_toast",
                     "ui_overlay_dim", "ui_end_panel", "ui_marker", "prop_tree", "prop_arch",
                 })
            Assert.True(File.Exists(Path.Combine(assets, "Textures", tex + ".png")), $"Missing texture {tex}.png");

        foreach (var sheet in new[] { "iso_tiles", "units", "portraits" })
            Assert.True(File.Exists(Path.Combine(assets, "Spritesheets", sheet + ".sprsheet")), $"Missing spritesheet {sheet}");

        foreach (var fx in new[] { "fog_of_war", "water_shimmer", "selection_pulse" })
            Assert.True(File.Exists(Path.Combine(assets, "Effects", fx + ".fx")), $"Missing effect {fx}.fx");

        foreach (var font in new[] { "Kenney Future.ttf", "Kenney Blocks.ttf" })
            Assert.True(File.Exists(Path.Combine(assets, "Fonts", font)), $"Missing font {font}");

        foreach (var sound in new[]
                 {
                     "music_loop", "sfx_select", "sfx_move", "sfx_slash", "sfx_arrow", "sfx_fire",
                     "sfx_hit", "sfx_death", "sfx_turn", "sfx_victory", "sfx_defeat",
                 })
            Assert.True(File.Exists(Path.Combine(assets, "Audio", sound + ".wav")), $"Missing audio {sound}.wav");

        var credits = File.ReadAllText(Path.Combine(root, "CREDITS.md"));
        Assert.Contains("CC0", credits);
        Assert.Contains("Sketch Town", credits);
        Assert.Contains("Kenney Fonts", credits);

        var licenses = Directory.GetFiles(Path.Combine(root, "Licenses"), "*.txt");
        Assert.NotEmpty(licenses);
        Assert.Contains(licenses, p => Path.GetFileName(p).Contains("sketch-town", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(licenses, p => Path.GetFileName(p).Contains("kenney-fonts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(licenses, p => Path.GetFileName(p).Contains("synthesized-audio", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(licenses, p => Path.GetFileName(p).Contains("generated-assets", StringComparison.OrdinalIgnoreCase));
    }
}
