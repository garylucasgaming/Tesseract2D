using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Managers;
using Engine.Core.ECS.Systems;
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
        lock (typeof(TopDownRpgTemplateTests))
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
        Assembly.LoadFrom(dll);
    }

    private static Assembly GameplayAssembly()
    {
        LoadGameplayAssembly();
        return AppDomain.CurrentDomain.GetAssemblies()
            .First(a => a.GetName().Name == "TopDownRpg.Gameplay");
    }

    private static Type RunStateType() => GameplayAssembly().GetType("RpgRunState")!;

    private static void ResetRunState()
    {
        var type = RunStateType();
        type.GetMethod("Reset", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
    }

    private static object RunStatic(string member)
    {
        var type = RunStateType();
        var prop = type.GetProperty(member, BindingFlags.Public | BindingFlags.Static);
        if (prop != null)
            return prop.GetValue(null)!;
        return type.GetField(member, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
    }

    private static List<string> RunList(string member) => (List<string>)RunStatic(member);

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

        public RpgHarness(string sceneName, bool resetRunState = true)
        {
            LoadGameplayAssembly();
            if (resetRunState)
                ResetRunState();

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
        Assert.Contains(moveY.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "Axis1");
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
        Assert.Equal("IronMail", (string)RunStatic("ArmorRow"));

        Assert.True((bool)Call(hero, "EquipSword", "IronSword")!);
        Assert.Equal("IronSword", RowName(PropObj(hero, "Sword")));
        var swordIcon = h.Scene.Entities.FindByName("SwordIcon")!.GetComponent<SpriteComponent>()!;
        Assert.Equal((int)PropObj(PropObj(hero, "Sword"), "IconSlice"), swordIcon.SliceIndex);
        Assert.Contains("IronSword", LabelText(h.Scene, "SwordLabel"));

        Assert.True((bool)Call(hero, "EquipSpell", "FrostShard")!);
        Assert.Equal("FrostShard", RowName(PropObj(hero, "Spell")));
        Assert.Equal("FrostShard", (string)RunStatic("SpellRow"));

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
        Assert.Contains("IronSword", RunList("OwnedSwords"));
        Assert.Contains("IronSword", LabelText(h.Scene, "SwordLabel"));
        Assert.Contains("IronSword", LabelText(h.Scene, "MessageLabel"));

        // Armor pickup.
        TeleportNear(h, h.Scene.Entities.FindByName("PickupArmor")!, -14f, 0f);
        h.Tap(Keys.E);
        Assert.Null(h.Scene.Entities.FindByName("PickupArmor"));
        Assert.Equal("IronMail", RowName(PropObj(hero, "Armor")));
        Assert.Contains("IronMail", RunList("OwnedArmor"));
        Assert.Equal(120, Prop<int>(hero, "MaxHealth"));

        // Spell pickup.
        TeleportNear(h, h.Scene.Entities.FindByName("PickupSpell")!, -14f, 0f);
        h.Tap(Keys.E);
        Assert.Null(h.Scene.Entities.FindByName("PickupSpell"));
        Assert.Equal("FrostShard", RowName(PropObj(hero, "Spell")));
        Assert.Contains("FrostShard", RunList("OwnedSpells"));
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
        Assert.Equal("TheSunSigil", (string)RunStatic("ActiveQuestRow"));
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
        Assert.True((int)RunStatic("Kills") >= 1);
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
        Assert.True((int)RunStatic("Kills") == 0, "Slime should still be alive while attacking");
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
        Assert.Contains("SunSigil", RunList("OwnedRelics"));
        Assert.True(Prop<bool>(tracker, "IsComplete"));
        Assert.True(Prop<bool>(tracker, "RewardGranted"));
        Assert.Contains("Dawnbreaker", RunList("OwnedSwords"));
        Assert.Equal("Dawnbreaker", RowName(PropObj(h.Hero, "Sword")));
        Assert.Contains("Quest complete: The Sun Sigil", LabelText(h.Scene, "QuestLabel"));
        Assert.Contains("Dawnbreaker", LabelText(h.Scene, "MessageLabel"));
        var swordIcon = h.Scene.Entities.FindByName("SwordIcon")!.GetComponent<SpriteComponent>()!;
        Assert.Equal((int)PropObj(PropObj(h.Hero, "Sword"), "IconSlice"), swordIcon.SliceIndex);

        // Reward is granted exactly once even if the tracker runs again.
        Call(tracker, "AcceptQuest");
        Assert.Equal(1, RunList("OwnedSwords").Count(n => n == "Dawnbreaker"));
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
}
