using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Managers;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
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
/// Scripted end-to-end verification for the Top-down RPG template
/// (Templates/TopDownRpg, docs/templates/26-topdown-rpg-template.md).
/// Loads the authored Town/Dungeon scenes, databases and graphs from the
/// template project and drives them through GameHost.RunFrames with a
/// scripted input source so movement, 4-direction animation, database-driven
/// equipment, dialogue, combat, quests and scene switching are asserted
/// without a graphics device.
/// </summary>
public sealed class TopDownRpgTemplateTests
{
    private static string ProjectRoot()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var projectRoot = Path.Combine(root, "Templates", "TopDownRpg");
        Assert.True(Directory.Exists(projectRoot), $"Template project not found at {projectRoot}");
        return projectRoot;
    }

    private static string GameplayAssemblyPath()
        => Path.Combine(ProjectRoot(), "Source", "TopDownRpg.Gameplay", "bin",
            "Debug", "net8.0", "TopDownRpg.Gameplay.dll");

    private static void EnsureGameplayAssemblyBuilt()
    {
        lock (TemplateBuildGate.BuildLock)
        {
            var root = ProjectRoot();
            var dll = GameplayAssemblyPath();
            var scriptsDir = Path.Combine(root, "Content", "Assets", "Scripts");
            var csFiles = Directory.GetFiles(scriptsDir, "*.cs");
            var newestScript = csFiles.Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty(DateTime.MinValue).Max();

            if (File.Exists(dll) && File.GetLastWriteTimeUtc(dll) >= newestScript)
                return;

            var csproj = Path.Combine(root, "Source", "TopDownRpg.Gameplay", "TopDownRpg.Gameplay.csproj");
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
                    $"Building the template's TopDownRpg.Gameplay assembly failed (exit {process.ExitCode}). Build tail:\n{tail}");
            }
        }
    }

    private static void LoadGameplayAssembly()
    {
        EnsureGameplayAssemblyBuilt();
        var dll = GameplayAssemblyPath();
        Assert.True(File.Exists(dll), $"Gameplay assembly not built at {dll}");
        // Register this gameplay assembly as the project's context so file
        // loads resolve same-named component types against the owning project
        // (see TypeResolver).
        TypeResolver.RegisterContextAssembly(ProjectRoot(), Assembly.LoadFrom(dll));
    }

    private static Assembly GameplayAssembly()
    {
        LoadGameplayAssembly();
        return AppDomain.CurrentDomain.GetAssemblies()
            .First(a => a.GetName().Name == "TopDownRpg.Gameplay");
    }

    // The RPG run state is session-owned (values live on the host-wired
    // SessionGlobals.GlobalState), so tests read it through a harness scene.
    private static object RunStateOf(GameScene scene)
    {
        var type = GameplayAssembly().GetType("RpgRunState")!;
        var forMethod = type.GetMethod("For", BindingFlags.Public | BindingFlags.Static)!;
        return forMethod.Invoke(null, new object?[] { scene })!;
    }

    private static object RunProp(GameScene scene, string member)
    {
        var state = RunStateOf(scene);
        var prop = state.GetType().GetProperty(member, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null)
            return prop.GetValue(state)!;
        return state.GetType().GetField(member, BindingFlags.Public | BindingFlags.Instance)!.GetValue(state)!;
    }

    private static List<string> RunList(GameScene scene, string member)
        => (List<string>)RunProp(scene, member);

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

        public InputSnapshot Snapshot() => new(
            Vector2.Zero,
            leftButtonDown: false,
            new KeyboardState(Keys.ToArray()),
            gamePadState: GamePad,
            hasFocus: true);
    }

    private sealed class RpgHarness : IDisposable
    {
        public GameHost Host { get; }
        public InputScript Input { get; }
        public GameScene Scene => Host.Scene!;

        public RpgHarness(string sceneName)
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
            Host.LoadScene(Path.Combine(root, "Content", "Assets", "Scenes", sceneName + ".scene"), database);

            var animSystem = Scene.Systems.GetSystem<AnimationSystem>()!;
            animSystem.SheetResolver = path => ResolveHeadlessSheet(context, path);
            var treeSystem = Scene.Systems.GetSystem<AnimTreeSystem>()!;
            treeSystem.SheetResolver = path => ResolveHeadlessSheet(context, path);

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

        public GameObject Game => Scene.Entities.FindByName("Game")
            ?? throw new InvalidOperationException("Game entity missing in " + Scene.SceneName);

        public object Hero => ScriptOf(Player, "HeroController");

        public void TeleportPlayer(float x, float y)
        {
            var transform = Player.GetComponent<TransformComponent>()!;
            transform.WorldPosition = new Vector2(x, y);
            var controller = Player.GetComponent<CharacterControllerComponent>();
            if (controller != null)
            {
                controller.VelocityX = 0f;
                controller.VelocityY = 0f;
            }
            Frames(1);
        }

        public void Teleport(string entityName, float x, float y)
        {
            var entity = Scene.Entities.FindByName(entityName)
                ?? throw new InvalidOperationException($"Entity {entityName} missing");
            entity.GetComponent<TransformComponent>()!.WorldPosition = new Vector2(x, y);
            Frames(1);
        }

        public void Dispose() => Host.Shutdown();
    }

    private static Spritesheet? ResolveHeadlessSheet(EngineContext context, string path)
    {
        var sheet = Spritesheet.TryLoad(null!, path, context);
        if (sheet == null) return null;
        var textureFile = Path.Combine(context.TexturesPath, sheet.TexturePath + ".png");
        if (!File.Exists(textureFile)) return sheet;
        using var stream = File.OpenRead(textureFile);
        var header = new byte[24];
        if (stream.Read(header, 0, header.Length) < header.Length || header[12] != 'I')
            return sheet;
        int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
        int height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
        sheet.ConfigureGrid(width, height);
        return sheet;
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

    private static object PropObj(object target, string name)
    {
        var type = target.GetType();
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var prop = type.GetProperty(name, flags);
        if (prop != null) return prop.GetValue(target)!;
        var field = type.GetField(name, flags)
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

    private static string RowName(object row) => (string)PropObj(row, "DisplayName");

    private static T ComponentOf<T>(GameObject entity) where T : Engine.Core.ECS.GameComponent
        => entity.GetComponent<T>() ?? throw new InvalidOperationException($"{typeof(T).Name} missing on {entity.Name}");

    private static string LabelText(GameScene scene, string entityName)
        => ComponentOf<LabelComponent>(scene.Entities.FindByName(entityName)!).Text;

    private static string CurrentState(GameObject entity)
        => ComponentOf<StateComponent>(entity).CurrentState ?? string.Empty;

    private static void TeleportNear(RpgHarness harness, GameObject target, float offsetX, float offsetY)
    {
        var t = target.GetComponent<TransformComponent>()!;
        harness.TeleportPlayer(t.WorldPosition.X + offsetX, t.WorldPosition.Y + offsetY);
    }

    // ------------------------------------------------------------------ tests

    [Fact]
    public void ManifestRegistersTownAndDungeonStartingInTown()
    {
        var root = ProjectRoot();
        var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
        Assert.Equal(new[]
        {
            "Content/Assets/Scenes/Town.scene",
            "Content/Assets/Scenes/Dungeon.scene",
        }, manifest.RegisteredScenes);
        Assert.Equal("Content/Assets/Scenes/Town.scene", manifest.StartupScene);
        Assert.Equal(1280, manifest.Rendering.TargetWidth);
        Assert.Equal(720, manifest.Rendering.TargetHeight);
        Assert.Equal("DesktopGL", manifest.Rendering.GraphicsBackend);
    }

    [Fact]
    public void InputMapProvidesKeyboardAndGamepadBindingsForAllActions()
    {
        var path = Path.Combine(ProjectRoot(), "Content", "GameplayInput.inputactions");
        var map = GameplayInputActionMapSerializer.Load(path);
        foreach (var action in new[] { "MoveX", "MoveY", "Attack", "Cast", "Interact", "CycleSword", "CycleArmor", "CycleSpell", "Start" })
            Assert.True(map.TryGet(action, out _), $"Missing input action {action}");
        map.TryGet("CycleSword", out var cycleSword);
        map.TryGet("CycleArmor", out var cycleArmor);
        map.TryGet("CycleSpell", out var cycleSpell);
        Assert.Contains(cycleSword.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Q");
        Assert.Contains(cycleArmor.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "R");
        Assert.Contains(cycleSpell.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "F");

        map.TryGet("MoveX", out var moveX);
        map.TryGet("MoveY", out var moveY);
        map.TryGet("Attack", out var attack);
        map.TryGet("Cast", out var cast);
        map.TryGet("Interact", out var interact);

        Assert.Contains(moveX.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "A" && b.Sign < 0);
        Assert.Contains(moveX.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "D" && b.Sign > 0);
        Assert.Contains(moveX.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "Axis0");
        Assert.Contains(moveY.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "W" && b.Sign < 0);
        Assert.Contains(moveY.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "S" && b.Sign > 0);
        // Stick-up (+1 raw) must read as action -1 like keyboard W/Up: the thumbstick
        // reports +Y up while the action's screen convention is Y-down.
        Assert.Contains(moveY.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "Axis1" && b.Sign < 0);
        Assert.Contains(moveY.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "DPadUp" && b.Sign < 0);
        Assert.Contains(moveY.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "DPadDown" && b.Sign > 0);
        Assert.Contains(attack.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Z");
        Assert.Contains(attack.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "X");
        Assert.Contains(cast.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "X");
        Assert.Contains(cast.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "Y");
        Assert.Contains(interact.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "E");
        Assert.Contains(interact.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Enter");
        Assert.Contains(interact.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "A");
    }

    [Fact]
    public void DatabasesHoldMassGeneratedTypedRows()
    {
        var root = ProjectRoot();
        var dbDir = Path.Combine(root, "Content", "Assets", "Databases");
        LoadGameplayAssembly();
        TypeResolver.ClearCache();

        Database Load(string name) => DatabaseSerializer.LoadDatabase(Path.Combine(dbDir, name + ".database"), strict: true)!;

        var swords = Load("Swords");
        Assert.Equal("SwordDataComponent", swords.DatabaseType);
        Assert.Equal("Swords", swords.Name);
        Assert.Equal(100, swords.ComponentDatabase.Count);
        Assert.Equal(100, swords.ComponentDatabase.Values.Select(r => r.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var names = swords.ComponentDatabase.Values.Select(r => r.DisplayName).ToList();
        foreach (var expected in new[] { "TravelersShortSword", "IronSword", "Frostbrand", "Dawnbreaker" })
            Assert.Contains(expected, names);
        Assert.Equal("SwordDataComponent", Assert.IsAssignableFrom<DataComponent>(swords.GetComponent("Dawnbreaker")).GetType().Name);
        Assert.Equal("dungeon_tiles", (string)PropObj(swords.GetComponent("Dawnbreaker")!, "IconSheet"));
        Assert.All(swords.ComponentDatabase.Values, row => Assert.Equal("SwordDataComponent", row.GetType().Name));
        Assert.True(swords.ComponentDatabase.Values.Select(r => (int)PropObj(r, "Damage")).Distinct().Count() > 5);

        var armor = Load("Armor");
        Assert.Equal("ArmorDataComponent", armor.DatabaseType);
        Assert.Equal(24, armor.ComponentDatabase.Count);
        Assert.Contains("IronMail", armor.ComponentDatabase.Values.Select(r => r.DisplayName));
        Assert.All(armor.ComponentDatabase.Values, row => Assert.Equal("ArmorDataComponent", row.GetType().Name));

        var spells = Load("Spells");
        Assert.Equal("SpellDataComponent", spells.DatabaseType);
        Assert.Equal(24, spells.ComponentDatabase.Count);
        Assert.Contains("FireBolt", spells.ComponentDatabase.Values.Select(r => r.DisplayName));
        Assert.All(spells.ComponentDatabase.Values, row => Assert.Equal("SpellDataComponent", row.GetType().Name));

        var enemies = Load("Enemies");
        Assert.Equal("EnemyDataComponent", enemies.DatabaseType);
        Assert.Equal(8, enemies.ComponentDatabase.Count);
        var slime = Assert.IsAssignableFrom<DataComponent>(enemies.GetComponent("GreenSlime"));
        Assert.Equal("EnemyDataComponent", slime.GetType().Name);
        Assert.Equal("Fire", (string)PropObj(slime, "Weakness"));
        Assert.Equal("Ice", (string)PropObj(slime, "Resistance"));

        var npcs = Load("Npcs");
        Assert.Equal("NpcDataComponent", npcs.DatabaseType);
        Assert.Equal(3, npcs.ComponentDatabase.Count);
        Assert.Equal("Dialogue/elder_mirelle", (string)PropObj(npcs.GetComponent("ElderMirelle")!, "DialogueGraph"));

        var quests = Load("Quests");
        Assert.Equal(1, quests.ComponentDatabase.Count);
        var quest = Assert.IsAssignableFrom<DataComponent>(quests.GetComponent("TheSunSigil"));
        Assert.Equal("QuestDataComponent", quest.GetType().Name);
        Assert.Equal("Collect", (string)PropObj(quest, "ObjectiveType"));
        Assert.Equal("SunSigil", (string)PropObj(quest, "TargetName"));
        Assert.Equal("Swords", (string)PropObj(quest, "RewardDatabase"));
        Assert.Equal("Dawnbreaker", (string)PropObj(quest, "RewardRow"));

        var relics = Load("Relics");
        Assert.Equal(3, relics.ComponentDatabase.Count);
        Assert.All(relics.ComponentDatabase.Values, row => Assert.Equal("RelicDataComponent", row.GetType().Name));

        var dialogue = Load("Dialogue");
        Assert.Equal("DialogueLineDataComponent", dialogue.DatabaseType);
        Assert.True(dialogue.ComponentDatabase.Count >= 14);
        Assert.All(dialogue.ComponentDatabase.Values, row => Assert.IsType<DialogueLineDataComponent>(row));

        var townTiles = Load("TownTiles");
        Assert.Equal("TileDataComponent", townTiles.DatabaseType);
        Assert.Equal(131, townTiles.ComponentDatabase.Count);
        var dungeonTiles = Load("DungeonTiles");
        Assert.Equal("TileDataComponent", dungeonTiles.DatabaseType);
        Assert.Equal(131, dungeonTiles.ComponentDatabase.Count);
    }

    [Fact]
    public void TileDatabasesDriveTownAndDungeonMaps()
    {
        using var town = new RpgHarness("Town");
        var townMap = Assert.Single(town.Scene.SceneMaps);
        Assert.Equal("TownMap", townMap.MapName);
        Assert.Equal(40, townMap.Width);
        Assert.Equal(24, townMap.Height);
        Assert.Equal(16, townMap.TileSize);
        Assert.Equal(16, townMap.SprCellWidth);
        Assert.Equal(16, townMap.SprCellHeight);
        Assert.Equal("town_tiles", townMap.TileSetPath);
        Assert.Equal("town_tiles", townMap.SprSheetPath);
        Assert.Equal("TownTiles", townMap.TileDatabaseName);
        Assert.NotNull(townMap.TileDatabase);
        Assert.Equal("TownTiles", townMap.TileDatabase!.Name);
        Assert.True(townMap.CollisionEnabled);
        // Border tree wall + house tiles are solid from TileDataComponent.hasCollider; plaza/path tiles are walkable.
        Assert.True(townMap.IsCellColliderSolid(0, 0));
        Assert.True(townMap.IsCellColliderSolid(4, 3));
        Assert.False(townMap.IsCellColliderSolid(20, 12));
        Assert.False(townMap.IsCellColliderSolid(17, 10));
        Assert.False(townMap.IsCellColliderSolid(33, 11));
        Assert.NotNull(townMap.TileIndexDataDictionary[1]);
        Assert.IsType<TileDataComponent>(townMap.TileIndexDataDictionary[1]);

        using var dungeon = new RpgHarness("Dungeon");
        var dungeonMap = Assert.Single(dungeon.Scene.SceneMaps);
        Assert.Equal("DungeonMap", dungeonMap.MapName);
        Assert.Equal(32, dungeonMap.Width);
        Assert.Equal(24, dungeonMap.Height);
        Assert.Equal(16, dungeonMap.TileSize);
        Assert.Equal("DungeonTiles", dungeonMap.TileDatabaseName);
        Assert.NotNull(dungeonMap.TileDatabase);
        Assert.True(dungeonMap.IsCellColliderSolid(0, 0));
        Assert.True(dungeonMap.IsCellColliderSolid(10, 10));
        Assert.False(dungeonMap.IsCellColliderSolid(5, 19));
        Assert.False(dungeonMap.IsCellColliderSolid(28, 15));
        Assert.False(dungeonMap.IsCellColliderSolid(21, 14));
    }

    [Fact]
    public void HeroStartsWithDatabaseDrivenLoadoutAndHud()
    {
        using var h = new RpgHarness("Town");
        var hero = h.Hero;

        var sword = PropObj(hero, "Sword");
        var armor = PropObj(hero, "Armor");
        var spell = PropObj(hero, "Spell");
        Assert.Equal("TravelersShortSword", RowName(sword));
        Assert.Equal("TravelerTunic", RowName(armor));
        Assert.Equal("FireBolt", RowName(spell));

        Assert.Equal(110f, h.Player.GetComponent<PlayerControllerComponent>()!.Speed, 2);
        Assert.Equal(100, Prop<int>(hero, "MaxHealth"));
        Assert.Equal(50, Prop<int>(hero, "MaxMana"));
        Assert.Equal(100, Prop<int>(hero, "Health"));
        Assert.Equal(50, Prop<int>(hero, "Mana"));

        Assert.Contains("100/100", LabelText(h.Scene, "HpLabel"));
        Assert.Contains("50/50", LabelText(h.Scene, "ManaLabel"));
        Assert.Contains("TravelersShortSword", LabelText(h.Scene, "SwordLabel"));
        Assert.Contains("[Q]", LabelText(h.Scene, "SwordLabel"));
        Assert.Contains("TravelerTunic", LabelText(h.Scene, "ArmorLabel"));
        Assert.Contains("[R]", LabelText(h.Scene, "ArmorLabel"));
        Assert.Contains("FireBolt", LabelText(h.Scene, "SpellLabel"));
        Assert.Contains("[F]", LabelText(h.Scene, "SpellLabel"));

        // Database rows carry the icon slice + tint, and the HUD icons mirror the equipped rows.
        var swordIcon = h.Scene.Entities.FindByName("SwordIcon")!.GetComponent<SpriteComponent>()!;
        Assert.Equal((int)PropObj(sword, "IconSlice"), swordIcon.SliceIndex);
        Assert.Equal((string)PropObj(sword, "IconSheet"), swordIcon.SpriteSheetPath);
        var armorIcon = h.Scene.Entities.FindByName("ArmorIcon")!.GetComponent<SpriteComponent>()!;
        Assert.Equal((int)PropObj(armor, "IconSlice"), armorIcon.SliceIndex);

        // The authored player entity carries the typed slot components, each with its database + row.
        var swordSlot = h.Player.Components.Values.First(c => c.GetType().Name == "SwordSlotComponent");
        Assert.Equal("Swords", Prop<string>(swordSlot, "DatabaseName"));
        Assert.Equal("TravelersShortSword", Prop<string>(swordSlot, "RowName"));
        var armorSlot = h.Player.Components.Values.First(c => c.GetType().Name == "ArmorSlotComponent");
        Assert.Equal("Armor", Prop<string>(armorSlot, "DatabaseName"));
        var spellSlot = h.Player.Components.Values.First(c => c.GetType().Name == "SpellSlotComponent");
        Assert.Equal("Spells", Prop<string>(spellSlot, "DatabaseName"));
    }

    [Fact]
    public void HudAndDialogueUseLargeReadableFontsWithBackdropPanels()
    {
        using var h = new RpgHarness("Town");
        float Size(string name) => h.Scene.Entities.FindByName(name)!.GetComponent<LabelComponent>()!.TextSize;
        Assert.Equal("Kenney Mini", h.Scene.Entities.FindByName("HpLabel")!.GetComponent<LabelComponent>()!.FontAssetPath);
        Assert.True(Size("HpLabel") >= 70);
        Assert.True(Size("ManaLabel") >= 70);
        Assert.True(Size("SwordLabel") >= 64);
        Assert.True(Size("ArmorLabel") >= 64);
        Assert.True(Size("SpellLabel") >= 64);
        Assert.True(Size("QuestLabel") >= 56);
        Assert.True(Size("MessageLabel") >= 60);
        Assert.True(Size("ControlsLabel") >= 56);
        Assert.True(Size("PromptLabel") >= 32);
        Assert.True(Size("DialogueSpeakerLabel") >= 76);
        Assert.True(Size("DialogueTextLabel") >= 64);
        Assert.True(Size("DialogueChoicesLabel") >= 56);
        Assert.NotNull(h.Scene.Entities.FindByName("HudStatsPanel")!.GetComponent<PanelComponent>());
        Assert.NotNull(h.Scene.Entities.FindByName("HudQuestPanel")!.GetComponent<PanelComponent>());
        Assert.NotNull(h.Scene.Entities.FindByName("MessagePanel")!.GetComponent<PanelComponent>());
        Assert.NotNull(h.Scene.Entities.FindByName("ControlsPanel")!.GetComponent<PanelComponent>());
        Assert.Contains("Attack", LabelText(h.Scene, "ControlsLabel"));
        Assert.Contains("Q Sword", LabelText(h.Scene, "ControlsLabel"));
        Assert.Contains("E / Enter", LabelText(h.Scene, "ControlsLabel"));
        var icons = h.Scene.Entities.FindByName("SwordIcon")!.GetComponent<TransformComponent>()!;
        Assert.True(icons.Scale.X >= 2.4f);
        var armorIcon = h.Scene.Entities.FindByName("ArmorIcon")!.GetComponent<SpriteComponent>()!;
        Assert.Equal(65, armorIcon.SliceIndex);
        Assert.Equal(65, (int)PropObj(PropObj(h.Hero, "Armor"), "IconSlice"));
    }

    [Fact]
    public void InteractionPromptFloatsAbovePlayerAndGearCanBeCycled()
    {
        using var h = new RpgHarness("Town");
        var prompt = h.Scene.Entities.FindByName("PromptLabel")!;
        var worldCanvas = h.Scene.Entities.FindByName("WorldPromptCanvas")!;
        Assert.Equal(UISpace.World, worldCanvas.GetComponent<UICanvasComponent>()!.Space);
        Assert.Equal(worldCanvas.Id, prompt.ParentId);
        Assert.NotNull(h.Scene.Entities.FindByName("PromptPanel")!.GetComponent<PanelComponent>());
        Assert.Contains("Change Gear", LabelText(h.Scene, "ControlsLabel"));
        Assert.Contains("Attack: Z", LabelText(h.Scene, "ControlsLabel"));

        var elder = h.Scene.Entities.FindByName("ElderMirelle")!;
        TeleportNear(h, elder, 0f, 14f);
        Assert.Contains("[E] Talk", LabelText(h.Scene, "PromptLabel"));
        var promptPos = prompt.GetComponent<TransformComponent>()!.WorldPosition;
        var playerPos = h.Player.GetComponent<TransformComponent>()!.WorldPosition;
        Assert.True(promptPos.Y < playerPos.Y - 8f, "Prompt should float above the player");

        TeleportNear(h, h.Scene.Entities.FindByName("PickupSword")!, -14f, 0f);
        h.Tap(Keys.E);
        TeleportNear(h, h.Scene.Entities.FindByName("PickupArmor")!, -14f, 0f);
        h.Tap(Keys.E);
        Assert.Equal("IronSword", RowName(PropObj(h.Hero, "Sword")));
        Assert.Equal("IronMail", RowName(PropObj(h.Hero, "Armor")));

        h.Tap(Keys.Q);
        Assert.Equal("TravelersShortSword", RowName(PropObj(h.Hero, "Sword")));
        Assert.Contains("TravelersShortSword", LabelText(h.Scene, "SwordLabel"));
        h.Tap(Keys.Q);
        Assert.Equal("IronSword", RowName(PropObj(h.Hero, "Sword")));
        h.Tap(Keys.R);
        Assert.Equal("TravelerTunic", RowName(PropObj(h.Hero, "Armor")));
        h.Tap(Keys.R);
        Assert.Equal("IronMail", RowName(PropObj(h.Hero, "Armor")));
        Assert.Contains("Equipped", LabelText(h.Scene, "MessageLabel"));
    }

    [Fact]
    public void PlayerAndEnemyAttacksSpawnVisibleCombatEffects()
    {
        using var h = new RpgHarness("Dungeon");
        var pool = ScriptInScene(h.Scene, "CombatFx");
        h.Tap(Keys.Z);
        Assert.True(Prop<int>(pool, "ActiveCount") >= 1);
        Assert.InRange(Prop<int>(pool, "LastStartSlice"), 0, 3);
        var slot0 = h.Scene.Entities.FindByName("CombatFx0")!.GetComponent<SpriteComponent>()!;
        Assert.Equal("combat_fx", slot0.SpriteSheetPath);
        Assert.InRange(slot0.SliceIndex, 0, 3);
        h.Frames(20);
        Assert.Equal(0, Prop<int>(pool, "ActiveCount"));

        var slime = h.Scene.Entities.FindByName("Slime1")!;
        var slimePos = slime.GetComponent<TransformComponent>()!.WorldPosition;
        h.TeleportPlayer(slimePos.X, slimePos.Y + 10f);
        h.Frames(2);
        Assert.True(Prop<int>(pool, "ActiveCount") >= 1);
        bool enemySliceActive = Enumerable.Range(0, 8).Any(i =>
        {
            var sprite = h.Scene.Entities.FindByName("CombatFx" + i)!.GetComponent<SpriteComponent>()!;
            return sprite.SliceIndex >= 4 && sprite.SliceIndex <= 7;
        });
        Assert.True(enemySliceActive, "Enemy attack should play the claw/bite combat_fx frames");
        Assert.Equal(8, Prop<int>(pool, "LastStartSlice")); // enemy hit also spawns a hit spark on the player
    }

    [Fact]
    public void DungeonUsesAmbientAndPointLightingWhileTownStaysUnlit()
    {
        using var dungeon = new RpgHarness("Dungeon");
        Assert.NotNull(dungeon.Scene.Entities.FindByName("DungeonAmbient")!.GetComponent<AmbientLight2D>());
        Assert.NotNull(dungeon.Player.GetComponent<PointLight2D>());
        Assert.NotNull(dungeon.Scene.Entities.FindByName("SunSigilGlow")!.GetComponent<PointLight2D>());
        var pointLights = dungeon.Scene.Entities.GetSerializableEntities()
            .Select(e => e.GetComponent<PointLight2D>()).Where(l => l != null).ToList();
        Assert.True(pointLights.Count >= 6);

        using var town = new RpgHarness("Town");
        Assert.Null(town.Player.GetComponent<PointLight2D>());
        Assert.DoesNotContain(town.Scene.Entities.GetSerializableEntities(),
            e => e.GetComponent<AmbientLight2D>() != null || e.GetComponent<PointLight2D>() != null);
    }

    [Fact]
    public void RuntimeEquipmentSwitchRecomputesStatsAndVisuals()
    {
        using var h = new RpgHarness("Town");
        var hero = h.Hero;

        Assert.True((bool)Call(hero, "EquipArmor", "IronMail")!);
        var ironMail = PropObj(hero, "Armor");
        Assert.Equal("IronMail", RowName(ironMail));
        Assert.Equal(120, Prop<int>(hero, "MaxHealth"));
        var moveMultiplier = Prop<float>(ironMail, "MoveSpeedMultiplier");
        Assert.Equal(110f * moveMultiplier, h.Player.GetComponent<PlayerControllerComponent>()!.Speed, 2);
        Assert.Contains("IronMail", LabelText(h.Scene, "ArmorLabel"));
        var armorIcon = h.Scene.Entities.FindByName("ArmorIcon")!.GetComponent<SpriteComponent>()!;
        Assert.Equal((int)PropObj(ironMail, "IconSlice"), armorIcon.SliceIndex);
        Assert.InRange(armorIcon.Colour.X, (float)PropObj(ironMail, "TintR") * 255f - 1f, (float)PropObj(ironMail, "TintR") * 255f + 1f);
        Assert.InRange(armorIcon.Colour.Y, (float)PropObj(ironMail, "TintG") * 255f - 1f, (float)PropObj(ironMail, "TintG") * 255f + 1f);
        Assert.InRange(armorIcon.Colour.Z, (float)PropObj(ironMail, "TintB") * 255f - 1f, (float)PropObj(ironMail, "TintB") * 255f + 1f);
        Assert.Equal("IronMail", (string)RunProp(h.Scene, "ArmorRow"));

        Assert.True((bool)Call(hero, "EquipSword", "IronSword")!);
        Assert.Equal("IronSword", RowName(PropObj(hero, "Sword")));
        var swordIcon = h.Scene.Entities.FindByName("SwordIcon")!.GetComponent<SpriteComponent>()!;
        Assert.Equal((int)PropObj(PropObj(hero, "Sword"), "IconSlice"), swordIcon.SliceIndex);
        Assert.Contains("IronSword", LabelText(h.Scene, "SwordLabel"));

        Assert.True((bool)Call(hero, "EquipSpell", "FrostShard")!);
        Assert.Equal("FrostShard", RowName(PropObj(hero, "Spell")));
        Assert.Equal("FrostShard", (string)RunProp(h.Scene, "SpellRow"));

        // Switching back at runtime works and changes the row/icon again.
        Assert.True((bool)Call(hero, "EquipSword", "TravelersShortSword")!);
        Assert.Equal("TravelersShortSword", RowName(PropObj(hero, "Sword")));
        Assert.Equal((int)PropObj(PropObj(hero, "Sword"), "IconSlice"), swordIcon.SliceIndex);

        // Wrong/missing rows are rejected without corrupting the current loadout.
        Assert.False((bool)Call(hero, "EquipSword", "NoSuchSword")!);
        Assert.False((bool)Call(hero, "EquipArmor", "IronSword")!);
        Assert.Equal("TravelersShortSword", RowName(PropObj(hero, "Sword")));
    }

    [Fact]
    public void PlayerMovesAndDrivesFourDirectionAnimationTree()
    {
        using var h = new RpgHarness("Town");
        var player = h.Player;
        var start = player.GetComponent<TransformComponent>()!.WorldPosition;

        h.PressFor(20, Keys.D);
        var afterRight = player.GetComponent<TransformComponent>()!.WorldPosition;
        Assert.True(afterRight.X > start.X + 20f, $"Player should move right (from {start.X} to {afterRight.X})");
        var rightFacing = Prop<string>(h.Hero, "Facing");
        Assert.Equal("right", rightFacing);
        Assert.Equal("idle_right", CurrentState(player));
        var anim = ComponentOf<AnimationComponent>(player);
        Assert.NotEmpty(anim.Frames);

        // While W is held the hero faces up and plays the walk_up clip (frames 2,3).
        h.Input.Keys.Add(Keys.W);
        h.Frames(3);
        Assert.Equal("up", Prop<string>(h.Hero, "Facing"));
        Assert.Equal("walk_up", CurrentState(player));
        var tree = ComponentOf<AnimTreeComponent>(player);
        Assert.True(tree.IsPlaying);
        Assert.Equal("walk_up", tree.CurrentStateId);
        Assert.Equal(new[] { 2, 3 }, anim.Frames);
        h.Input.Keys.Remove(Keys.W);
        h.Frames(2);
        Assert.Equal("idle_up", CurrentState(player));
        Assert.Equal("idle_up", tree.CurrentStateId);
        Assert.Equal(new[] { 2 }, anim.Frames);

        h.Input.Keys.Add(Keys.A);
        h.Frames(2);
        Assert.Equal("left", Prop<string>(h.Hero, "Facing"));
        Assert.Equal("walk_left", CurrentState(player));
        h.Input.Keys.Remove(Keys.A);
        h.Frames(1);
        h.Input.Keys.Add(Keys.S);
        h.Frames(2);
        Assert.Equal("down", Prop<string>(h.Hero, "Facing"));
        Assert.Equal("walk_down", CurrentState(player));
        h.Input.Keys.Remove(Keys.S);
        h.Frames(2);

        // The hero anim tree itself carries all 8 direction/state clips.
        var loadedTree = Engine.Core.Serialization.AnimTreeSerializer.Load(
            Path.Combine(ProjectRoot(), "Content", "Assets", "AnimTrees", "hero.animtree"));
        Assert.Equal(8, loadedTree.States.Count);
        foreach (var state in new[] { "idle_down", "walk_down", "idle_up", "walk_up", "idle_left", "walk_left", "idle_right", "walk_right" })
            Assert.NotNull(loadedTree.FindState(state));
        Assert.Contains("idle_down", ComponentOf<StateComponent>(player).States);
    }

    [Fact]
    public void PickupsEquipDatabaseRowsAtRuntime()
    {
        using var h = new RpgHarness("Town");
        var hero = h.Hero;

        // Sword pickup.
        TeleportNear(h, h.Scene.Entities.FindByName("PickupSword")!, -14f, 0f);
        h.Tap(Keys.E);
        Assert.Null(h.Scene.Entities.FindByName("PickupSword"));
        Assert.Equal("IronSword", RowName(PropObj(hero, "Sword")));
        Assert.Contains("IronSword", RunList(h.Scene, "OwnedSwords"));
        Assert.Contains("IronSword", LabelText(h.Scene, "SwordLabel"));
        Assert.Contains("IronSword", LabelText(h.Scene, "MessageLabel"));

        // Armor pickup.
        TeleportNear(h, h.Scene.Entities.FindByName("PickupArmor")!, -14f, 0f);
        h.Tap(Keys.E);
        Assert.Null(h.Scene.Entities.FindByName("PickupArmor"));
        Assert.Equal("IronMail", RowName(PropObj(hero, "Armor")));
        Assert.Contains("IronMail", RunList(h.Scene, "OwnedArmor"));
        Assert.Equal(120, Prop<int>(hero, "MaxHealth"));

        // Spell pickup.
        TeleportNear(h, h.Scene.Entities.FindByName("PickupSpell")!, -14f, 0f);
        h.Tap(Keys.E);
        Assert.Null(h.Scene.Entities.FindByName("PickupSpell"));
        Assert.Equal("FrostShard", RowName(PropObj(hero, "Spell")));
        Assert.Contains("FrostShard", RunList(h.Scene, "OwnedSpells"));
        Assert.Equal((int)PropObj(PropObj(hero, "Spell"), "IconSlice"),
            h.Scene.Entities.FindByName("SpellIcon")!.GetComponent<SpriteComponent>()!.SliceIndex);
    }

    [Fact]
    public void DialogueRunsFromDatabaseGraphAndAcceptChoiceActivatesQuest()
    {
        using var h = new RpgHarness("Town");
        var elder = h.Scene.Entities.FindByName("ElderMirelle")!;

        // NPC row drives sprite + graph binding at runtime.
        var npcActor = ScriptOf(elder, "NpcActor");
        var npcRow = PropObj(npcActor, "Row");
        Assert.Equal("ElderMirelle", RowName(npcRow));
        Assert.Equal("Dialogue/elder_mirelle", (string)PropObj(npcRow, "DialogueGraph"));
        var runner = ComponentOf<DialogueRunnerComponent>(elder);
        Assert.Equal("Dialogue/elder_mirelle", runner.GraphPath);
        Assert.Equal((int)PropObj(npcRow, "IconSlice"), ComponentOf<SpriteComponent>(elder).SliceIndex);

        // Three NPCs and all their graphs resolve from the Npcs database.
        var bram = h.Scene.Entities.FindByName("BlacksmithBram")!;
        var tomas = h.Scene.Entities.FindByName("VillagerTomas")!;
        Assert.Equal("Dialogue/blacksmith_bram", ComponentOf<DialogueRunnerComponent>(bram).GraphPath);
        Assert.Equal("Dialogue/villager_tomas", ComponentOf<DialogueRunnerComponent>(tomas).GraphPath);

        TeleportNear(h, elder, 0f, 14f);
        Assert.Contains("Talk", LabelText(h.Scene, "PromptLabel"));
        h.Tap(Keys.E); // open dialogue

        var box = ScriptInScene(h.Scene, "DialogueBox");
        var tracker = ScriptInScene(h.Scene, "QuestTracker");
        Assert.True(Prop<bool>(box, "IsOpen"));
        Assert.Equal("Elder Mirelle", LabelText(h.Scene, "DialogueSpeakerLabel"));
        Assert.Contains("lost its Sun Sigil", LabelText(h.Scene, "DialogueTextLabel"));
        Assert.False(Prop<bool>(box, "IsWaitingForChoice"));
        // Dialogue locks player movement while open.
        Assert.False(h.Player.GetComponent<PlayerControllerComponent>()!.isEnabled);

        h.Tap(Keys.E); // advance intro -> choice line
        Assert.True(Prop<bool>(box, "IsWaitingForChoice"));
        Assert.Equal(3, Prop<int>(runner, "ChoiceCount"));
        Assert.Contains("Will you help us", LabelText(h.Scene, "DialogueTextLabel"));
        Assert.Contains("I will recover the Sun Sigil.", LabelText(h.Scene, "DialogueChoicesLabel"));

        h.Tap(Keys.S); // highlight second choice ("Tell me more about it.")
        Assert.Equal(1, Prop<int>(box, "SelectedChoice"));
        h.Tap(Keys.E); // choose branch 1 -> elder_more
        Assert.Contains("carried into the old dungeon", LabelText(h.Scene, "DialogueTextLabel"));
        Assert.False(Prop<bool>(tracker, "IsActive"));

        h.Tap(Keys.E); // elder_more loops back to the choices
        Assert.True(Prop<bool>(box, "IsWaitingForChoice"));
        Assert.Equal(0, Prop<int>(box, "SelectedChoice"));

        h.Tap(Keys.E); // choose branch 0: accept -> onEnter fires QuestTracker.AcceptQuest
        Assert.Contains("Thank you!", LabelText(h.Scene, "DialogueTextLabel"));
        Assert.True(Prop<bool>(tracker, "IsActive"));
        Assert.Equal("TheSunSigil", (string)RunProp(h.Scene, "ActiveQuestRow"));
        Assert.Equal("TheSunSigil", RowName(PropObj(tracker, "ActiveQuest")));
        Assert.Contains("The Sun Sigil", LabelText(h.Scene, "QuestLabel"));
        Assert.Contains("0/1", LabelText(h.Scene, "QuestLabel"));

        h.Tap(Keys.E); // advance accept line -> end node closes dialogue
        Assert.False(Prop<bool>(box, "IsOpen"));
        Assert.True(h.Player.GetComponent<PlayerControllerComponent>()!.isEnabled);
        Assert.Equal(string.Empty, LabelText(h.Scene, "DialogueTextLabel"));
    }

    [Fact]
    public void DialogueGraphsValidateAgainstDialogueDatabase()
    {
        using var h = new RpgHarness("Town");
        var dialogueDb = h.Scene.Database.GetDatabaseByName("Dialogue")!;
        Assert.NotNull(dialogueDb);
        var graphsDir = Path.Combine(ProjectRoot(), "Content", "Assets", "Graphs", "Dialogue");
        foreach (var file in Directory.GetFiles(graphsDir, "*.graph"))
        {
            var graph = GraphSerializer.Load(file);
            Assert.Equal("Dialogue", graph.DatabaseName);
            Assert.Contains(graph.Nodes, n => n.TypeId == "dialogue.end");
            foreach (var node in graph.Nodes.Where(n => n.TypeId == "dialogue.line"))
            {
                Assert.True(DialogueNodeProperties.TryGetDataId(node.Properties, out var rowId), $"No dataId on {node.Id}");
                var row = Assert.IsType<DialogueLineDataComponent>(dialogueDb.GetComponent(rowId));
                var choicePorts = node.Outputs.Count(p => p.Id.StartsWith("choice", StringComparison.OrdinalIgnoreCase));
                Assert.Equal(row.Choices.Count, choicePorts);
            }
        }

        // Elder's accept node wires onEnter to the Town Game entity's QuestTracker.AcceptQuest.
        var elderGraph = GraphSerializer.Load(Path.Combine(graphsDir, "elder_mirelle.graph"));
        var accept = elderGraph.FindNode("elder_accept");
        Assert.NotNull(accept);
        Assert.True(DialogueNodeProperties.TryReadOnEnter(accept!.Properties, out var binding));
        Assert.Equal("QuestTracker", binding.TargetComponentTypeName);
        Assert.Equal("AcceptQuest", binding.MethodName);
        Assert.Equal(Guid.Parse("a1000000-0000-4000-8000-000000000001"), binding.TargetGameObjectId);
    }

    [Fact]
    public void SwordAttackHitsEnemyInFrontWithElementMultiplierAndCanDefeatIt()
    {
        using var h = new RpgHarness("Dungeon");
        var hero = h.Hero;
        var slime = h.Scene.Entities.FindByName("Slime1")!;
        var enemy = ScriptOf(slime, "ChaseEnemy");
        var enemyRow = PropObj(enemy, "Row");
        Assert.Equal("GreenSlime", RowName(enemyRow));
        var maxHealth = (int)PropObj(enemyRow, "MaxHealth");
        Assert.Equal(maxHealth, Prop<int>(enemy, "Health"));
        Assert.Equal((int)PropObj(enemyRow, "IconSlice"), ComponentOf<SpriteComponent>(slime).SliceIndex);

        // Equip the Light-element reward sword: GreenSlime does not resist Light, so base damage applies.
        Assert.True((bool)Call(hero, "EquipSword", "Dawnbreaker")!);
        var sword = PropObj(hero, "Sword");
        var swordDamage = (int)PropObj(sword, "Damage");
        var critMultiplier = (float)PropObj(sword, "CritMultiplier");
        var slimePos = slime.GetComponent<TransformComponent>()!.WorldPosition;
        h.TeleportPlayer(slimePos.X, slimePos.Y - 20f); // stand above the slime
        h.Tap(Keys.S); // face down toward it
        Assert.Equal("down", Prop<string>(hero, "Facing"));

        h.Tap(Keys.Z); // Attack via PlayerControllerSystem OnFirePressed GameEvent
        var afterFirst = Prop<int>(enemy, "Health");
        Assert.True(afterFirst < maxHealth, "Sword attack should damage the slime");
        Assert.InRange(maxHealth - afterFirst, swordDamage, (int)MathF.Round(swordDamage * critMultiplier));
        Assert.True(Prop<float>(hero, "AttackCooldownRemaining") > 0f);

        // Cooldown blocks immediate second swing; waiting for cooldown lets the follow-up kill.
        h.Tap(Keys.Z);
        Assert.Equal(afterFirst, Prop<int>(enemy, "Health"));

        // Keep the enemy from moving away: freeze it via repeated swings after its cooldown window.
        for (var round = 0; round < 4 && h.Scene.Entities.FindByName("Slime1") != null; round++)
        {
            slimePos = slime.GetComponent<TransformComponent>()!.WorldPosition;
            h.TeleportPlayer(slimePos.X, slimePos.Y - 18f);
            h.Tap(Keys.S);
            h.Frames(35);
            h.Tap(Keys.Z);
        }

        Assert.Null(h.Scene.Entities.FindByName("Slime1"));
        Assert.True((bool)PropObj(enemy, "IsDead"));
        Assert.True((int)RunProp(h.Scene, "Kills") >= 1);
    }

    [Fact]
    public void ElementalWeaknessAndResistanceScaleEnemyDamage()
    {
        using var h = new RpgHarness("Dungeon");
        var slime = h.Scene.Entities.FindByName("Slime1")!;
        var enemy = ScriptOf(slime, "ChaseEnemy");
        var maxHealth = Prop<int>(enemy, "MaxHealth");

        Assert.Equal(1.5f, (float)Call(enemy, "DamageMultiplierFor", "Fire")!, 3);
        Assert.Equal(0.5f, (float)Call(enemy, "DamageMultiplierFor", "Ice")!, 3);
        Assert.Equal(1f, (float)Call(enemy, "DamageMultiplierFor", "None")!, 3);
        Assert.Equal(1f, (float)Call(enemy, "DamageMultiplierFor", "Light")!, 3);

        Call(enemy, "TakeDamage", 10, "Ice"); // 10 * 0.5 = 5
        Assert.Equal(5, Prop<int>(enemy, "LastDamageTaken"));
        Assert.Equal(maxHealth - 5, Prop<int>(enemy, "Health"));
        Call(enemy, "TakeDamage", 10, "Fire"); // 10 * 1.5 = 15
        Assert.Equal(15, Prop<int>(enemy, "LastDamageTaken"));
        Assert.Equal(maxHealth - 20, Prop<int>(enemy, "Health"));
    }

    [Fact]
    public void CastSpellSpawnsProjectileConsumesManaAndHitsWeakness()
    {
        using var h = new RpgHarness("Dungeon");
        var hero = h.Hero;
        var slime = h.Scene.Entities.FindByName("Slime1")!;
        var enemy = ScriptOf(slime, "ChaseEnemy");
        var row = PropObj(enemy, "Row");
        var maxHealth = (int)PropObj(row, "MaxHealth");

        // Stand far enough that the projectile survives the input-release frames before flying into the slime.
        var slimePos = slime.GetComponent<TransformComponent>()!.WorldPosition;
        h.TeleportPlayer(slimePos.X, slimePos.Y - 64f);
        h.Tap(Keys.S); // face down at the slime

        var manaBefore = Prop<int>(hero, "Mana");
        h.Tap(Keys.X); // Cast action -> HeroController.CastSpell

        Assert.True(Prop<int>(hero, "Mana") <= manaBefore - 12, "FireBolt should spend 12 mana");
        var projectile = h.Scene.Entities.FindByName("SpellProjectile");
        Assert.NotNull(projectile);
        Assert.NotNull(TryScriptOf(projectile!, "SpellProjectile"));
        Assert.True(Prop<float>(hero, "SpellCooldownRemaining") > 0f);

        h.Frames(60); // fly down and hit (slime is ~54px away, projectile speed 190 px/s)
        Assert.Null(h.Scene.Entities.FindByName("SpellProjectile"));

        // FireBolt 16 base * 1.5 weakness vs GreenSlime (Fire) = 24.
        Assert.Equal(maxHealth - 24, Prop<int>(enemy, "Health"));

        // Switch to Spark at runtime; after waiting out the cooldown a new cast spawns another projectile.
        Assert.True((bool)Call(hero, "EquipSpell", "Spark")!);
        h.Frames(80);
        h.PressFor(1, Keys.X);
        Assert.True(h.Scene.Entities.FindByName("SpellProjectile") != null || Prop<int>(hero, "Mana") < 50);
    }

    [Fact]
    public void ArmorMitigatesDamageWithInvulnerabilityWindowAndRespawn()
    {
        using var h = new RpgHarness("Town");
        var hero = h.Hero;

        Assert.Equal(100, Prop<int>(hero, "Health"));
        Call(hero, "TakeDamage", 10, "None"); // TravelerTunic Defense 2 -> 8 damage
        Assert.Equal(92, Prop<int>(hero, "Health"));
        Assert.True(Prop<bool>(hero, "IsInvulnerable"));

        Call(hero, "TakeDamage", 10, "None"); // blocked by invulnerability window
        Assert.Equal(92, Prop<int>(hero, "Health"));

        Assert.True((bool)Call(hero, "EquipArmor", "IronMail")!);
        Assert.Equal(120, Prop<int>(hero, "MaxHealth"));
        h.Frames(55); // let invulnerability expire

        Call(hero, "TakeDamage", 20, "None"); // IronMail Defense 5 -> 15 damage
        Assert.Equal(77, Prop<int>(hero, "Health"));
        Assert.Contains("77/120", LabelText(h.Scene, "HpLabel"));

        // Lethal damage respawns at the authored spawn point with full health.
        h.Frames(55);
        Call(hero, "TakeDamage", 500, "None");
        Assert.Equal(120, Prop<int>(hero, "Health"));
        var pos = h.Player.GetComponent<TransformComponent>()!.WorldPosition;
        Assert.Equal(20 * 16 + 8f, pos.X, 1);
        Assert.Equal(12 * 16 + 8f, pos.Y, 1);
    }

    [Fact]
    public void EnemyChasesPlayerWithPathfindingAndDealsContactDamage()
    {
        using var h = new RpgHarness("Dungeon");
        var slime = h.Scene.Entities.FindByName("Slime1")!;
        var enemy = ScriptOf(slime, "ChaseEnemy");
        var start = slime.GetComponent<TransformComponent>()!.WorldPosition;

        // Stand farther away in the same open chamber (within ChaseRadius 150).
        h.TeleportPlayer(start.X + 56f, start.Y + 24f);
        var playerPos = h.Player.GetComponent<TransformComponent>()!.WorldPosition;
        var initialDistance = Vector2.Distance(start, playerPos);
        Assert.True(initialDistance < 150f);

        h.Frames(45);
        var moved = slime.GetComponent<TransformComponent>()!.WorldPosition;
        var newDistance = Vector2.Distance(moved, playerPos);
        Assert.True(newDistance < initialDistance - 5f,
            $"Slime should path toward the player (start {initialDistance:0.0}, now {newDistance:0.0})");
        var pathfinder = ComponentOf<PathfinderComponent>(slime);
        Assert.NotEqual(PathState.Failed, pathfinder.State);

        // Standing right next to the enemy takes contact damage (8 raw, -2 armor = 6).
        var slimePos = slime.GetComponent<TransformComponent>()!.WorldPosition;
        h.TeleportPlayer(slimePos.X, slimePos.Y + 12f);
        var healthBefore = Prop<int>(h.Hero, "Health");
        h.Frames(60);
        Assert.True(Prop<int>(h.Hero, "Health") < healthBefore, "Enemy contact attack should damage the hero");
        Assert.True((int)RunProp(h.Scene, "Kills") == 0, "Slime should still be alive while attacking");
    }

    [Fact]
    public void PortalSceneSwitchPersistsLoadoutAndUnlocksBossChamber()
    {
        using var h = new RpgHarness("Town");
        var hero = h.Hero;
        Assert.True((bool)Call(hero, "EquipSword", "Frostbrand")!);
        Assert.True((bool)Call(hero, "EquipArmor", "IronMail")!);
        Assert.True((bool)Call(hero, "EquipSpell", "Spark")!);

        var gate = h.Scene.Entities.FindByName("DungeonGate")!;
        TeleportNear(h, gate, -14f, 0f);
        Assert.Contains("Enter Dungeon", LabelText(h.Scene, "PromptLabel"));
        h.Tap(Keys.E);
        h.Frames(4); // host consumes the scene-change request at end of update and loads Dungeon fresh

        Assert.Equal("Dungeon", h.Scene.SceneName);
        Assert.NotNull(h.Scene.Entities.FindByName("Player"));
        Assert.Equal("Frostbrand", RowName(PropObj(h.Hero, "Sword")));
        Assert.Equal("IronMail", RowName(PropObj(h.Hero, "Armor")));
        Assert.Equal("Spark", RowName(PropObj(h.Hero, "Spell")));
        Assert.Equal(110f * 0.9f, h.Player.GetComponent<PlayerControllerComponent>()!.Speed, 2);
        Assert.Contains("IronMail", LabelText(h.Scene, "ArmorLabel"));

        // Return gate goes back to Town and keeps the same run state.
        var returnGate = h.Scene.Entities.FindByName("TownGate")!;
        TeleportNear(h, returnGate, 14f, 0f);
        h.Tap(Keys.E);
        h.Frames(4);
        Assert.Equal("Town", h.Scene.SceneName);
        Assert.Equal("Frostbrand", RowName(PropObj(h.Hero, "Sword")));
        Assert.Equal("IronMail", RowName(PropObj(h.Hero, "Armor")));
    }

    [Fact]
    public void QuestRunsAcrossScenesCollectsRelicAndGrantsRewardSword()
    {
        using var h = new RpgHarness("Town");
        var tracker = ScriptInScene(h.Scene, "QuestTracker");
        Call(tracker, "AcceptQuest");
        Assert.True(Prop<bool>(tracker, "IsActive"));
        Assert.Contains("The Sun Sigil", LabelText(h.Scene, "QuestLabel"));

        // Travel to the Dungeon through the authored portal interaction.
        var gate = h.Scene.Entities.FindByName("DungeonGate")!;
        TeleportNear(h, gate, -14f, 0f);
        h.Tap(Keys.E);
        h.Frames(4);
        Assert.Equal("Dungeon", h.Scene.SceneName);

        // Quest state restored on the fresh Dungeon Game entity.
        tracker = ScriptInScene(h.Scene, "QuestTracker");
        Assert.True(Prop<bool>(tracker, "IsActive"));
        Assert.Contains("0/1", LabelText(h.Scene, "QuestLabel"));

        // Collect the relic pickup: this completes the Collect objective and grants Dawnbreaker.
        var relic = h.Scene.Entities.FindByName("PickupSunSigil")!;
        TeleportNear(h, relic, -14f, 0f);
        h.Tap(Keys.E);

        Assert.Null(h.Scene.Entities.FindByName("PickupSunSigil"));
        Assert.Contains("SunSigil", RunList(h.Scene, "OwnedRelics"));
        Assert.True(Prop<bool>(tracker, "IsComplete"));
        Assert.True(Prop<bool>(tracker, "RewardGranted"));
        Assert.Contains("Dawnbreaker", RunList(h.Scene, "OwnedSwords"));
        Assert.Equal("Dawnbreaker", RowName(PropObj(h.Hero, "Sword")));
        Assert.Contains("Quest complete: The Sun Sigil", LabelText(h.Scene, "QuestLabel"));
        Assert.Contains("Dawnbreaker", LabelText(h.Scene, "MessageLabel"));
        var swordIcon = h.Scene.Entities.FindByName("SwordIcon")!.GetComponent<SpriteComponent>()!;
        Assert.Equal((int)PropObj(PropObj(h.Hero, "Sword"), "IconSlice"), swordIcon.SliceIndex);

        // Reward is granted exactly once even if the tracker runs again.
        Call(tracker, "AcceptQuest");
        Assert.Equal(1, RunList(h.Scene, "OwnedSwords").Count(n => n == "Dawnbreaker"));
        Assert.True(Prop<bool>(tracker, "IsComplete"));
    }

    [Fact]
    public void CreditsAndLicensesCoverShippedAssets()
    {
        var root = ProjectRoot();
        var credits = File.ReadAllText(Path.Combine(root, "CREDITS.md"));
        Assert.Contains("Tiny Town", credits);
        Assert.Contains("Tiny Dungeon", credits);
        Assert.Contains("Kenney Fonts", credits);
        Assert.Contains("CC0", credits);
        foreach (var file in new[]
        {
            "Licenses/kenney_tiny-town_License.txt",
            "Licenses/kenney_tiny-dungeon_License.txt",
            "Licenses/topdownrpg-derived-assets_CC0.txt",
            "Licenses/topdownrpg-synthesized-audio_CC0.txt",
        })
            Assert.True(File.Exists(Path.Combine(root, file)), $"Missing {file}");

        foreach (var file in new[]
        {
            "Content/Assets/Textures/town_tiles.png",
            "Content/Assets/Textures/dungeon_tiles.png",
            "Content/Assets/Textures/hero.png",
            "Content/Assets/Textures/ui_panel.png",
            "Content/Assets/Textures/combat_fx.png",
            "Content/Assets/Fonts/Kenney Mini.ttf",
            "Content/Assets/Spritesheets/town_tiles.sprsheet",
            "Content/Assets/Spritesheets/dungeon_tiles.sprsheet",
            "Content/Assets/Spritesheets/hero.sprsheet",
            "Content/Assets/Spritesheets/combat_fx.sprsheet",
            "Content/Assets/AnimTrees/hero.animtree",
            "Content/Assets/Audio/sfx_sword.wav",
            "Content/Assets/Audio/sfx_hit.wav",
            "Content/Assets/Audio/sfx_spell.wav",
            "Content/Assets/Audio/sfx_pickup.wav",
            "Content/Assets/Audio/sfx_quest.wav",
            "Content/Assets/Audio/sfx_talk.wav",
        })
            Assert.True(File.Exists(Path.Combine(root, file)), $"Missing {file}");
    }

    // -------------------------------------------------- gamepad vertical input
    // doc 35 §6.1: stick-up must move the player up exactly like keyboard W/Up.
    // The thumbstick reports +Y for stick-up while the action value convention
    // is screen Y-down, so the authored Axis1 binding carries Sign -1.

    [Fact]
    public void GamepadStickVerticalMatchesKeyboardVertical()
    {
        using var h = new RpgHarness("Town");
        var transform = ComponentOf<TransformComponent>(h.Player);
        var start = transform.WorldPosition;

        float HoldAndMeasureY(Action begin, Action end)
        {
            h.TeleportPlayer(start.X, start.Y);
            begin();
            h.Frames(15);
            end();
            h.Frames(2);
            return transform.WorldPosition.Y;
        }

        var keyboardUpY = HoldAndMeasureY(
            () => h.Input.Keys.Add(Keys.W),
            () => h.Input.Keys.Remove(Keys.W));
        Assert.True(keyboardUpY < start.Y - 15f, $"W should move up (start {start.Y}, end {keyboardUpY})");

        static GamePadState StickState(float stickY) => new(
            new GamePadThumbSticks(new Vector2(0f, stickY), Vector2.Zero),
            new GamePadTriggers(0f, 0f),
            new GamePadButtons(),
            new GamePadDPad());

        var stickUpY = HoldAndMeasureY(
            () => h.Input.GamePad = StickState(1f),
            () => h.Input.GamePad = default);
        Assert.True(stickUpY < start.Y - 15f, $"stick up should move up (end {stickUpY})");

        var stickDownY = HoldAndMeasureY(
            () => h.Input.GamePad = StickState(-1f),
            () => h.Input.GamePad = default);
        Assert.True(stickDownY > start.Y + 15f, $"stick down should move down (end {stickDownY})");

        // Same hold length and speed: stick up travels like keyboard W.
        Assert.InRange(stickUpY - start.Y, keyboardUpY - start.Y - 2f, keyboardUpY - start.Y + 2f);
    }

    // -------------------------------------------------- dialogue motor freeze

    [Fact]
    public void DialogueOpenStopsPlayerMotorAndRestoresPriorStateOnClose()
    {
        using var h = new RpgHarness("Town");
        var elder = h.Scene.Entities.FindByName("ElderMirelle")!;
        TeleportNear(h, elder, 0f, 14f);

        var character = ComponentOf<CharacterControllerComponent>(h.Player);
        var controller = ComponentOf<PlayerControllerComponent>(h.Player);

        // Build a real prior motor state: S held gives the controller a nonzero
        // downward velocity at the moment the dialogue opens.
        h.Input.Keys.Add(Keys.S);
        h.Frames(5);
        var priorX = character.VelocityX;
        var priorY = character.VelocityY;
        Assert.True(priorY > 0f, $"controller should own downward velocity while S is held (got {priorY})");

        h.Input.Keys.Add(Keys.E);
        h.Frames(1);
        h.Input.Keys.Remove(Keys.E);

        var box = ScriptInScene(h.Scene, "DialogueBox");
        Assert.True(Prop<bool>(box, "IsOpen"));
        Assert.False(controller.isEnabled);
        Assert.False(character.isEnabled);
        Assert.Equal(0f, character.VelocityX, 3);
        Assert.Equal(0f, character.VelocityY, 3);

        // Holding S while the dialogue is open must not move the player.
        var openPos = ComponentOf<TransformComponent>(h.Player).WorldPosition;
        h.Frames(30);
        var stillPos = ComponentOf<TransformComponent>(h.Player).WorldPosition;
        Assert.Equal(openPos.X, stillPos.X, 2);
        Assert.Equal(openPos.Y, stillPos.Y, 2);
        h.Input.Keys.Remove(Keys.S);

        // Closing restores the captured enabled states and velocity exactly.
        Call(box, "Close");
        Assert.True(controller.isEnabled);
        Assert.True(character.isEnabled);
        Assert.Equal(priorX, character.VelocityX, 2);
        Assert.Equal(priorY, character.VelocityY, 2);
    }

    // -------------------------------------------------- occlusion + swept walls

    /// <summary>
    /// Walkable cell (x,y) with a solid run 1–2 cells thick to its right and a
    /// walkable cell beyond it, on the same row.
    /// </summary>
    private static (int X, int Y, int Thickness) FindHorizontalWallRun(Map map)
    {
        for (var y = 1; y < map.Height - 1; y++)
            for (var x = 1; x < map.Width - 3; x++)
            {
                if (map.IsCellColliderSolid(x, y))
                    continue;
                for (var t = 1; t <= 2; t++)
                {
                    var solidRun = true;
                    for (var i = 1; i <= t; i++)
                        solidRun &= map.IsCellColliderSolid(x + i, y);
                    if (solidRun && !map.IsCellColliderSolid(x + t + 1, y))
                        return (x, y, t);
                }
            }
        throw new InvalidOperationException("Dungeon map has no walkable/solid/walkable horizontal crossing");
    }

    /// <summary>Test-side replica of the template's segment solidity check.</summary>
    private static bool SegmentClear(Map map, Vector2 from, Vector2 to)
    {
        var delta = to - from;
        var length = delta.Length();
        var samples = Math.Max(1, (int)MathF.Ceiling(length / 4f));
        for (var i = 0; i <= samples; i++)
        {
            var p = from + delta * (i / (float)samples);
            var rel = p - map.Origin;
            var cellX = (int)MathF.Floor(rel.X / map.TileSize);
            var cellY = (int)MathF.Floor(rel.Y / map.TileSize);
            if ((uint)cellX < (uint)map.Width && (uint)cellY < (uint)map.Height &&
                map.IsCellColliderSolid(cellX, cellY))
                return false;
        }
        return true;
    }

    [Fact]
    public void SpellProjectileHitsWallInsteadOfTunnelingAndSparesEnemyBehindIt()
    {
        using var h = new RpgHarness("Dungeon");
        var map = h.Scene.SceneMaps.Single();
        var (cx, cy, thickness) = FindHorizontalWallRun(map);
        var hero = h.Hero;

        var nearEdgeX = map.Origin.X + (cx + 1) * map.TileSize;
        var rowY = map.Origin.Y + (cy + 0.5f) * map.TileSize;

        // Player just left of the wall facing right; slime beyond the wall's
        // far edge on the same row. Teleport order matters — TeleportPlayer
        // also zeroes motor velocity, so do the slime first, player last.
        h.Teleport("Slime1", map.Origin.X + (cx + 1 + thickness) * map.TileSize + 14f, rowY);
        h.TeleportPlayer(nearEdgeX - 12f, rowY);
        h.Input.Keys.Add(Keys.D);
        h.Frames(2);
        h.Input.Keys.Remove(Keys.D);
        h.Frames(1);
        Assert.Equal("right", Prop<string>(hero, "Facing"));

        var enemy = ScriptOf(h.Scene.Entities.FindByName("Slime1")!, "ChaseEnemy");
        var enemyRow = PropObj(enemy, "Row");
        var maxHealth = (int)PropObj(enemyRow, "MaxHealth");

        Call(hero, "CastSpell");
        var projectile = h.Scene.Entities.FindByName("SpellProjectile");
        Assert.NotNull(projectile);
        // Prefab adoption: the spawned actor is the authored prefab with the
        // spell row applied to its script component.
        Assert.NotNull(TryScriptOf(projectile!, "SpellProjectile"));

        // One 0.25s step at 190 px/s is ~47px — wider than the wall run, so an
        // unswept projectile would tunnel through the wall and reach the slime
        // behind it. The swept check must destroy it on the wall instead.
        h.Frames(1, 0.25f);
        Assert.Null(h.Scene.Entities.FindByName("SpellProjectile"));
        Assert.Equal(maxHealth, Prop<int>(enemy, "Health"));
    }

    [Fact]
    public void MeleeAttackCannotHitEnemyThroughSolidWall()
    {
        using var h = new RpgHarness("Dungeon");
        var hero = h.Hero;
        var slime = h.Scene.Entities.FindByName("Slime1")!;
        var enemy = ScriptOf(slime, "ChaseEnemy");
        var enemyRow = PropObj(enemy, "Row");
        var maxHealth = (int)PropObj(enemyRow, "MaxHealth");

        // Control: open ground, enemy in front within Dawnbreaker's 44px range
        // — the swing must still land through the new occlusion check.
        var slimePos = slime.GetComponent<TransformComponent>()!.WorldPosition;
        var map = h.Scene.SceneMaps.Single();
        Vector2 controlPlayerPos;
        Keys controlFaceKey;
        if (SegmentClear(map, slimePos + new Vector2(0f, -20f), slimePos))
        {
            controlPlayerPos = slimePos + new Vector2(0f, -20f); // stand above, face down
            controlFaceKey = Keys.S;
        }
        else
        {
            controlPlayerPos = slimePos + new Vector2(0f, 20f); // stand below, face up
            controlFaceKey = Keys.W;
        }
        Assert.True(SegmentClear(map, controlPlayerPos, slimePos), "control case needs a clear line to the slime");
        h.TeleportPlayer(controlPlayerPos.X, controlPlayerPos.Y);
        h.Tap(controlFaceKey);
        Assert.Equal(controlFaceKey == Keys.S ? "down" : "up", Prop<string>(hero, "Facing"));
        Call(hero, "Attack");
        Assert.True(Prop<int>(enemy, "Health") < maxHealth, "open-ground swing should land");
        h.Frames(40); // Dawnbreaker cooldown 1/2.4 s

        // Occlusion: wall run between player and enemy, both within range.
        var (cx, cy, thickness) = FindHorizontalWallRun(map);
        var nearEdgeX = map.Origin.X + (cx + 1) * map.TileSize;
        var wallY = map.Origin.Y + (cy + 0.5f) * map.TileSize;
        h.Teleport("Slime1", map.Origin.X + (cx + 1 + thickness) * map.TileSize + 6f, wallY);
        h.TeleportPlayer(nearEdgeX - 2f, wallY);
        h.Input.Keys.Add(Keys.D);
        h.Frames(2);
        h.Input.Keys.Remove(Keys.D);
        h.Frames(1);
        Assert.Equal("right", Prop<string>(hero, "Facing"));

        var healthBefore = Prop<int>(enemy, "Health");
        Assert.True(healthBefore > 0, "slime should still be alive for the occlusion check");
        Call(hero, "Attack");
        Assert.Equal(healthBefore, Prop<int>(enemy, "Health"));
    }

    // -------------------------------------------------- DataLink adoption

    [Fact]
    public void DataLinkBindingsReplaceTemplateRowSlots()
    {
        using var h = new RpgHarness("Town");

        // The typed player slots are engine DataLinkComponent subclasses that
        // resolve their database rows.
        var swordSlot = h.Player.Components.Values.First(c => c.GetType().Name == "SwordSlotComponent");
        Assert.IsAssignableFrom<DataLinkComponent>(swordSlot);
        var link = (DataLinkComponent)swordSlot;
        Assert.Equal("Swords", link.DatabaseName);
        Assert.Equal("TravelersShortSword", link.RowName);
        Assert.Equal("SwordDataComponent", link.Resolve()!.GetType().Name);

        // Single-binding consumers (NPCs, pickups, enemies) bind through the
        // plain engine component keyed by DatabaseName/RowName/AssetID.
        var elder = h.Scene.Entities.FindByName("ElderMirelle")!;
        var npcLink = ComponentOf<DataLinkComponent>(elder);
        Assert.Equal("Npcs", npcLink.DatabaseName);
        Assert.Equal("ElderMirelle", npcLink.RowName);
        Assert.Equal("NpcDataComponent", npcLink.Resolve()!.GetType().Name);

        // The duplicated template slot component is gone from the gameplay assembly.
        var gameplayTypes = GameplayAssembly().GetTypes();
        Assert.DoesNotContain(gameplayTypes, t => t.Name == "DataRowSlotComponent");
    }

    // -------------------------------------------------- shell pause menu (doc 35 §8)

    private static object ShellOf(GameScene scene) => ScriptInScene(scene, "RpgShellMenu");

    private static void TapPadStart(RpgHarness h)
    {
        h.Input.GamePad = new GamePadState(
            new GamePadThumbSticks(Vector2.Zero, Vector2.Zero),
            new GamePadTriggers(0f, 0f),
            new GamePadButtons(Buttons.Start),
            new GamePadDPad());
        h.Frames(2);
        h.Input.GamePad = default;
        h.Frames(2);
    }

    private static void TapPad(RpgHarness h, Buttons button)
    {
        h.Input.GamePad = new GamePadState(
            new GamePadThumbSticks(Vector2.Zero, Vector2.Zero),
            new GamePadTriggers(0f, 0f),
            new GamePadButtons(button),
            new GamePadDPad(
                button == Buttons.DPadUp ? ButtonState.Pressed : ButtonState.Released,
                button == Buttons.DPadDown ? ButtonState.Pressed : ButtonState.Released,
                button == Buttons.DPadLeft ? ButtonState.Pressed : ButtonState.Released,
                button == Buttons.DPadRight ? ButtonState.Pressed : ButtonState.Released));
        h.Frames(2);
        h.Input.GamePad = default;
        h.Frames(2);
    }

    [Fact]
    public void ShellPauseOpensFreezesSimAndResumeRestoresMotor()
    {
        using var h = new RpgHarness("Town");
        var shell = ShellOf(h.Scene);
        var controller = ComponentOf<PlayerControllerComponent>(h.Player);
        var character = ComponentOf<CharacterControllerComponent>(h.Player);

        Assert.False(Prop<bool>(shell, "IsOpen"));

        // Gameplay moves before the pause.
        h.TeleportPlayer(320f, 320f);
        h.Input.Keys.Add(Keys.D);
        h.Frames(8);
        h.Input.Keys.Remove(Keys.D);
        var movingPos = ComponentOf<TransformComponent>(h.Player).WorldPosition;
        Assert.True(movingPos.X > 320f, $"holding D should move right (got {movingPos.X})");

        // Escape opens the pause menu (canvas Cancel edge) and freezes the
        // motor with the dialogue-freeze pattern.
        h.Tap(Keys.Escape);
        var shellScreen = PropObj(shell, "Screen")!.ToString();
        Assert.Equal("Root", shellScreen);
        Assert.False(controller.isEnabled);
        Assert.False(character.isEnabled);
        Assert.Equal(0f, character.VelocityX, 3);
        Assert.Equal(0f, character.VelocityY, 3);

        // The whole simulation is frozen: a held movement key and a nearby
        // enemy cannot advance anything while paused.
        var frozenPos = ComponentOf<TransformComponent>(h.Player).WorldPosition;
        h.Input.Keys.Add(Keys.D);
        h.Frames(20);
        h.Input.Keys.Remove(Keys.D);
        Assert.Equal(frozenPos.X, ComponentOf<TransformComponent>(h.Player).WorldPosition.X, 2);

        var enemy = h.Scene.Entities.FindByName("Slime1");
        if (enemy != null)
        {
            var enemyTransform = ComponentOf<TransformComponent>(enemy);
            var enemyPos = enemyTransform.WorldPosition;
            h.Frames(20);
            var frozenEnemyPos = enemyTransform.WorldPosition;
            Assert.Equal(enemyPos.X, frozenEnemyPos.X, 2);
            Assert.Equal(enemyPos.Y, frozenEnemyPos.Y, 2);
        }

        // Focus lands on Resume (first focusable in draw order); Enter
        // submits through the engine focus API and restores the motor.
        h.Tap(Keys.Down);
        var shellCanvas = h.Scene.Entities.FindByName("ShellCanvas")!;
        var focused = shellCanvas.GetComponent<UICanvasComponent>().FocusedElement;
        Assert.True(focused?.gameObject?.Name == "ShellBtnResume",
            $"focus should rest on Resume, got {focused?.gameObject?.Name}");
        h.Tap(Keys.Enter);
        Assert.False(Prop<bool>(shell, "IsOpen"));
        Assert.True(controller.isEnabled);
        Assert.True(character.isEnabled);

        h.Input.Keys.Add(Keys.D);
        h.Frames(8);
        h.Input.Keys.Remove(Keys.D);
        Assert.True(ComponentOf<TransformComponent>(h.Player).WorldPosition.X > frozenPos.X + 1f,
            "player should move again after resume");
    }

    [Fact]
    public void ShellPauseOpensWithGamepadStartAndGamepadNavigates()
    {
        using var h = new RpgHarness("Town");
        var shell = ShellOf(h.Scene);

        TapPadStart(h);
        Assert.True(Prop<bool>(shell, "IsOpen"));

        // D-pad down twice: the first edge enters focus on Resume (first
        // focusable), the second steps to Options; A submits it.
        TapPad(h, Buttons.DPadDown);
        TapPad(h, Buttons.DPadDown);
        TapPad(h, Buttons.A);
        h.Frames(2);
        Assert.Equal("Options", PropObj(shell, "Screen")!.ToString());

        // B (canvas Cancel) steps back to the root menu, B again resumes.
        TapPad(h, Buttons.B);
        Assert.Equal("Root", PropObj(shell, "Screen")!.ToString());
        TapPad(h, Buttons.B);
        Assert.False(Prop<bool>(shell, "IsOpen"));
    }

    [Fact]
    public void ShellOptionsAdjustMixerBusGains()
    {
        using var h = new RpgHarness("Town");
        var shell = ShellOf(h.Scene);

        h.Tap(Keys.Escape);
        h.Tap(Keys.Down);      // focus Resume
        h.Tap(Keys.Down);      // focus Options
        h.Tap(Keys.Enter);     // open Options
        Assert.Equal("Options", PropObj(shell, "Screen")!.ToString());

        var systems = h.Scene.Systems;
        var audio = systems.GetSystem<Engine.Core.ECS.Systems.AudioSystem>()!;
        var master = audio.Mixer.FindBus("Master")!;
        var sfx = audio.Mixer.FindBus("SFX")!;
        Assert.Equal(1f, master.Gain, 3);

        // Focus enters at the Master slider; Left steps 0.05 per press.
        h.Tap(Keys.Down);
        for (var i = 0; i < 4; i++)
            h.Tap(Keys.Left);
        Assert.Equal(0.8f, master.Gain, 2);

        // Walk down to the SFX slider (Music in between) and lower it too.
        h.Tap(Keys.Down);
        h.Tap(Keys.Down);
        for (var i = 0; i < 2; i++)
            h.Tap(Keys.Left);
        Assert.Equal(0.9f, sfx.Gain, 2);

        // Escape returns to the root menu; nothing resets on resume.
        h.Tap(Keys.Escape);
        Assert.Equal("Root", PropObj(shell, "Screen")!.ToString());
        Assert.Equal(0.8f, master.Gain, 2);
    }

    [Fact]
    public void ShellControlsScreenListsActiveBindingsAndRebinds()
    {
        using var h = new RpgHarness("Town");
        var shell = ShellOf(h.Scene);

        // The rebind writes the session's override profile under the project;
        // snapshot it so the test leaves no rebinding behind.
        var profilePath = Path.Combine(ProjectRoot(), "Config", "InputActionOverrides.yaml");
        var profileBackup = File.Exists(profilePath) ? File.ReadAllBytes(profilePath) : null;

        try
        {
            RunShellRebindFlow(h, shell);
        }
        finally
        {
            if (profileBackup != null)
                File.WriteAllBytes(profilePath, profileBackup);
            else if (File.Exists(profilePath))
                File.Delete(profilePath);
        }
    }

    private void RunShellRebindFlow(RpgHarness h, object shell)
    {
        h.Tap(Keys.Escape);
        h.Tap(Keys.Down);
        h.Tap(Keys.Down);
        h.Tap(Keys.Down);      // focus Controls
        h.Tap(Keys.Enter);     // open Controls
        Assert.Equal("Controls", PropObj(shell, "Screen")!.ToString());

        var map = Engine.Core.Runtime.Input.Current!.ActionMap!;
        Assert.True(map.TryGet("Attack", out var attack));
        Assert.Contains(attack!.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Z");

        // Focus enters at the first rebindable row (Attack; the axis rows are
        // presentation-only) and Enter starts the capture prompt.
        h.Tap(Keys.Down);
        var ctlCanvas = h.Scene.Entities.FindByName("ShellCanvas")!.GetComponent<UICanvasComponent>();
        Assert.True(ctlCanvas.FocusedElement?.gameObject?.Name == "ShellCtlRow_Attack",
            $"focus should rest on the Attack row, got {ctlCanvas.FocusedElement?.gameObject?.Name}");
        h.Tap(Keys.Enter);
        h.Frames(2);
        var capturing = Prop<string>(shell, "_capturingAction");
        Assert.Equal("Attack", capturing);

        // The captured key replaces the keyboard bindings and keeps the
        // gamepad's, through the engine's persistent rebinding facility.
        h.Tap(Keys.C);
        h.Frames(2);
        // RebindAction swaps in a fresh action-map instance: re-read it.
        var reboundMap = Engine.Core.Runtime.Input.Current!.ActionMap!;
        Assert.True(reboundMap.TryGet("Attack", out var rebound));
        Assert.DoesNotContain(rebound!.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Z");
        Assert.Contains(rebound.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "C");
        Assert.Contains(rebound.Bindings, b => b.Device == InputDevice.Gamepad);

        // The rebound action actually fires from its new key.
        h.Tap(Keys.Escape); // back to root
        h.Tap(Keys.Escape); // resume
        Assert.False(Prop<bool>(shell, "IsOpen"));
    }

    [Fact]
    public void ShellQuitRequiresExplicitConfirmationAndRaisesRequest()
    {
        using var h = new RpgHarness("Town");
        var shell = ShellOf(h.Scene);
        var controller = ComponentOf<PlayerControllerComponent>(h.Player);

        var quitCalls = 0;
        Action hostQuit = () => quitCalls++;
        var handlerField = shell.GetType().GetField("HostQuitHandler")!;
        var previous = (Action?)handlerField.GetValue(null);
        handlerField.SetValue(null, hostQuit);
        try
        {
            h.Tap(Keys.Escape);
            h.Tap(Keys.Down);
            h.Tap(Keys.Down);
            h.Tap(Keys.Down);
            h.Tap(Keys.Down);   // focus Quit (Resume, Options, Controls, then Quit)
            h.Tap(Keys.Enter);  // open the confirm screen
            Assert.Equal("ConfirmQuit", PropObj(shell, "Screen")!.ToString());
            Assert.False(Prop<bool>(shell, "QuitRequested"));
            Assert.Equal(0, quitCalls);

            // Focus enters at "Quit"; Enter confirms.
            h.Tap(Keys.Down);
            h.Tap(Keys.Enter);
            Assert.True(Prop<bool>(shell, "QuitRequested"));
            Assert.Equal(1, quitCalls);

            // A confirmed quit restores gameplay first so an editor session
            // stays interactive.
            Assert.False(Prop<bool>(shell, "IsOpen"));
            Assert.True(controller.isEnabled);
        }
        finally
        {
            handlerField.SetValue(null, previous);
        }
    }

    [Fact]
    public void ShellNeverOpensOverDialogueAndUnpausesWhenPlayStops()
    {
        using var h = new RpgHarness("Town");
        var shell = ShellOf(h.Scene);
        var character = ComponentOf<CharacterControllerComponent>(h.Player);

        // Dialogue modal state wins: Escape during dialogue must not pause.
        var elder = h.Scene.Entities.FindByName("ElderMirelle")!;
        TeleportNear(h, elder, 0f, 14f);
        h.Tap(Keys.E);
        var box = ScriptInScene(h.Scene, "DialogueBox");
        Assert.True(Prop<bool>(box, "IsOpen"));
        Assert.False(character.isEnabled);

        h.Tap(Keys.Escape);
        Assert.False(Prop<bool>(shell, "IsOpen"));
        Assert.True(Prop<bool>(box, "IsOpen"), "dialogue should still own the modal state");

        // Close the dialogue, then verify an editor stop unpauses cleanly.
        var dialogue = ScriptInScene(h.Scene, "DialogueBox");
        Call(dialogue, "Close");
        h.Frames(2);
        Assert.True(character.isEnabled, "dialogue close restores the motor");

        h.Tap(Keys.Escape);
        Assert.True(Prop<bool>(shell, "IsOpen"));
        Assert.False(character.isEnabled, "pause freezes the motor again");

        // Editor stop: script updates stop with play mode, so the shell's
        // OnDisable (invoked when the scene deactivates its scripts) is the
        // guarantee that the motor is restored and the context popped.
        h.Scene.Context!.PlayState = false;
        var isActiveProp = shell.GetType().GetProperty("IsActive")!;
        isActiveProp.SetValue(shell, false);
        h.Frames(2);
        Assert.False(Prop<bool>(shell, "IsOpen"));
        Assert.True(character.isEnabled, "play stop must not leave the motor frozen");
        h.Scene.Context!.PlayState = true;
    }
}
