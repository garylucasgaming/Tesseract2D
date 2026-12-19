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
/// Scripted end-to-end verification for the Card Roguelite template
/// (Templates/CardRoguelite). Loads the authored Run scene, Cards/Enemies/Relics
/// databases, run map graph, seed noise, battle timeline and assets from the
/// template project, then drives the controller and UI headlessly through
/// GameHost.RunFrames with a scripted input source: title/map/combat/reward/
/// result flow, real mouse clicks and drag-to-play, pure card rules math,
/// reward and relic routing, a full run to victory (including the boss enrage
/// phase), a defeat run, asset/license checks and audio/animation sanity.
/// </summary>
public sealed class CardRogueliteTemplateTests
{
    private static string ProjectRoot()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var projectRoot = Path.Combine(root, "Templates", "CardRoguelite");
        Assert.True(Directory.Exists(projectRoot), $"Template project not found at {projectRoot}");
        return projectRoot;
    }

    private static string GameplayAssemblyPath()
        => Path.Combine(ProjectRoot(), "Source", "CardRoguelite.Gameplay", "bin",
            "Debug", "net8.0", "CardRoguelite.Gameplay.dll");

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
            var csproj = Path.Combine(root, "Source", "CardRoguelite.Gameplay",
                "CardRoguelite.Gameplay.csproj");
            var projectFile = new FileInfo(csproj);
            if (projectFile.Exists && projectFile.LastWriteTimeUtc > newestScript)
                newestScript = projectFile.LastWriteTimeUtc;

            if (File.Exists(dll) && File.GetLastWriteTimeUtc(dll) >= newestScript)
                return;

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
                    $"Building the template's CardRoguelite.Gameplay assembly failed (exit {process.ExitCode}). Build tail:\n{tail}");
            }
        }
    }

    private static void LoadGameplayAssembly()
    {
        EnsureGameplayAssemblyBuilt();
        var dll = GameplayAssemblyPath();
        Assert.True(File.Exists(dll), $"Gameplay assembly not built at {dll}");
        // Register this gameplay assembly as the project's context so file
        // loads resolve same-named component types (EnemyDataComponent is
        // also defined by other templates) against the owning project.
        TypeResolver.RegisterContextAssembly(ProjectRoot(), Assembly.LoadFrom(dll));
    }

    private static Assembly GameplayAssembly()
    {
        LoadGameplayAssembly();
        return AppDomain.CurrentDomain.GetAssemblies()
            .First(a => a.GetName().Name == "CardRoguelite.Gameplay");
    }

    private static Database LoadDatabase(string name)
    {
        var root = ProjectRoot();
        var path = Path.Combine(root, "Content", "Assets", "Databases", name + ".database");
        var database = DatabaseSerializer.LoadDatabase(path, strict: true);
        Assert.NotNull(database);
        return database!;
    }

    private sealed class ScriptedInputSource : IInputSource
    {
        private readonly Func<InputSnapshot> _capture;
        public ScriptedInputSource(Func<InputSnapshot> capture) => _capture = capture;
        public InputSnapshot Capture() => _capture();
    }

    private sealed class InputScript
    {
        public Vector2 MousePosition { get; set; }
        public bool LeftButtonDown { get; set; }
        public HashSet<Keys> Keys { get; } = new();
        public Buttons PadButtons;

        public InputSnapshot Snapshot() => new(
            MousePosition,
            leftButtonDown: LeftButtonDown,
            new KeyboardState(Keys.ToArray()),
            gamePadState: new GamePadState(Vector2.Zero, Vector2.Zero, 0f, 0f, PadButtons),
            hasFocus: true);
    }

    private sealed class RogueliteHarness : IDisposable
    {
        public GameHost Host { get; }
        public InputScript Input { get; }
        public EngineContext Context { get; }
        public GameScene Scene => Host.Scene!;
        public object Controller => ScriptOf(Game, "CardRogueliteGame");
        public string Screen => Prop<string>(Controller, "Screen");
        public bool IsBusy => Prop<bool>(Controller, "_busy");
        public int Hp => Prop<int>(Controller, "Hp");

        public object? BattleOrNull => (object?)PropObj(Controller, "Battle");

        public object Battle => BattleOrNull
            ?? throw new InvalidOperationException("No active battle on the controller");

        public GameObject Game => FindEntity(Scene, "Game")
            ?? throw new InvalidOperationException("Game entity missing in " + Scene.SceneName);

        public object Shell
        {
            get
            {
                foreach (var entity in AllEntities(Scene))
                {
                    foreach (var component in entity.Components.Values)
                    {
                        if (component is ScriptComponent && component.GetType().Name == "RogueliteShell")
                            return component;
                    }
                }

                throw new InvalidOperationException("RogueliteShell entity missing in " + Scene.SceneName);
            }
        }

        public RogueliteHarness()
        {
            LoadGameplayAssembly();
            CallStatic("CardRogueliteRun", "ResetSerial");

            var root = ProjectRoot();
            Context = new EngineContext { CurrentProjectRoot = root, PlayState = true };
            Context.CurrentProjectManifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
            Input = new InputScript();
            var session = new SessionGlobals(Context, new ScriptedInputSource(() => Input.Snapshot()));
            Host = new GameHost(Context, session, new NullFrameRenderer());

            var database = new DatabaseManager();
            database.LoadAllDatabasesFromFolder(Context.DatabasePath);
            Host.LoadScene(Path.Combine(root, "Content", "Assets", "Scenes", "Run.scene"), database);

            var animSystem = Scene.Systems.GetSystem<AnimationSystem>()!;
            animSystem.SheetResolver = path => ResolveHeadlessSheet(Context, path);
            var treeSystem = Scene.Systems.GetSystem<AnimTreeSystem>()!;
            treeSystem.SheetResolver = path => ResolveHeadlessSheet(Context, path);

            Host.Render();
            Host.RunFrames(2, 1f / 60f);
        }

        public void Frames(int count, float dt = 1f / 60f) => Host.RunFrames(count, dt);

        public void WaitIdle(int maxFrames = 240, Action? perFrame = null)
        {
            for (var i = 0; i < maxFrames; i++)
            {
                Frames(1);
                perFrame?.Invoke();
                if (!IsBusy)
                    return;
            }
            throw new InvalidOperationException(
                $"Controller still busy after {maxFrames} frames (screen {Screen}).");
        }

        public void Click(Vector2 screenPosition)
        {
            Input.MousePosition = screenPosition;
            Input.LeftButtonDown = true;
            Frames(1);
            Input.LeftButtonDown = false;
            Frames(3);
        }

        public void ClickEntity(string entityName)
        {
            var entity = FindEntity(Scene, entityName)
                ?? throw new InvalidOperationException($"Entity {entityName} missing");
            var transform = entity.GetComponent<TransformComponent>()
                ?? throw new InvalidOperationException($"Entity {entityName} has no TransformComponent");
            Click(ScreenCenter(transform));
        }

        public void DragMouse(Vector2 from, Vector2 to)
        {
            Input.MousePosition = from;
            Input.LeftButtonDown = true;
            Frames(1);
            Input.MousePosition = to;
            Frames(1);
            Input.LeftButtonDown = false;
            Frames(1);
        }

        public void TapKey(Keys key)
        {
            Input.Keys.Add(key);
            Frames(1);
            Input.Keys.Remove(key);
            Frames(1);
        }

        public void TapPad(Buttons button)
        {
            Input.PadButtons |= button;
            Frames(1);
            Input.PadButtons &= ~button;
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

    // ---------------------------------------------------------------- reflection helpers

    private static IEnumerable<GameObject> AllEntities(GameScene scene)
    {
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null) continue;
            yield return entity;
            foreach (var child in entity.GetAllChildren())
            {
                if (child != null)
                    yield return child;
            }
        }
    }

    private static GameObject? FindEntity(GameScene scene, string name)
    {
        var direct = scene.Entities.FindByName(name);
        if (direct != null) return direct;
        return AllEntities(scene).FirstOrDefault(e => e.Name == name);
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

    private static T ComponentOf<T>(GameObject entity) where T : Engine.Core.ECS.GameComponent
        => entity.GetComponent<T>() ?? throw new InvalidOperationException($"{typeof(T).Name} missing on {entity.Name}");

    private static object? PropObj(object target, string name)
    {
        var type = target.GetType();
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var prop = type.GetProperty(name, flags);
        if (prop != null) return prop.GetValue(target);
        var field = type.GetField(name, flags)
            ?? throw new InvalidOperationException($"{type.Name}.{name} missing");
        return field.GetValue(target);
    }

    private static T Prop<T>(object target, string name) => (T)PropObj(target, name)!;

    private static void SetProp(object target, string name, object? value)
    {
        var type = target.GetType();
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var prop = type.GetProperty(name, flags);
        if (prop != null && prop.CanWrite)
        {
            prop.SetValue(target, value);
            return;
        }
        var field = type.GetField(name, flags)
            ?? throw new InvalidOperationException($"{type.Name}.{name} missing");
        field.SetValue(target, value);
    }

    private static object? Call(object target, string method, params object?[] args)
    {
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var type = target.GetType();
        MethodInfo? info;
        if (args.Length == 0)
        {
            info = type.GetMethod(method, flags, null, Type.EmptyTypes, null);
        }
        else
        {
            var argTypes = args.Select(a => a?.GetType() ?? typeof(object)).ToArray();
            info = type.GetMethods(flags).FirstOrDefault(m =>
                m.Name == method &&
                m.GetParameters().Length == args.Length &&
                m.GetParameters().Select(p => p.ParameterType).Zip(argTypes).All(t =>
                    t.First.IsAssignableFrom(t.Second)));
        }
        if (info == null)
            throw new InvalidOperationException($"{type.Name}.{method} missing");
        return info.Invoke(target, args);
    }

    private static object? CallStatic(string typeName, string method, params object?[] args)
    {
        var type = GameplayAssembly().GetType(typeName)
            ?? throw new InvalidOperationException($"Type {typeName} missing");
        var info = type.GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{typeName}.{method} missing");
        return info.Invoke(null, args);
    }

    private static Vector2 ScreenCenter(TransformComponent transform)
    {
        var topLeft = transform.WorldPosition - transform.OriginVector;
        var size = new Vector2(transform.SizeX * transform.ScaleX, transform.SizeY * transform.ScaleY);
        return topLeft + size * 0.5f;
    }

    private static string LabelText(GameScene scene, string entityName)
        => ComponentOf<LabelComponent>(FindEntity(scene, entityName)!).Text;

    private static string CurrentState(GameObject entity)
        => ComponentOf<StateComponent>(entity).CurrentState ?? string.Empty;

    private static void AssertUiTreeVisible(GameScene scene, string rootName, bool visible)
    {
        var root = FindEntity(scene, rootName)
            ?? throw new InvalidOperationException($"UI root {rootName} missing");
        var nodes = new List<GameObject> { root };
        nodes.AddRange(root.GetAllChildren().Where(c => c != null));
        var uiNodes = nodes
            .Where(n => n.GetComponent<UIElementComponent>() != null)
            .Distinct()
            .ToList();
        Assert.NotEmpty(uiNodes);
        foreach (var node in uiNodes)
        {
            // Doc 35 sec.3.1: screens hide via element state (IsActive is
            // honoured by both the canvas render and the hit-test), not scale
            // zero -- the transforms stay unit-scaled. isEnabled is not
            // asserted: presentation-only elements (labels, card art) stay
            // disabled while visible.
            var ui = node.GetComponent<UIElementComponent>()!;
            Assert.Equal(visible, ui.IsActive);
        }
    }

    // ---------------------------------------------------------------- gameplay/database helpers

    private sealed class CardInfo
    {
        public string Row = string.Empty;
        public string Type = string.Empty;
        public int Cost;
        public int Damage;
        public int Hits = 1;
        public int Block;
        public int Draw;
        public int EnergyGain;
        public int Heal;
        public int Poison;
        public int Strength;
        public int Metallicize;
    }

    private static DataComponent? FindCardRow(GameScene scene, string row)
        => scene.Database?.GetDatabaseByName("Cards")?.GetComponent(row);

    private static DataComponent FindEnemyRow(GameScene scene, string row)
        => scene.Database?.GetDatabaseByName("Enemies")?.GetComponent(row)
            ?? throw new InvalidOperationException($"Enemy row {row} missing");

    private static CardInfo ReadCard(GameScene scene, string row)
    {
        var data = FindCardRow(scene, row)
            ?? throw new InvalidOperationException($"Card row {row} missing");
        return new CardInfo
        {
            Row = data.DisplayName,
            Type = Prop<string>(data, "CardType"),
            Cost = Prop<int>(data, "Cost"),
            Damage = Prop<int>(data, "Damage"),
            Hits = Prop<int>(data, "Hits"),
            Block = Prop<int>(data, "Block"),
            Draw = Prop<int>(data, "Draw"),
            EnergyGain = Prop<int>(data, "EnergyGain"),
            Heal = Prop<int>(data, "Heal"),
            Poison = Prop<int>(data, "Poison"),
            Strength = Prop<int>(data, "Strength"),
            Metallicize = Prop<int>(data, "Metallicize"),
        };
    }

    private static object NewBattleState()
        => Activator.CreateInstance(GameplayAssembly().GetType("CardBattleState")!)!;

    private static object ResolveCard(object card, object state)
    {
        var method = GameplayAssembly().GetType("CardEffectSystem")!
            .GetMethod("ResolveCard", BindingFlags.Public | BindingFlags.Static)!;
        return method.Invoke(null, new[] { card, state })!;
    }

    // ---------------------------------------------------------------- AI helpers (actual game rules)

    private static readonly string[] RewardPriority =
    {
        "TwinSlash", "Cleave", "LuckyStrike", "Fireball", "VoidBolt", "SoulSiphon",
        "PoisonDagger", "BattleTrance", "ThornAura", "Surge", "Focus", "IronWall", "Mend",
    };

    private static string ChooseReward(IReadOnlyList<string> choices)
    {
        foreach (var preferred in RewardPriority)
        {
            if (choices.Contains(preferred))
                return preferred;
        }
        return choices[0];
    }

    private static string PickReward(RogueliteHarness h, Func<IReadOnlyList<string>, string>? chooser = null)
    {
        Assert.Equal("Reward", h.Screen);
        var choices = Prop<IReadOnlyList<string>>(h.Controller, "RewardChoices");
        Assert.Equal(3, choices.Count);
        var pick = (chooser ?? ChooseReward)(choices);
        var slot = -1;
        for (var i = 0; i < choices.Count; i++)
        {
            if (choices[i] == pick)
            {
                slot = i;
                break;
            }
        }
        Assert.True(slot >= 0, $"Reward choice {pick} not in [{string.Join(",", choices)}]");
        h.Frames(2);
        h.ClickEntity("RewardCard_" + slot);
        Assert.Equal("Map", h.Screen);
        return pick;
    }

    private static int MaxDamageForTurn(List<CardInfo> attacks, int energy, int strength)
    {
        energy = Math.Max(0, energy);
        var dp = new int[energy + 1];
        foreach (var card in attacks)
        {
            var damage = Math.Max(0, (card.Damage + strength) * Math.Max(1, card.Hits));
            for (var e = energy; e >= card.Cost; e--)
                dp[e] = Math.Max(dp[e], dp[e - card.Cost] + damage);
        }
        return dp.Max();
    }

    private static bool TryPlayAiCard(RogueliteHarness h, bool useBlock, Dictionary<string, int> rowCounts, out string playedRow)
    {
        playedRow = string.Empty;
        if (h.Screen != "Combat" || h.IsBusy)
            return false;
        var battle = h.Battle;
        var scene = h.Scene;
        var hand = new List<string>(Prop<List<string>>(battle, "Hand"));
        if (hand.Count == 0)
            return false;

        var energy = Prop<int>(battle, "Energy");
        var playable = hand
            .Select(row => ReadCard(scene, row))
            .Where(card => card.Cost <= energy)
            .Where(card => !rowCounts.TryGetValue(card.Row, out var count) ||
                           count < (card.Damage > 0 ? 8 : 4))
            .ToList();
        if (playable.Count == 0)
            return false;

        var strength = Prop<int>(battle, "Strength");
        var playerBlock = Prop<int>(battle, "PlayerBlock");
        var metallicize = Prop<int>(battle, "Metallicize");
        var playerHp = Prop<int>(battle, "PlayerHp");
        var playerMaxHp = Prop<int>(battle, "PlayerMaxHp");
        var enemyHp = Prop<int>(battle, "EnemyHp");
        var enemyBlock = Prop<int>(battle, "EnemyBlock");
        var enemyPoison = Prop<int>(battle, "EnemyPoison");
        var enemyRow = FindEnemyRow(scene, Prop<string>(battle, "EnemyRowKey"));
        var intent = (int)Call(battle, "IntentDamage", enemyRow)!;
        var incoming = Math.Max(0, intent - Math.Max(0, playerBlock + metallicize));

        string? pick = null;

        // 1) Free cards first: energy gain, then damage, then draw.
        var free = playable.Where(c => c.Cost == 0).ToList();
        if (free.Count > 0)
        {
            pick = free
                .OrderByDescending(c => c.EnergyGain > 0 ? 10 : 0)
                .ThenByDescending(c => c.Damage > 0 ? 5 : 0)
                .ThenByDescending(c => c.Draw > 0 ? 3 : 0)
                .ThenByDescending(c => c.Block > 0 ? 2 : 0)
                .First().Row;
        }

        // 2) Finish the enemy if this hand has lethal damage through its block.
        var attacks = playable.Where(c => c.Damage > 0).ToList();
        var lethal = MaxDamageForTurn(attacks, energy, strength) >= enemyHp + enemyBlock;
        if (pick == null && lethal && attacks.Count > 0)
        {
            pick = attacks
                .OrderByDescending(c => (c.Damage + strength) * Math.Max(1, c.Hits))
                .ThenByDescending(c => c.Damage)
                .First().Row;
        }

        // 3) Block incoming damage when it matters (the enemy dies before acting on lethal/poison).
        var poisonKills = enemyHp > 0 && enemyPoison >= enemyHp;
        if (pick == null && useBlock && !lethal && !poisonKills && incoming > 0 &&
            (incoming >= 3 || playerHp <= 25))
        {
            var block = playable.Where(c => c.Block > 0)
                .Select(c => new { Card = c, Gain = Math.Min(c.Block, incoming) })
                .Where(x => x.Gain > 0)
                .OrderByDescending(x => (float)x.Gain / Math.Max(1, x.Card.Cost))
                .ThenByDescending(x => x.Gain)
                .FirstOrDefault();
            pick = block?.Card.Row;
        }

        // 4) Persistent powers pay off in longer fights.
        if (pick == null && enemyHp > 8)
        {
            var power = playable
                .Where(c => c.Strength > 0 || c.Metallicize > 0)
                .OrderByDescending(c => c.Strength * 4 + c.Metallicize * 2)
                .FirstOrDefault();
            pick = power?.Row;
        }

        // 5) Heal when hurt.
        if (pick == null && playerHp <= playerMaxHp - 4)
        {
            var heal = playable
                .Where(c => c.Heal > 0 && c.Damage == 0)
                .OrderByDescending(c => c.Heal)
                .FirstOrDefault();
            pick = heal?.Row;
        }

        // 6) Attacks by damage per energy.
        if (pick == null && attacks.Count > 0)
        {
            pick = attacks
                .OrderByDescending(c =>
                    ((c.Damage + strength) * Math.Max(1, c.Hits) + c.Poison * 1.5f) / Math.Max(1, c.Cost))
                .ThenByDescending(c => (c.Damage + strength) * Math.Max(1, c.Hits))
                .First().Row;
        }

        // 7) Leftover block skill when requested.
        if (pick == null && useBlock)
        {
            pick = playable.Where(c => c.Cost > 0 && c.Block > 0)
                .OrderByDescending(c => c.Block)
                .FirstOrDefault()?.Row;
        }

        if (pick == null)
            return false;

        var before = Prop<int>(h.Controller, "CardsPlayed");
        Call(h.Controller, "TryPlayCard", pick);
        if (Prop<int>(h.Controller, "CardsPlayed") <= before)
            return false;
        playedRow = pick;
        return true;
    }

    private static void FightCombat(RogueliteHarness h, bool useBlock, Action? perFrame = null)
    {
        for (var turn = 0; turn < 40 && h.Screen == "Combat"; turn++)
        {
            var rowCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var plays = 0; plays < 30 && h.Screen == "Combat"; plays++)
            {
                if (!TryPlayAiCard(h, useBlock, rowCounts, out var playedRow))
                    break;
                rowCounts[playedRow] = rowCounts.TryGetValue(playedRow, out var count) ? count + 1 : 1;
                h.WaitIdle(240, perFrame);
            }

            if (h.Screen != "Combat")
                break;

            Call(h.Controller, "RequestEndTurn");
            if (h.Screen == "Combat" && h.IsBusy)
                h.WaitIdle(300, perFrame);
            else if (h.Screen == "Combat")
            {
                h.Frames(1);
                perFrame?.Invoke();
            }
        }
        Assert.NotEqual("Combat", h.Screen);
    }

    // ------------------------------------------------------------------ tests

    [Fact]
    public void ManifestDatabasesGraphNoiseInputAndSceneAreValid()
    {
        var root = ProjectRoot();
        var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(root));
        Assert.Contains("Content/Assets/Scenes/Run.scene", manifest.RegisteredScenes);
        Assert.Equal("Content/Assets/Scenes/Run.scene", manifest.StartupScene);
        Assert.Equal(1280, manifest.Rendering.TargetWidth);
        Assert.Equal(720, manifest.Rendering.TargetHeight);
        Assert.Equal("DesktopGL", manifest.Rendering.GraphicsBackend);

        LoadGameplayAssembly();
        TypeResolver.ClearCache();

        var cards = LoadDatabase("Cards");
        Assert.Equal("Cards", cards.Name);
        Assert.Equal("CardDataComponent", cards.DatabaseType);
        Assert.Equal(16, cards.ComponentDatabase.Count);
        Assert.All(cards.ComponentDatabase.Values, row => Assert.Equal("CardDataComponent", row.GetType().Name));
        var cardRows = cards.ComponentDatabase.Values.Select(r => r.DisplayName).ToList();
        foreach (var starter in new[] { "Strike", "Guard", "Spark" })
            Assert.Contains(starter, cardRows);
        Assert.True(cardRows.Distinct(StringComparer.OrdinalIgnoreCase).Count() == cardRows.Count);
        var rewardPool = cards.ComponentDatabase.Values
            .Where(row => !string.Equals((string)PropObj(row, "Rarity")!, "Basic", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.True(rewardPool.Count >= 10, $"Reward pool too small: {rewardPool.Count}");
        Assert.Equal(13, rewardPool.Count);

        var enemies = LoadDatabase("Enemies");
        Assert.Equal("Enemies", enemies.Name);
        Assert.Equal("EnemyDataComponent", enemies.DatabaseType);
        Assert.Equal(4, enemies.ComponentDatabase.Count);
        Assert.All(enemies.ComponentDatabase.Values, row => Assert.Equal("EnemyDataComponent", row.GetType().Name));
        var enemyRows = enemies.ComponentDatabase.Values.Select(r => r.DisplayName).ToList();
        foreach (var expected in new[] { "GoblinScout", "Sporeling", "BoneGolem", "LichKing" })
            Assert.Contains(expected, enemyRows);
        var lich = enemies.GetComponent("LichKing")!;
        Assert.True(Prop<bool>(lich, "IsBoss"));
        Assert.Equal(70, Prop<int>(lich, "MaxHp"));
        foreach (var name in new[] { "GoblinScout", "Sporeling", "BoneGolem" })
        {
            var row = enemies.GetComponent(name)!;
            Assert.False(Prop<bool>(row, "IsBoss"));
            Assert.False(string.IsNullOrWhiteSpace(Prop<string>(row, "Pattern")));
        }

        var relics = LoadDatabase("Relics");
        Assert.Equal("Relics", relics.Name);
        Assert.Equal("RelicDataComponent", relics.DatabaseType);
        Assert.Single(relics.ComponentDatabase);
        var emberIdol = relics.GetComponent("EmberIdol")!;
        Assert.Equal("RelicDataComponent", emberIdol.GetType().Name);
        Assert.Equal(1, Prop<int>(emberIdol, "BonusEnergyFirstTurn"));

        var allRows = new List<DataComponent>();
        allRows.AddRange(cards.ComponentDatabase.Values);
        allRows.AddRange(enemies.ComponentDatabase.Values);
        allRows.AddRange(relics.ComponentDatabase.Values);
        Assert.Equal(21, allRows.Count);
        Assert.Equal(allRows.Count, allRows.Select(r => r.AssetID).Distinct().Count());
        Assert.DoesNotContain(Guid.Empty, allRows.Select(r => r.AssetID));

        // Graph asset (6 rooms / 8 flow edges).
        var graph = GraphSerializer.Load(Path.Combine(root, "Content", "Assets", "Graphs", "run_map.graph"));
        Assert.Equal("run_map", graph.Name);
        Assert.Equal(6, graph.Nodes.Count);
        Assert.Equal(8, graph.Edges.Count);
        var nodeIds = graph.Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var expected in new[] { "goblin_scout", "spore_cavern", "campfire", "bone_colosseum", "cursed_vault", "lich_throne" })
            Assert.Contains(expected, nodeIds);
        Assert.All(graph.Edges, edge =>
        {
            Assert.Contains(edge.FromNode, nodeIds);
            Assert.Contains(edge.ToNode, nodeIds);
            Assert.Equal("out", edge.FromPort);
            Assert.Equal("in", edge.ToPort);
        });
        Assert.Equal("battle", graph.FindNode("goblin_scout")!.Properties["kind"]!.ToString());
        Assert.Equal("GoblinScout", graph.FindNode("goblin_scout")!.Properties["encounter"]!.ToString());
        Assert.Equal("rest", graph.FindNode("campfire")!.Properties["kind"]!.ToString());
        Assert.Equal("elite", graph.FindNode("bone_colosseum")!.Properties["kind"]!.ToString());
        Assert.Equal("treasure", graph.FindNode("cursed_vault")!.Properties["kind"]!.ToString());
        Assert.Equal("boss", graph.FindNode("lich_throne")!.Properties["kind"]!.ToString());
        Assert.Equal("LichKing", graph.FindNode("lich_throne")!.Properties["encounter"]!.ToString());

        // Noise asset parses and the sampler is deterministic and normalized to [0,1].
        var noisePath = Path.Combine(root, "Content", "Assets", "Noises", "run_seed.noise");
        var noiseGraph = NoiseGraphSerializer.Load(noisePath);
        Assert.NotEmpty(noiseGraph.Nodes);
        Assert.Contains(noiseGraph.Nodes, n => n.Id == "base_noise");
        var context = new EngineContext { CurrentProjectRoot = root };
        var noise = new NoiseComponent { NoisePath = "run_seed" };
        Assert.True(noise.TryGetSampler(out var sampler, context));
        Assert.NotNull(sampler);
        var first = sampler!.Sample01(1.25f, 2.5f);
        Assert.Equal(first, sampler.Sample01(1.25f, 2.5f), 5);
        Assert.InRange(first, 0f, 1f);
        var samples = new[] { (0.1f, 0.2f), (1.7f, 3.2f), (4.4f, 5.5f), (9.9f, 1.1f) }
            .Select(p => sampler.Sample01(p.Item1, p.Item2))
            .ToList();
        Assert.All(samples, s => Assert.InRange(s, 0f, 1f));
        Assert.True(samples.Distinct().Count() > 1,
            "Noise samples did not vary: " + string.Join(",", samples));

        // Input map.
        var map = GameplayInputActionMapSerializer.Load(
            Path.Combine(root, "Content", "GameplayInput.inputactions"));
        foreach (var action in new[] { "Confirm", "EndTurn", "Restart" })
            Assert.True(map.TryGet(action, out _), $"Missing input action {action}");
        map.TryGet("Confirm", out var confirm);
        Assert.Contains(confirm.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Enter");
        Assert.Contains(confirm.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Space");
        map.TryGet("EndTurn", out var endTurn);
        Assert.Contains(endTurn.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "E");
        map.TryGet("Restart", out var restart);
        Assert.Contains(restart.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "R");

        // Scene loads cleanly with the gameplay systems bound.
        using var h = new RogueliteHarness();
        Assert.Equal("Run", h.Scene.SceneName);
        var game = h.Game;
        Assert.Contains(game.Components.Values, c => c.GetType().Name == "CardEffectQueueComponent");
        Assert.Contains(game.Components.Values, c => c.GetType().Name == "CardRogueliteGame");
        var graphComp = ComponentOf<GraphComponent>(game);
        Assert.Equal("run_map", graphComp.GraphPath);
        Assert.True(graphComp.TryGetGraph(out var boundGraph, h.Context));
        Assert.Equal(6, boundGraph!.Nodes.Count);
        var noiseComp = ComponentOf<NoiseComponent>(game);
        Assert.Equal("run_seed", noiseComp.NoisePath);
        Assert.True(noiseComp.TryGetSampler(out _, h.Context));
        var timelineComp = ComponentOf<TimelineComponent>(game);
        Assert.Equal("battle_flow", timelineComp.TimelinePath);
        Assert.True(timelineComp.TryGetTimeline(out var timeline, h.Context));
        Assert.Equal(2, timeline!.Chains.Count);
    }

    [Fact]
    public void InitialStateShowsTitleAndHidesOtherScreensAndActors()
    {
        using var h = new RogueliteHarness();
        Assert.Equal("Title", h.Screen);
        Assert.Null(h.BattleOrNull);
        Assert.Equal(0, Prop<int>(h.Controller, "HandCount"));
        Assert.Empty(Prop<IReadOnlyList<string>>(h.Controller, "Deck"));

        Assert.Equal("ARCANE SPIRE", LabelText(h.Scene, "TitleHeadingLabel"));
        Assert.Equal("A compact deckbuilding roguelite", LabelText(h.Scene, "TitleSubtitleLabel"));
        Assert.Equal("START RUN", LabelText(h.Scene, "StartRunLabel"));
        Assert.Contains("16 CARDS", LabelText(h.Scene, "TitleFooterLabel"));
        Assert.Contains("4 FOES", LabelText(h.Scene, "TitleFooterLabel"));
        Assert.Contains("1 RELIC", LabelText(h.Scene, "TitleFooterLabel"));
        Assert.Contains("Drag a card", LabelText(h.Scene, "TitleControlsLabel"));
        Assert.Contains("End Turn", LabelText(h.Scene, "TitleControlsLabel"));
        var startButton = FindEntity(h.Scene, "TitleButton")!;
        var startScript = TryScriptOf(startButton, "RogueliteButton");
        Assert.NotNull(startScript);
        Assert.Equal("start", Prop<string>(startScript!, "Action"));

        AssertUiTreeVisible(h.Scene, "TitleRoot", visible: true);
        AssertUiTreeVisible(h.Scene, "MapRoot", visible: false);
        AssertUiTreeVisible(h.Scene, "CombatRoot", visible: false);
        AssertUiTreeVisible(h.Scene, "RewardRoot", visible: false);
        AssertUiTreeVisible(h.Scene, "ResultRoot", visible: false);

        var titleCenter = ScreenCenter(ComponentOf<TransformComponent>(startButton));
        Assert.Equal(640f, titleCenter.X, 1f);
        Assert.Equal(363f, titleCenter.Y, 1f);

        foreach (var actor in new[] { "Hero", "Enemy", "BossAura" })
        {
            var transform = ComponentOf<TransformComponent>(FindEntity(h.Scene, actor)!);
            Assert.Equal(0f, transform.ScaleX);
            Assert.Equal(0f, transform.ScaleY);
        }
    }

    [Fact]
    public void ClickingStartButtonOpensMapWithStarterDeck()
    {
        using var h = new RogueliteHarness();
        h.ClickEntity("TitleButton");

        Assert.Equal("Map", h.Screen);
        Assert.Equal(50, h.Hp);
        Assert.Equal(50, Prop<int>(h.Controller, "MaxHp"));
        var deck = Prop<IReadOnlyList<string>>(h.Controller, "Deck");
        Assert.Equal(8, deck.Count);
        Assert.Equal(4, deck.Count(c => c == "Strike"));
        Assert.Equal(3, deck.Count(c => c == "Guard"));
        Assert.Equal(1, deck.Count(c => c == "Spark"));
        Assert.NotEqual(0, Prop<int>(h.Controller, "RunSeed"));
        Assert.True(Prop<int>(h.Controller, "RunNumber") >= 1);
        Assert.Equal(0, Prop<int>(h.Controller, "HandCount"));
        Assert.Null(h.BattleOrNull);
        Assert.Equal(string.Empty, Prop<string>(h.Controller, "RelicRow"));

        AssertUiTreeVisible(h.Scene, "TitleRoot", visible: false);
        AssertUiTreeVisible(h.Scene, "MapRoot", visible: true);
        AssertUiTreeVisible(h.Scene, "CombatRoot", visible: false);
        AssertUiTreeVisible(h.Scene, "RewardRoot", visible: false);
        AssertUiTreeVisible(h.Scene, "ResultRoot", visible: false);

        foreach (var room in new[] { "goblin_scout", "spore_cavern", "campfire", "bone_colosseum", "cursed_vault", "lich_throne" })
        {
            var button = ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_" + room)!);
            Assert.Equal(room == "goblin_scout", button.isEnabled);
            Assert.NotNull(FindEntity(h.Scene, "MapNodeTitle_" + room));
            Assert.NotNull(FindEntity(h.Scene, "MapNodeKind_" + room));
        }

        var mapNodeCenter = ScreenCenter(ComponentOf<TransformComponent>(
            FindEntity(h.Scene, "MapNode_goblin_scout")!));
        Assert.Equal(640f, mapNodeCenter.X, 1f);
        Assert.Equal(528f, mapNodeCenter.Y, 1f);

        Assert.Equal("CHOOSE YOUR PATH", LabelText(h.Scene, "MapTitleLabel"));
        Assert.Contains("HP 50/50", LabelText(h.Scene, "MapHpLabel"));
        Assert.Contains("DECK 8", LabelText(h.Scene, "MapHpLabel"));
        Assert.Contains("RELIC", LabelText(h.Scene, "MapHpLabel"));
        Assert.Contains("ROOM 0/6", LabelText(h.Scene, "MapProgressLabel"));
        Assert.Contains("CARDS PLAYED 0", LabelText(h.Scene, "MapProgressLabel"));
        Assert.Contains("Choose a room", LabelText(h.Scene, "MapMessageLabel"));
        Assert.Equal("Goblin Scout", LabelText(h.Scene, "MapNodeTitle_goblin_scout"));
        Assert.Contains("BATTLE", LabelText(h.Scene, "MapNodeKind_goblin_scout"));
        Assert.Contains("OPEN", LabelText(h.Scene, "MapNodeKind_goblin_scout"));
        Assert.Contains("REST", LabelText(h.Scene, "MapNodeKind_campfire"));
        Assert.Contains("LOCKED", LabelText(h.Scene, "MapNodeKind_campfire"));
    }

    [Fact]
    public void ClickingGoblinScoutNodeStartsCombat()
    {
        using var h = new RogueliteHarness();
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");

        Assert.Equal("Combat", h.Screen);
        Assert.Equal("goblin_scout", Prop<string>(h.Controller, "CurrentRoomId"));
        var battle = h.Battle;
        Assert.Equal("GoblinScout", Prop<string>(battle, "EnemyRowKey"));
        Assert.Equal("Goblin Scout", Prop<string>(battle, "EnemyTitle"));
        Assert.False(Prop<bool>(battle, "EnemyIsBoss"));
        Assert.False(Prop<bool>(battle, "EnemyIsElite"));
        Assert.Equal(26, Prop<int>(battle, "EnemyHp"));
        Assert.Equal(26, Prop<int>(battle, "EnemyMaxHp"));
        Assert.Equal(0, Prop<int>(battle, "EnemyBlock"));
        Assert.Equal(50, Prop<int>(battle, "PlayerHp"));
        Assert.Equal(50, Prop<int>(battle, "PlayerMaxHp"));
        Assert.Equal(3, Prop<int>(battle, "Energy"));
        Assert.Equal(3, Prop<int>(battle, "MaxEnergy"));
        Assert.Equal(1, Prop<int>(battle, "TurnNumber"));
        Assert.Equal(0, Prop<int>(battle, "PlayerBlock"));
        var hand = Prop<List<string>>(battle, "Hand");
        Assert.Equal(5, hand.Count);
        Assert.Equal(5, Prop<int>(h.Controller, "HandCount"));
        Assert.Equal(3, Prop<List<string>>(battle, "DrawPile").Count);
        Assert.Empty(Prop<List<string>>(battle, "DiscardPile"));
        Assert.Equal(8, Prop<List<string>>(battle, "Deck").Count);

        for (var i = 0; i < hand.Count; i++)
        {
            var cardEntity = FindEntity(h.Scene, "HandCard_" + i);
            Assert.NotNull(cardEntity);
            var view = ScriptOf(cardEntity!, "CardView");
            Assert.Equal(hand[i], Prop<string>(view, "CardRow"));
            Assert.Equal(i, Prop<int>(view, "HandIndex"));
            Assert.False(Prop<bool>(view, "IsReward"));
            Assert.NotNull(PropObj(view, "Drag"));
            Assert.NotNull(PropObj(view, "CardTransform"));
            var t = ComponentOf<TransformComponent>(cardEntity!);
            Assert.Equal(TransformComponent.TransformOrigin.Center, t.Origin);
            Assert.Equal(164f, t.SizeX);
            Assert.Equal(224f, t.SizeY);
        }

        Assert.Equal("Hero", FindEntity(h.Scene, "Hero")!.Name);
        var heroTransform = ComponentOf<TransformComponent>(FindEntity(h.Scene, "Hero")!);
        Assert.True(heroTransform.ScaleX > 0f && heroTransform.ScaleY > 0f);
        var enemy = FindEntity(h.Scene, "Enemy")!;
        var enemyTransform = ComponentOf<TransformComponent>(enemy);
        Assert.True(enemyTransform.ScaleX > 0f && enemyTransform.ScaleY > 0f);
        var bossAuraTransform = ComponentOf<TransformComponent>(FindEntity(h.Scene, "BossAura")!);
        Assert.Equal(0f, bossAuraTransform.ScaleX);

        var enemySprite = ComponentOf<SpriteComponent>(enemy);
        Assert.Equal("actors", enemySprite.SpriteSheetPath);
        Assert.Equal(5, enemySprite.SliceIndex);
        var enemyAnimation = ComponentOf<AnimationComponent>(enemy);
        Assert.Equal("actors", enemyAnimation.SpriteSheetPath);
        Assert.Equal(new[] { 5, 6 }, enemyAnimation.Frames.ToArray());
        Assert.True(enemyAnimation.Fps > 0f);
        Assert.True(enemyAnimation.Playing);
        Assert.Equal("enemy_fx", ComponentOf<ShaderComponent>(enemy).EffectPath);
        Assert.Equal(76f, enemyTransform.SizeX);

        var game = h.Game;
        Assert.Equal("battle_flow", ComponentOf<TimelineComponent>(game).TimelinePath);
        Assert.Equal("run_map", ComponentOf<GraphComponent>(game).GraphPath);
        Assert.Equal("run_seed", ComponentOf<NoiseComponent>(game).NoisePath);
        Assert.Contains(game.Components.Values, c => c.GetType().Name == "CardEffectQueueComponent");

        AssertUiTreeVisible(h.Scene, "TitleRoot", visible: false);
        AssertUiTreeVisible(h.Scene, "MapRoot", visible: false);
        AssertUiTreeVisible(h.Scene, "CombatRoot", visible: true);
        AssertUiTreeVisible(h.Scene, "RewardRoot", visible: false);
        AssertUiTreeVisible(h.Scene, "ResultRoot", visible: false);

        var playZoneCenter = ScreenCenter(ComponentOf<TransformComponent>(FindEntity(h.Scene, "PlayZone")!));
        Assert.Equal(640f, playZoneCenter.X, 1f);
        Assert.Equal(298f, playZoneCenter.Y, 1f);

        Assert.Equal("50/50", LabelText(h.Scene, "HpLabel"));
        Assert.Equal(string.Empty, LabelText(h.Scene, "BlockLabel"));
        Assert.Equal("3/3", LabelText(h.Scene, "EnergyLabel"));
        Assert.Contains("TURN 1", LabelText(h.Scene, "TurnLabel"));
        Assert.Contains("DRAW 3", LabelText(h.Scene, "TurnLabel"));
        Assert.Contains("DISCARD 0", LabelText(h.Scene, "TurnLabel"));
        Assert.Contains("RELIC", LabelText(h.Scene, "RelicLabel"));
        Assert.Equal("Goblin Scout", LabelText(h.Scene, "EnemyNameLabel"));
        Assert.Contains("26/26", LabelText(h.Scene, "EnemyHpLabel"));
        Assert.Contains("Attack 6", LabelText(h.Scene, "EnemyIntentLabel"));
        Assert.Contains("Goblin Scout", LabelText(h.Scene, "CombatLogLabel"));
        Assert.Equal("END TURN [E]", LabelText(h.Scene, "EndTurnButtonLabel"));
    }

    [Fact]
    public void DraggingAHandCardOntoPlayZoneResolvesTheCard()
    {
        using var h = new RogueliteHarness();
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        Assert.Equal("Combat", h.Screen);
        h.Frames(4);

        var ctl = h.Controller;
        var battle = h.Battle;
        var hand = new List<string>(Prop<List<string>>(battle, "Hand"));
        var chosenIndex = hand.FindIndex(row => row == "Strike" || row == "Spark");
        if (chosenIndex < 0)
        {
            var energy = Prop<int>(battle, "Energy");
            chosenIndex = hand.FindIndex(row => ReadCard(h.Scene, row).Cost <= energy);
        }
        Assert.True(chosenIndex >= 0, "No playable card found in opening hand: " + string.Join(",", hand));

        var row = hand[chosenIndex];
        var info = ReadCard(h.Scene, row);
        var energyBefore = Prop<int>(battle, "Energy");
        var enemyHpBefore = Prop<int>(battle, "EnemyHp");
        var enemyBlockBefore = Prop<int>(battle, "EnemyBlock");
        var playerBlockBefore = Prop<int>(battle, "PlayerBlock");
        var strengthBefore = Prop<int>(battle, "Strength");
        var playedBefore = Prop<int>(ctl, "CardsPlayed");

        var handEntity = FindEntity(h.Scene, "HandCard_" + chosenIndex)!;
        Assert.Equal(row, Prop<string>(ScriptOf(handEntity, "CardView"), "CardRow"));
        var start = ScreenCenter(ComponentOf<TransformComponent>(handEntity));
        var playZone = ComponentOf<TransformComponent>(FindEntity(h.Scene, "PlayZone")!);
        var drop = ScreenCenter(playZone);
        Assert.Equal(640f, drop.X, 1f);
        Assert.Equal(298f, drop.Y, 1f);

        h.DragMouse(start, drop);
        h.Frames(30);

        Assert.Equal("Combat", h.Screen);
        battle = h.Battle;
        Assert.Equal(playedBefore + 1, Prop<int>(ctl, "CardsPlayed"));
        Assert.False(h.IsBusy);
        Assert.False(Prop<bool>(ctl, "_pendingResolution"));
        Assert.Contains(row, Prop<List<string>>(battle, "DiscardPile"));
        Assert.Equal(energyBefore - info.Cost, Prop<int>(battle, "Energy"));
        Assert.Equal(hand.Count - 1, Prop<int>(ctl, "HandCount"));
        var newHand = Prop<List<string>>(battle, "Hand");
        Assert.Equal(hand.Count - 1, newHand.Count);
        Assert.Equal(hand.Where((_, i) => i != chosenIndex).ToList(), newHand);

        if (info.Damage > 0)
        {
            var perHit = Math.Max(0, info.Damage + strengthBefore);
            var damage = Math.Max(0, perHit * Math.Max(1, info.Hits) - enemyBlockBefore);
            Assert.Equal(enemyHpBefore - damage, Prop<int>(battle, "EnemyHp"));
        }
        else if (info.Block > 0)
        {
            Assert.Equal(playerBlockBefore + info.Block, Prop<int>(battle, "PlayerBlock"));
        }

        for (var i = 0; i < newHand.Count; i++)
        {
            var entity = FindEntity(h.Scene, "HandCard_" + i);
            Assert.NotNull(entity);
            Assert.Equal(newHand[i], Prop<string>(ScriptOf(entity!, "CardView"), "CardRow"));
        }
        var timeline = ComponentOf<TimelineComponent>(h.Game);
        Assert.Empty(timeline.ActiveChains);
        Assert.Contains($"{Prop<int>(battle, "Energy")}/{Prop<int>(battle, "MaxEnergy")}",
            LabelText(h.Scene, "EnergyLabel"));
        Assert.False(string.IsNullOrWhiteSpace(LabelText(h.Scene, "CombatLogLabel")));
    }

    [Fact]
    public void NumberKeyHotkeysPlayTheMatchingLeftToRightHandCard()
    {
        using var h = new RogueliteHarness();
        Assert.Contains("[1]-[8]", LabelText(h.Scene, "TitleControlsLabel"));
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        Assert.Equal("Combat", h.Screen);
        h.Frames(4);

        var ctl = h.Controller;
        var battle = h.Battle;
        var hand = Prop<List<string>>(battle, "Hand").ToList();
        Assert.True(hand.Count >= 2);

        // Each hand card shows its left-to-right hotkey digit.
        for (var i = 0; i < hand.Count; i++)
        {
            var cardEntity = FindEntity(h.Scene, "HandCard_" + i)!;
            var hotkey = cardEntity.GetAllChildren()
                .FirstOrDefault(c => c != null && c.Name.StartsWith("CardHotkey_", StringComparison.Ordinal));
            Assert.NotNull(hotkey);
            Assert.Equal((i + 1).ToString(), ComponentOf<LabelComponent>(hotkey!).Text);
        }
        Assert.Contains("PRESS 1-8", LabelText(h.Scene, "PlayZoneLabel"));

        var energyBefore = Prop<int>(battle, "Energy");
        var slot = hand.FindIndex(row => ReadCard(h.Scene, row).Cost <= energyBefore);
        Assert.InRange(slot, 0, hand.Count - 1);
        var row = hand[slot];
        var cost = ReadCard(h.Scene, row).Cost;
        var playedBefore = Prop<int>(ctl, "CardsPlayed");

        h.TapKey(DigitKey(slot + 1));
        h.WaitIdle(240);

        battle = h.Battle;
        Assert.Equal("Combat", h.Screen);
        Assert.Equal(playedBefore + 1, Prop<int>(ctl, "CardsPlayed"));
        Assert.Equal(energyBefore - cost, Prop<int>(battle, "Energy"));
        Assert.Contains(row, Prop<List<string>>(battle, "DiscardPile"));
        var newHand = Prop<List<string>>(battle, "Hand");
        Assert.Equal(hand.Where((_, index) => index != slot).ToList(), newHand);
        Assert.Equal(newHand.Count, Prop<int>(ctl, "HandCount"));
        for (var i = 0; i < newHand.Count; i++)
        {
            var cardEntity = FindEntity(h.Scene, "HandCard_" + i);
            Assert.NotNull(cardEntity);
            var view = ScriptOf(cardEntity!, "CardView");
            Assert.Equal(newHand[i], Prop<string>(view, "CardRow"));
            Assert.Equal(i, Prop<int>(view, "HandIndex"));
            var hotkey = cardEntity!.GetAllChildren()
                .FirstOrDefault(c => c != null && c.Name.StartsWith("CardHotkey_", StringComparison.Ordinal));
            Assert.NotNull(hotkey);
            Assert.Equal((i + 1).ToString(), ComponentOf<LabelComponent>(hotkey!).Text);
        }

        // A digit with no card in that slot (4 cards left, key 8) is ignored.
        var cardsAfter = Prop<int>(ctl, "CardsPlayed");
        var energyAfter = Prop<int>(battle, "Energy");
        h.TapKey(Keys.D8);
        h.Frames(3);
        Assert.Equal(cardsAfter, Prop<int>(ctl, "CardsPlayed"));
        Assert.Equal(energyAfter, Prop<int>(h.Battle, "Energy"));
        Assert.Equal(newHand, Prop<List<string>>(h.Battle, "Hand"));
        Assert.False(h.IsBusy);
    }

    [Fact]
    public void EightCardHandLayoutStaysInsideViewportWithoutClipping()
    {
        // Pure spacing formula (doc 35 sec.11 multi-resolution): cards keep
        // the authored 166f spacing while the fan fits, then compress to
        // (viewportWidth - 2*margin - cardWidth) / (count - 1).
        Assert.Equal(166.0, (double)(float)CallStatic("CardView", "HandSpacingFor", 1, 1280f), 2);
        Assert.Equal(166.0, (double)(float)CallStatic("CardView", "HandSpacingFor", 7, 1280f), 2);
        var eightAt1280 = (float)CallStatic("CardView", "HandSpacingFor", 8, 1280f);
        Assert.InRange(eightAt1280, 150f, 166f);
        var eightAt960 = (float)CallStatic("CardView", "HandSpacingFor", 8, 960f);
        Assert.True(eightAt960 < eightAt1280, "spacing must compress as the viewport narrows");
        for (var i = 0; i < 8; i++)
        {
            var home = (Vector2)CallStatic("CardView", "HandHome", i, 8, 960f);
            Assert.InRange(home.X - 82f, 22f, 960f);  // left edge clears the 24f side margin
            Assert.InRange(home.X + 82f, 0f, 938f);   // right edge clears the 24f side margin
        }

        using var h = new RogueliteHarness();
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        h.Frames(4);
        Assert.Equal("Combat", h.Screen);

        // Draw to the 8-card HandLimit through the state's own draw rule.
        var battle = h.Battle;
        Call(battle, "DrawCards", 3, 8);
        Assert.Equal(8, Prop<List<string>>(battle, "Hand").Count);
        Call(h.Controller, "SpawnHandViews");
        // The pre-draw views re-fan by lerp; let the fan settle exactly.
        h.Frames(40);

        var positions = new List<float>();
        for (var i = 0; i < 8; i++)
        {
            var entity = FindEntity(h.Scene, "HandCard_" + i)
                ?? throw new InvalidOperationException($"HandCard_{i} missing after hand sync");
            var t = ComponentOf<TransformComponent>(entity);
            Assert.InRange(t.WorldPosition.X - 82f, 0f, 1280f);  // left edge on screen
            Assert.InRange(t.WorldPosition.X + 82f, 0f, 1280f);  // right edge on screen
            positions.Add(t.WorldPosition.X);
        }
        // Even compression: every gap matches, and the fan stays centered.
        var step = positions[1] - positions[0];
        Assert.InRange(step, 8f, 166f);
        for (var i = 2; i < 8; i++)
            Assert.True(Math.Abs((positions[i] - positions[i - 1]) - step) < 0.5f,
                $"uneven spacing at slot {i}: {positions[i] - positions[i - 1]} vs {step}");
        Assert.InRange((positions[0] + positions[7]) * 0.5f, 638f, 642f);
    }

    [Fact]
    public void StartNewRunClearsPendingDropAndRewardState()
    {
        using var h = new RogueliteHarness();
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        h.Frames(4);
        Assert.Equal("Combat", h.Screen);
        var ctl = h.Controller;
        var hand = Prop<List<string>>(h.Battle, "Hand");
        Assert.NotEmpty(hand);

        // Simulate drop/reward intents queued in the input pass but not yet
        // consumed when the run restarts (doc 35 sec.6.5).
        SetProp(ctl, "_pendingDropRow", hand[0]);
        SetProp(ctl, "_pendingRewardRow", "TwinSlash");
        Prop<List<string>>(ctl, "_rewardChoices").Add("TwinSlash");
        SetProp(ctl, "_rewardFromTreasure", true);

        // Doc 35 sec.8: R arms the shell's restart-confirmation screen; a
        // second deliberate R confirms the restart.
        h.TapKey(Keys.R);
        Assert.Equal("Combat", h.Screen);
        Assert.True(Prop<bool>(h.Shell, "IsOpen"));
        Assert.Equal("ConfirmRestart", PropObj(h.Shell, "Screen")!.ToString());

        h.TapKey(Keys.R);
        Assert.Equal("Map", h.Screen);

        // No stale intent survives into the new run.
        Assert.Equal(string.Empty, Prop<string>(ctl, "_pendingDropRow"));
        Assert.Equal(string.Empty, Prop<string>(ctl, "_pendingRewardRow"));
        Assert.Empty(Prop<IReadOnlyList<string>>(ctl, "RewardChoices"));
        Assert.False(Prop<bool>(ctl, "_rewardFromTreasure"));

        // The stale drop must not auto-play a card in the next combat.
        h.ClickEntity("MapNode_goblin_scout");
        h.Frames(6);
        Assert.Equal("Combat", h.Screen);
        Assert.Equal(0, Prop<int>(ctl, "CardsPlayed"));
        Assert.Equal(Prop<List<string>>(h.Battle, "Hand").Count, Prop<int>(ctl, "HandCount"));
    }

    [Fact]
    public void KeyboardAndGamepadNavigateHandSelectionAndSubmitPlaysSelectedCard()
    {
        using var h = new RogueliteHarness();
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        // Park the mouse off the hand fan: hover-to-focus sync (doc 35
        // sec.3.4) legitimately selects a card the pointer rests on.
        h.Input.MousePosition = new Vector2(5f, 5f);
        h.Frames(4);
        Assert.Equal("Combat", h.Screen);
        var ctl = h.Controller;
        Assert.Equal(-1, Prop<int>(ctl, "_handSelection"));

        // Arrow keys step the selection; CardView renders the highlight.
        h.TapKey(Keys.Right);
        Assert.Equal(0, Prop<int>(ctl, "_handSelection"));
        AssertSelectionAt(h, 0);
        h.TapKey(Keys.Right);
        Assert.Equal(1, Prop<int>(ctl, "_handSelection"));
        h.TapKey(Keys.Left);
        Assert.Equal(0, Prop<int>(ctl, "_handSelection"));
        h.TapKey(Keys.Left);
        Assert.Equal(0, Prop<int>(ctl, "_handSelection"));  // clamped at the left edge

        // Gamepad d-pad drives the same template-local selection.
        h.TapPad(Buttons.DPadRight);
        Assert.Equal(1, Prop<int>(ctl, "_handSelection"));
        h.TapPad(Buttons.DPadLeft);
        Assert.Equal(0, Prop<int>(ctl, "_handSelection"));

        // Walk to the right edge and confirm the clamp there.
        var handCount = Prop<List<string>>(h.Battle, "Hand").Count;
        for (var i = 0; i < handCount; i++)
            h.TapKey(Keys.Right);
        Assert.Equal(handCount - 1, Prop<int>(ctl, "_handSelection"));
        AssertSelectionAt(h, handCount - 1);

        // Confirm submits the selected card through the drop pipeline.
        var row = Prop<List<string>>(h.Battle, "Hand")[handCount - 1];
        var cost = ReadCard(h.Scene, row).Cost;
        var playedBefore = Prop<int>(ctl, "CardsPlayed");

        h.TapKey(Keys.Enter);
        h.WaitIdle(240);

        Assert.Equal("Combat", h.Screen);
        Assert.Equal(playedBefore + 1, Prop<int>(ctl, "CardsPlayed"));
        Assert.Contains(row, Prop<List<string>>(h.Battle, "DiscardPile"));
        // The selection clamps to the shrunken hand instead of dangling.
        var newCount = Prop<List<string>>(h.Battle, "Hand").Count;
        Assert.InRange(Prop<int>(ctl, "_handSelection"), -1, newCount - 1);
    }

    private static void AssertSelectionAt(RogueliteHarness h, int expected)
    {
        var handCount = Prop<int>(h.Controller, "HandCount");
        for (var i = 0; i < handCount; i++)
        {
            var entity = FindEntity(h.Scene, "HandCard_" + i);
            if (entity == null)
                continue;
            Assert.Equal(i == expected, Prop<bool>(ScriptOf(entity, "CardView"), "IsSelected"));
        }
    }

    [Fact]
    public void EndTurnButtonAndEKeyRunEnemyTurnsAndRefreshPlayerTurn()
    {
        using var h = new RogueliteHarness();
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        Assert.Equal("Combat", h.Screen);

        var endTurn = FindEntity(h.Scene, "EndTurnButton")!;
        var center = ScreenCenter(ComponentOf<TransformComponent>(endTurn));
        Assert.Equal(1158f, center.X, 1f);
        Assert.Equal(658f, center.Y, 1f);
        var ctl = h.Controller;
        var battle = h.Battle;

        h.ClickEntity("EndTurnButton");
        h.Frames(40);

        Assert.Equal("Combat", h.Screen);
        Assert.False(h.IsBusy);
        battle = h.Battle;
        Assert.Equal(2, Prop<int>(battle, "TurnNumber"));
        Assert.Equal(1, Prop<int>(battle, "EnemyPatternIndex"));
        Assert.Equal(44, Prop<int>(battle, "PlayerHp"));
        Assert.Equal(44, h.Hp);
        Assert.Equal(0, Prop<int>(battle, "PlayerBlock"));
        Assert.Equal(3, Prop<int>(battle, "Energy"));
        Assert.Equal(5, Prop<List<string>>(battle, "Hand").Count);
        Assert.Equal(5, Prop<int>(ctl, "HandCount"));
        Assert.Equal(0, Prop<int>(battle, "EnemyBlock"));
        Assert.Equal(26, Prop<int>(battle, "EnemyHp"));
        Assert.Empty(ComponentOf<TimelineComponent>(h.Game).ActiveChains);
        Assert.Contains("TURN 2", LabelText(h.Scene, "TurnLabel"));
        Assert.Contains("3/3", LabelText(h.Scene, "EnergyLabel"));
        Assert.Contains("Attack 6", LabelText(h.Scene, "EnemyIntentLabel"));
        Assert.Contains("Goblin Scout attacks for 6", LabelText(h.Scene, "CombatLogLabel"));
        for (var i = 0; i < 5; i++)
            Assert.NotNull(FindEntity(h.Scene, "HandCard_" + i));

        // The E key is bound to EndTurn and works through the input map.
        h.TapKey(Keys.E);
        h.Frames(45);
        Assert.Equal("Combat", h.Screen);
        Assert.Equal(3, Prop<int>(h.Battle, "TurnNumber"));
        Assert.Equal(2, Prop<int>(h.Battle, "EnemyPatternIndex"));
        Assert.Equal(38, Prop<int>(h.Battle, "PlayerHp"));
        Assert.Equal(38, h.Hp);
        Assert.Equal(3, Prop<int>(h.Battle, "Energy"));
        Assert.Equal(5, Prop<List<string>>(h.Battle, "Hand").Count);
        Assert.Equal(0, Prop<int>(h.Battle, "PlayerBlock"));
        Assert.Contains("Heavy Strike 9", LabelText(h.Scene, "EnemyIntentLabel"));
    }

    [Fact]
    public void PureCardRulesResolveFromDatabaseRows()
    {
        LoadGameplayAssembly();
        TypeResolver.ClearCache();
        var cards = LoadDatabase("Cards");
        DataComponent Card(string row) => cards.GetComponent(row)
            ?? throw new InvalidOperationException($"Card {row} missing");

        // TwinSlash: 4 damage twice, absorbed per hit by enemy block.
        var state = NewBattleState();
        SetProp(state, "EnemyHp", 30);
        SetProp(state, "EnemyBlock", 3);
        var result = ResolveCard(Card("TwinSlash"), state);
        Assert.Equal(25, Prop<int>(state, "EnemyHp"));
        Assert.Equal(0, Prop<int>(state, "EnemyBlock"));
        Assert.Equal(5, Prop<int>(result, "TotalDamage"));
        Assert.Equal(3, Prop<int>(result, "DamageBlockedByEnemy"));

        state = NewBattleState();
        SetProp(state, "EnemyHp", 30);
        result = ResolveCard(Card("TwinSlash"), state);
        Assert.Equal(22, Prop<int>(state, "EnemyHp"));
        Assert.Equal(8, Prop<int>(result, "TotalDamage"));

        // IronWall grants 12 block.
        state = NewBattleState();
        SetProp(state, "PlayerBlock", 4);
        result = ResolveCard(Card("IronWall"), state);
        Assert.Equal(16, Prop<int>(state, "PlayerBlock"));
        Assert.Equal(12, Prop<int>(result, "BlockGained"));

        // Poison stacks; PoisonDagger deals 3 and applies 3 poison.
        state = NewBattleState();
        SetProp(state, "EnemyHp", 30);
        result = ResolveCard(Card("PoisonDagger"), state);
        Assert.Equal(27, Prop<int>(state, "EnemyHp"));
        Assert.Equal(3, Prop<int>(state, "EnemyPoison"));
        Assert.Equal(3, Prop<int>(result, "PoisonApplied"));
        ResolveCard(Card("PoisonDagger"), state);
        Assert.Equal(24, Prop<int>(state, "EnemyHp"));
        Assert.Equal(6, Prop<int>(state, "EnemyPoison"));

        // Strength adds per-hit damage.
        state = NewBattleState();
        SetProp(state, "EnemyHp", 40);
        SetProp(state, "Strength", 2);
        result = ResolveCard(Card("Strike"), state);
        Assert.Equal(32, Prop<int>(state, "EnemyHp"));
        Assert.Equal(8, Prop<int>(result, "TotalDamage"));
        result = ResolveCard(Card("TwinSlash"), state);
        Assert.Equal(20, Prop<int>(state, "EnemyHp"));
        Assert.Equal(12, Prop<int>(result, "TotalDamage"));

        // Draw works.
        state = NewBattleState();
        Prop<List<string>>(state, "DrawPile").AddRange(new[] { "Strike", "Guard", "Spark" });
        result = ResolveCard(Card("Focus"), state);
        Assert.Equal(2, Prop<int>(result, "CardsDrawn"));
        var hand = Prop<List<string>>(state, "Hand");
        Assert.Equal(2, hand.Count);
        Assert.Single(Prop<List<string>>(state, "DrawPile"));
        Assert.Contains("Guard", hand);
        Assert.Contains("Spark", hand);

        // Heal caps at max HP.
        state = NewBattleState();
        SetProp(state, "PlayerMaxHp", 50);
        SetProp(state, "PlayerHp", 47);
        result = ResolveCard(Card("Mend"), state);
        Assert.Equal(50, Prop<int>(state, "PlayerHp"));
        Assert.Equal(3, Prop<int>(result, "Healed"));

        // Energy gain and draw (Surge).
        state = NewBattleState();
        SetProp(state, "Energy", 1);
        Prop<List<string>>(state, "DrawPile").Add("Strike");
        result = ResolveCard(Card("Surge"), state);
        Assert.Equal(2, Prop<int>(state, "Energy"));
        Assert.Equal(1, Prop<int>(result, "EnergyGained"));
        Assert.Equal(1, Prop<int>(result, "CardsDrawn"));
        Assert.Single(Prop<List<string>>(state, "Hand"));

        // Metallicize adds block at end of turn.
        state = NewBattleState();
        result = ResolveCard(Card("ThornAura"), state);
        Assert.Equal(3, Prop<int>(state, "Metallicize"));
        Assert.Equal(3, Prop<int>(result, "MetallicizeGained"));
        SetProp(state, "PlayerBlock", 0);
        Call(state, "EndPlayerTurn");
        Assert.Equal(3, Prop<int>(state, "PlayerBlock"));
    }

    [Fact]
    public void SyntheticCardDataResolvesPurelyFromFields()
    {
        LoadGameplayAssembly();
        TypeResolver.ClearCache();
        var cards = LoadDatabase("Cards");
        var cardType = GameplayAssembly().GetType("CardDataComponent")!;
        var synthetic = Activator.CreateInstance(cardType)!;
        SetProp(synthetic, "DisplayName", "SyntheticTestCard");
        SetProp(synthetic, "Title", "Synthetic Test");
        SetProp(synthetic, "CardType", "Attack");
        SetProp(synthetic, "Cost", 2);
        SetProp(synthetic, "Damage", 5);
        SetProp(synthetic, "Hits", 1);
        SetProp(synthetic, "Block", 3);

        Assert.Null(cards.GetComponent("SyntheticTestCard"));

        var state = NewBattleState();
        SetProp(state, "EnemyHp", 20);
        SetProp(state, "PlayerBlock", 0);
        var result = ResolveCard(synthetic, state);
        Assert.Equal(15, Prop<int>(state, "EnemyHp"));
        Assert.Equal(3, Prop<int>(state, "PlayerBlock"));
        Assert.Equal(5, Prop<int>(result, "TotalDamage"));
        Assert.Equal(3, Prop<int>(result, "BlockGained"));
        Assert.Equal("SyntheticTestCard", Prop<string>(result, "CardRow"));
        Assert.True(Prop<bool>(result, "DidAnything"));
    }

    [Fact]
    public void CampfireCursedVaultRewardRelicAndBossRouteWorks()
    {
        using var h = new RogueliteHarness();
        var ctl = h.Controller;
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        Assert.Equal("Combat", h.Screen);

        // Attack-only play wins the goblin fight while taking some damage.
        FightCombat(h, useBlock: false);
        Assert.Equal("Reward", h.Screen);
        Assert.Null(h.BattleOrNull);
        Assert.True(h.Hp < 50, $"Expected some damage from the goblin fight, HP was {h.Hp}");
        var rewardChoices = Prop<IReadOnlyList<string>>(ctl, "RewardChoices");
        Assert.Equal(3, rewardChoices.Count);
        foreach (var slot in new[] { 0, 1, 2 })
        {
            var cardEntity = FindEntity(h.Scene, "RewardCard_" + slot);
            Assert.NotNull(cardEntity);
            Assert.True(Prop<bool>(ScriptOf(cardEntity!, "CardView"), "IsReward"));
        }
        AssertUiTreeVisible(h.Scene, "RewardRoot", visible: true);
        AssertUiTreeVisible(h.Scene, "CombatRoot", visible: false);
        Assert.Contains("VICTORY", LabelText(h.Scene, "RewardTitleLabel"));
        Assert.Contains("Defeated Goblin Scout", LabelText(h.Scene, "RewardMessageLabel"));
        Assert.Contains("Deck: 8 cards", LabelText(h.Scene, "RewardDeckLabel"));

        var firstPick = rewardChoices[0];
        h.Frames(2);
        h.ClickEntity("RewardCard_0");
        Assert.Equal("Map", h.Screen);
        var deck = Prop<IReadOnlyList<string>>(ctl, "Deck");
        Assert.Equal(9, deck.Count);
        Assert.Contains(firstPick, deck);
        Assert.Contains("Added", LabelText(h.Scene, "MapMessageLabel"));
        Assert.Contains("DECK 9", LabelText(h.Scene, "MapHpLabel"));
        Assert.True(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_campfire")!).isEnabled);
        Assert.True(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_spore_cavern")!).isEnabled);
        Assert.False(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_bone_colosseum")!).isEnabled);
        Assert.False(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_lich_throne")!).isEnabled);

        // Campfire heals 30% max HP immediately and returns to the map.
        var hpBeforeRest = h.Hp;
        h.ClickEntity("MapNode_campfire");
        Assert.Equal("Map", h.Screen);
        Assert.Equal("campfire", Prop<string>(ctl, "CurrentRoomId"));
        var expectedHp = Math.Min(50, hpBeforeRest + (int)Math.Ceiling(50 * 0.3f));
        Assert.Equal(expectedHp, h.Hp);
        Assert.True(h.Hp > hpBeforeRest);
        Assert.Contains("Campfire", LabelText(h.Scene, "MapMessageLabel"));
        Assert.Contains("ROOM 2/6", LabelText(h.Scene, "MapProgressLabel"));
        Assert.Contains("HERE", LabelText(h.Scene, "MapNodeKind_campfire"));
        Assert.True(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_bone_colosseum")!).isEnabled);
        Assert.True(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_cursed_vault")!).isEnabled);
        Assert.False(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_spore_cavern")!).isEnabled);
        Assert.False(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_lich_throne")!).isEnabled);

        // Cursed vault grants Ember Idol and opens a card reward.
        h.ClickEntity("MapNode_cursed_vault");
        Assert.Equal("Reward", h.Screen);
        Assert.Equal("cursed_vault", Prop<string>(ctl, "CurrentRoomId"));
        Assert.Equal("EmberIdol", Prop<string>(ctl, "RelicRow"));
        Assert.Contains("CURSED VAULT", LabelText(h.Scene, "RewardTitleLabel"));
        Assert.Contains("Ember Idol", LabelText(h.Scene, "RewardMessageLabel"));
        Assert.Contains("Deck: 9 cards", LabelText(h.Scene, "RewardDeckLabel"));
        Assert.Contains("Ember Idol", LabelText(h.Scene, "RewardDeckLabel"));
        var treasureChoices = Prop<IReadOnlyList<string>>(ctl, "RewardChoices");
        Assert.Equal(3, treasureChoices.Count);
        for (var slot = 0; slot < 3; slot++)
            Assert.NotNull(FindEntity(h.Scene, "RewardCard_" + slot));

        h.Frames(2);
        h.ClickEntity("RewardCard_1");
        Assert.Equal("Map", h.Screen);
        Assert.Equal("EmberIdol", Prop<string>(ctl, "RelicRow"));
        deck = Prop<IReadOnlyList<string>>(ctl, "Deck");
        Assert.Equal(10, deck.Count);
        Assert.Contains(treasureChoices[1], deck);
        Assert.True(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_lich_throne")!).isEnabled);
        Assert.False(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_bone_colosseum")!).isEnabled);
        Assert.False(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_campfire")!).isEnabled);
        Assert.Contains("BOSS", LabelText(h.Scene, "MapNodeKind_lich_throne"));
        Assert.Contains("OPEN", LabelText(h.Scene, "MapNodeKind_lich_throne"));
        // Enter the boss room: relic grants 4 energy on turn 1, boss visuals active.
        h.ClickEntity("MapNode_lich_throne");
        Assert.Equal("Combat", h.Screen);
        var battle = h.Battle;
        Assert.Equal("lich_throne", Prop<string>(ctl, "CurrentRoomId"));
        Assert.Equal("LichKing", Prop<string>(battle, "EnemyRowKey"));
        Assert.Equal("Lich King", Prop<string>(battle, "EnemyTitle"));
        Assert.True(Prop<bool>(battle, "EnemyIsBoss"));
        Assert.False(Prop<bool>(battle, "EnemyIsElite"));
        Assert.Equal(70, Prop<int>(battle, "EnemyHp"));
        Assert.Equal(70, Prop<int>(battle, "EnemyMaxHp"));
        Assert.Equal(1, Prop<int>(battle, "RelicEnergyBonus"));
        Assert.Equal(4, Prop<int>(battle, "Energy"));
        Assert.Equal(3, Prop<int>(battle, "MaxEnergy"));
        Assert.Equal(1, Prop<int>(battle, "TurnNumber"));
        Assert.Equal(5, Prop<List<string>>(battle, "Hand").Count);
        Assert.Equal(5, Prop<List<string>>(battle, "DrawPile").Count);
        Assert.Equal(hpBeforeRest == 50 ? 50 : expectedHp, Prop<int>(battle, "PlayerHp"));
        var bossAuraTransform = ComponentOf<TransformComponent>(FindEntity(h.Scene, "BossAura")!);
        Assert.True(bossAuraTransform.ScaleX > 0f, $"Boss aura scale was {bossAuraTransform.ScaleX}");
        Assert.True(bossAuraTransform.ScaleY > 0f);
        var enemy = FindEntity(h.Scene, "Enemy")!;
        Assert.Equal("enemy_fx", ComponentOf<ShaderComponent>(enemy).EffectPath);
        Assert.Equal("boss_aura", ComponentOf<ShaderComponent>(FindEntity(h.Scene, "BossAura")!).EffectPath);
        Assert.Equal(11, ComponentOf<SpriteComponent>(enemy).SliceIndex);
        Assert.Equal(new[] { 11, 12 }, ComponentOf<AnimationComponent>(enemy).Frames.ToArray());
        Assert.True(ComponentOf<TransformComponent>(enemy).ScaleX > 0f);

        Assert.Contains("Ember Idol", LabelText(h.Scene, "RelicLabel"));
        Assert.Equal("Lich King", LabelText(h.Scene, "EnemyNameLabel"));
        Assert.Contains("70/70", LabelText(h.Scene, "EnemyHpLabel"));
        Assert.Contains("Soul Drain 10", LabelText(h.Scene, "EnemyIntentLabel"));
        Assert.Contains("BOSS", LabelText(h.Scene, "EnemyStatusLabel"));
        Assert.Contains("4/3", LabelText(h.Scene, "EnergyLabel"));
    }

    [Fact]
    public void FullRunFromTitleReachesVictoryWithBossEnrage()
    {
        using var h = new RogueliteHarness();
        var ctl = h.Controller;
        h.ClickEntity("TitleButton");
        Assert.Equal("Map", h.Screen);

        // Room 1: goblin scout -> reward.
        h.ClickEntity("MapNode_goblin_scout");
        Assert.Equal("Combat", h.Screen);
        FightCombat(h, useBlock: true);
        Assert.Equal("Reward", h.Screen);
        PickReward(h, ChooseReward);

        // Room 2: campfire rest.
        Assert.Equal("Map", h.Screen);
        h.ClickEntity("MapNode_campfire");
        Assert.Equal("Map", h.Screen);
        Assert.Equal("campfire", Prop<string>(ctl, "CurrentRoomId"));

        // Room 3: bone colosseum elite -> reward.
        h.ClickEntity("MapNode_bone_colosseum");
        Assert.Equal("Combat", h.Screen);
        Assert.Equal("BoneGolem", Prop<string>(h.Battle, "EnemyRowKey"));
        Assert.True(Prop<bool>(h.Battle, "EnemyIsElite"));
        FightCombat(h, useBlock: true);
        Assert.Equal("Reward", h.Screen);
        PickReward(h, ChooseReward);

        // Room 4: lich throne boss -> victory; poll every frame for the enrage phase.
        Assert.Equal("Map", h.Screen);
        Assert.True(ComponentOf<ButtonComponent>(FindEntity(h.Scene, "MapNode_lich_throne")!).isEnabled);
        h.ClickEntity("MapNode_lich_throne");
        Assert.Equal("Combat", h.Screen);
        Assert.True(Prop<bool>(h.Battle, "EnemyIsBoss"));
        var sawEnraged = false;
        var sawEnrageLog = false;
        void Poll()
        {
            var battle = h.BattleOrNull;
            if (battle != null)
            {
                if (Prop<bool>(battle, "EnemyEnraged"))
                    sawEnraged = true;
            }
            var log = LabelText(h.Scene, "CombatLogLabel");
            if (log.Contains("ENRAGES", StringComparison.Ordinal))
                sawEnrageLog = true;
        }
        FightCombat(h, useBlock: true, perFrame: Poll);
        Poll();

        Assert.Equal("Result", h.Screen);
        Assert.Null(h.BattleOrNull);
        Assert.Contains("VICTORY", LabelText(h.Scene, "ResultTitleLabel"));
        Assert.Equal("VICTORY", LabelText(h.Scene, "ResultTitleLabel").Trim());
        var stats = LabelText(h.Scene, "ResultStatsLabel");
        Assert.Contains("Cards played", stats);
        Assert.Contains("Deck size", stats);
        Assert.Contains("Rooms cleared", stats);
        Assert.False(string.IsNullOrWhiteSpace(LabelText(h.Scene, "ResultTipLabel")));
        Assert.Equal("NEW RUN", LabelText(h.Scene, "RestartButtonLabel"));
        AssertUiTreeVisible(h.Scene, "ResultRoot", visible: true);
        AssertUiTreeVisible(h.Scene, "CombatRoot", visible: false);
        AssertUiTreeVisible(h.Scene, "RewardRoot", visible: false);
        Assert.True(h.Hp > 0);
        Assert.True(sawEnraged || sawEnrageLog, "Boss never entered its enraged phase");
        Assert.Equal(10, Prop<IReadOnlyList<string>>(ctl, "Deck").Count);
        Assert.True(Prop<int>(ctl, "CardsPlayed") > 0);
    }

    [Fact]
    public void EndingTurnsWithoutPlayingCardsLosesTheRun()
    {
        using var h = new RogueliteHarness();
        var ctl = h.Controller;
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        Assert.Equal("Combat", h.Screen);

        for (var turn = 0; turn < 20 && h.Screen == "Combat"; turn++)
        {
            Call(ctl, "RequestEndTurn");
            if (h.Screen == "Combat" && h.IsBusy)
                h.WaitIdle(300);
            else if (h.Screen == "Combat")
                h.Frames(1);
        }

        Assert.Equal("Result", h.Screen);
        Assert.Null(h.BattleOrNull);
        Assert.Equal(0, h.Hp);
        Assert.Equal("DEFEAT", LabelText(h.Scene, "ResultTitleLabel").Trim());
        Assert.Contains("Spire claims another wanderer", LabelText(h.Scene, "ResultStatsLabel"));
        Assert.Contains("Cards played: 0", LabelText(h.Scene, "ResultStatsLabel"));
        Assert.Equal("NEW RUN", LabelText(h.Scene, "RestartButtonLabel"));
        AssertUiTreeVisible(h.Scene, "ResultRoot", visible: true);
        AssertUiTreeVisible(h.Scene, "CombatRoot", visible: false);
    }

    [Fact]
    public void CreditsLicensesAssetsEffectsAndTimelineAreValid()
    {
        var root = ProjectRoot();
        var credits = File.ReadAllText(Path.Combine(root, "CREDITS.md"));
        Assert.Contains("CC0", credits);
        Assert.Contains("Kenney", credits);
        Assert.Contains("Micro Roguelike", credits);
        Assert.Contains("Pixel UI Pack", credits);
        Assert.Contains("Kenney Fonts", credits);

        var licenseFiles = Directory.GetFiles(Path.Combine(root, "Licenses"), "*.txt");
        Assert.True(licenseFiles.Length >= 5, $"Expected license files, found {licenseFiles.Length}");
        Assert.All(licenseFiles, file =>
        {
            var text = File.ReadAllText(file);
            Assert.Contains("Creative Commons Zero", text);
        });

        var textures = new[]
        {
            "actors", "battle_bg", "boss_aura", "cards_art", "card_frame", "ui_energy_orb", "ui_hp_bar_bg", "ui_hp_fill", "ui_shield_icon",
            "ui_button", "ui_button_hover", "ui_dropzone", "ui_node", "ui_panel",
        };
        foreach (var texture in textures)
        {
            var path = Path.Combine(root, "Content", "Assets", "Textures", texture + ".png");
            Assert.True(File.Exists(path), $"Missing texture {path}");
        }

        var audio = new[]
        {
            "music_loop", "sfx_block", "sfx_card_draw", "sfx_card_play", "sfx_click",
            "sfx_enemy_hit", "sfx_heal", "sfx_hit", "sfx_lose", "sfx_win",
        };
        foreach (var clip in audio)
        {
            var path = Path.Combine(root, "Content", "Assets", "Audio", clip + ".wav");
            Assert.True(File.Exists(path), $"Missing audio {path}");
        }

        foreach (var sheet in new[] { "actors", "cards_art" })
            Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Spritesheets", sheet + ".sprsheet")));
        Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "AnimTrees", "hero.animtree")));
        Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Timelines", "battle_flow.timeline")));
        Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Noises", "run_seed.noise")));
        Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Graphs", "run_map.graph")));
        Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Fonts", "Kenney Blocks.ttf")));
        Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Fonts", "Kenney Future.ttf")));
        Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Scenes", "Run.scene")));

        var expectedShaders = new[] { "foil_sheen", "boss_aura", "hero_aura", "enemy_fx" };
        foreach (var key in expectedShaders)
        {
            var fxPath = Path.Combine(root, "Content", "Assets", "Effects", key + ".fx");
            Assert.True(File.Exists(fxPath), $"Missing shader {fxPath}");
            var source = File.ReadAllText(fxPath);
            Assert.Contains("SpriteTexture", source);
            Assert.Contains("SpriteDrawing", source);
        }

        using var h = new RogueliteHarness();
        var sceneShaders = AllEntities(h.Scene)
            .Distinct()
            .Select(e => e.GetComponent<ShaderComponent>())
            .Where(s => s != null)
            .ToList();
        Assert.NotEmpty(sceneShaders);
        var usedKeys = sceneShaders.Select(s => s!.EffectPath).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(expectedShaders.OrderBy(k => k).ToArray(), usedKeys.OrderBy(k => k).ToArray());
        Assert.Equal("foil_sheen", ComponentOf<ShaderComponent>(FindEntity(h.Scene, "Backdrop")!).EffectPath);
        Assert.Equal("boss_aura", ComponentOf<ShaderComponent>(FindEntity(h.Scene, "BossAura")!).EffectPath);
        Assert.Equal("hero_aura", ComponentOf<ShaderComponent>(FindEntity(h.Scene, "Hero")!).EffectPath);
        Assert.Equal("enemy_fx", ComponentOf<ShaderComponent>(FindEntity(h.Scene, "Enemy")!).EffectPath);

        // Timeline parses, contains the two chains and wires every event to controller methods.
        var timeline = TimelineSerializer.Load(
            Path.Combine(root, "Content", "Assets", "Timelines", "battle_flow.timeline"));
        Assert.Equal("battle_flow", timeline.Name);
        var cardPlay = timeline.FindChain("CardPlay");
        var enemyStrike = timeline.FindChain("EnemyStrike");
        Assert.NotNull(cardPlay);
        Assert.NotNull(enemyStrike);
        Assert.InRange(cardPlay!.TotalDuration, 0.23f, 0.25f);
        Assert.InRange(enemyStrike!.TotalDuration, 0.35f, 0.37f);
        var controllerType = h.Controller.GetType();
        foreach (var chain in new[] { cardPlay, enemyStrike })
        {
            var events = chain.Actions.Where(a => a.Kind == TimelineActionKind.Event).ToList();
            Assert.NotEmpty(events);
            foreach (var action in events)
            {
                Assert.Equal(h.Game.Id, action.TargetGameObjectId);
                Assert.Equal("CardRogueliteGame", action.TargetComponentTypeName);
                Assert.False(string.IsNullOrWhiteSpace(action.MethodName));
                var method = controllerType.GetMethod(action.MethodName,
                    BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                Assert.NotNull(method);
                Assert.Equal(typeof(void), method!.ReturnType);
            }
        }
    }

    [Fact]
    public void AudioComponentsAndHeroAnimationStatesWorkInCombat()
    {
        using var h = new RogueliteHarness();
        var root = ProjectRoot();

        var music = ComponentOf<AudioComponent>(FindEntity(h.Scene, "MusicLoop")!);
        Assert.Equal("music_loop", music.SoundPath);
        Assert.True(music.IsLooping);
        Assert.True(music.PlayOnStart);
        Assert.False(music.SpatialEnabled);
        Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Audio", music.SoundPath + ".wav")));

        var sfxEntities = AllEntities(h.Scene)
            .Distinct()
            .Where(e => e.Name.StartsWith("Sfx", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(9, sfxEntities.Count);
        foreach (var entity in sfxEntities)
        {
            var audio = entity.GetComponent<AudioComponent>();
            Assert.NotNull(audio);
            Assert.False(string.IsNullOrWhiteSpace(audio!.SoundPath), $"{entity.Name} has no SoundPath");
            Assert.False(audio.IsLooping);
            Assert.False(audio.PlayOnStart);
            Assert.True(File.Exists(Path.Combine(root, "Content", "Assets", "Audio", audio.SoundPath + ".wav")),
                $"Missing wav for {entity.Name}: {audio.SoundPath}");
        }

        var hero = FindEntity(h.Scene, "Hero")!;
        var state = ComponentOf<StateComponent>(hero);
        foreach (var expected in new[] { "idle", "attack", "hit", "cast" })
            Assert.Contains(expected, state.States);
        Assert.Equal("idle", state.DefaultState);
        var animTree = ComponentOf<AnimTreeComponent>(hero);
        Assert.Equal("hero", animTree.AnimTreePath);
        Assert.True(animTree.DriveFromState);
        Assert.True(animTree.TryGetAnimTree(out var tree, h.Context));
        Assert.NotNull(tree);
        foreach (var expected in new[] { "idle", "attack", "hit", "cast" })
        {
            var treeState = tree!.FindState(expected);
            Assert.NotNull(treeState);
            Assert.NotNull(tree.ResolveStateAnimation(treeState!));
        }

        // Enter combat: hero idles, attacks on card play and gets hit during the enemy turn.
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        Assert.Equal("Combat", h.Screen);
        Assert.Equal("idle", CurrentState(hero));

        var row = Prop<List<string>>(h.Battle, "Hand")[0];
        Call(h.Controller, "TryPlayCard", row);
        Assert.True(h.IsBusy);
        Assert.Equal("attack", CurrentState(hero));
        var seenCardStates = new HashSet<string>();
        var seenCardTree = new HashSet<string>();
        h.WaitIdle(120, () =>
        {
            seenCardStates.Add(CurrentState(hero));
            seenCardTree.Add(animTree.CurrentStateId);
        });
        Assert.Equal("idle", CurrentState(hero));
        Assert.Contains("attack", seenCardStates);
        Assert.Contains("attack", seenCardTree);

        Call(h.Controller, "RequestEndTurn");
        Assert.True(h.IsBusy);
        var seenEnemyStates = new HashSet<string>();
        var seenEnemyTree = new HashSet<string>();
        h.WaitIdle(200, () =>
        {
            seenEnemyStates.Add(CurrentState(hero));
            seenEnemyTree.Add(animTree.CurrentStateId);
        });
        Assert.Equal("idle", CurrentState(hero));
        Assert.Contains("hit", seenEnemyTree);
        Assert.Equal(2, Prop<int>(h.Battle, "TurnNumber"));
    }

    [Fact]
    public void SceneAuthorsThePlayModeCameraAndAllTextIsSpriteFontSafeAscii()
    {
        using (var h = new RogueliteHarness())
        {
            var cameraEntity = h.Scene.Entities.FindByName("Camera");
            Assert.NotNull(cameraEntity);
            var camera = cameraEntity!.GetComponent<GameCameraComponent>();
            Assert.NotNull(camera);
            Assert.True(camera!.IsPrimary);
            Assert.Equal(1f, camera.Zoom, 3);
            Assert.True(h.Scene.HasActiveCamera);
            Assert.Equal(0f, h.Scene.ActiveCamera.Position.X, 3);
            Assert.Equal(0f, h.Scene.ActiveCamera.Position.Y, 3);

            // Authored labels carry real positioned transforms (the UI canvas
            // draws every label at its own WorldPosition; missing/default
            // transforms pile all text at the top-left at scale 4).
            var expectedLabels = new (string Name, float X, float Y)[]
            {
                ("TitleHeadingLabel", 530, 182),
                ("TitleSubtitleLabel", 466, 266),
                ("StartRunLabel", 590, 352),
                ("TitleControlsLabel", 408, 404),
                ("TitleFooterLabel", 453, 530),
                ("MapTitleLabel", 531, 44),
                ("HpLabel", 56, 30),
                ("EnergyLabel", 275, 30),
                ("EnemyNameLabel", 934, 120),
                ("RewardTitleLabel", 462, 118),
                ("ResultStatsLabel", 440, 286),
                ("MapNodeTitle_goblin_scout", 538, 500),
                ("MapNodeKind_campfire", 778, 410),
            };
            foreach (var expected in expectedLabels)
            {
                var labelEntity = FindEntity(h.Scene, expected.Name);
                Assert.NotNull(labelEntity);
                var transform = labelEntity!.GetComponent<TransformComponent>();
                Assert.NotNull(transform);
                Assert.Equal(expected.X, transform!.WorldPosition.X, 3);
                Assert.Equal(expected.Y, transform.WorldPosition.Y, 3);
                Assert.InRange(transform.ScaleX, 0f, 1f);
                Assert.Equal(transform.ScaleX, transform.ScaleY, 3);
            }
            foreach (var titleLabel in new[] { "TitleHeadingLabel", "TitleSubtitleLabel", "StartRunLabel", "TitleControlsLabel", "TitleFooterLabel" })
            {
                var transform = FindEntity(h.Scene, titleLabel)!.GetComponent<TransformComponent>()!;
                Assert.Equal(1f, transform.ScaleX, 3);
                Assert.Equal(1f, transform.ScaleY, 3);
            }
        }

         // Both compiled SpriteFonts cover ASCII only. Any non-ASCII
        // glyph in a runtime string makes SpriteBatch.DrawString throw inside
        // the editor play loop (the viewport then falls back to its placeholder).
        var assets = Path.Combine(ProjectRoot(), "Content", "Assets");
        var extensions = new[] { "*.cs", "*.scene", "*.database", "*.animtree", "*.graph", "*.noise", "*.timeline" };
        foreach (var extension in extensions)
        {
            foreach (var file in Directory.EnumerateFiles(assets, extension, SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                    file.Contains($"{Path.DirectorySeparatorChar}Bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                    continue;
                var text = File.ReadAllText(file);
                for (var i = 0; i < text.Length; i++)
                {
                    if (text[i] > 127)
                        Assert.Fail($"Non-ASCII character U+{(int)text[i]:X4} at {Path.GetRelativePath(assets, file)}: {LineOf(text, i)}");
                }
            }
        }
    }

    [Fact]
    public void HandCardIconsSitInsideTheirCards()
    {
        using var h = new RogueliteHarness();
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        h.Frames(4);
        Assert.Equal("Combat", h.Screen);

        var cards = AllEntities(h.Scene)
            .Where(e => e.Name.StartsWith("HandCard_", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(cards);
        foreach (var card in cards)
        {
            var cardT = card.GetComponent<TransformComponent>()!;
            var art = card.GetAllChildren().FirstOrDefault(c => c != null && c.Name.StartsWith("CardArt_", StringComparison.Ordinal));
            Assert.NotNull(art);
            var artT = art!.GetComponent<TransformComponent>()!;
            var delta = artT.WorldPosition - cardT.WorldPosition;
            Assert.InRange(delta.X, -32f, 32f);
            Assert.InRange(delta.Y, -75f, -18f);
            Assert.True(artT.SizeX <= 56f, $"icon too big: {artT.SizeX}");
            Assert.True(artT.SizeY <= 56f, $"icon too big: {artT.SizeY}");
        }

        // World-space style HUD: energy gem, hero bar above the hero, enemy bar
        // above the enemy, armor icons hidden at 0 block.
        var energyOrb = FindEntity(h.Scene, "EnergyOrb")!.GetComponent<TransformComponent>()!;
        Assert.Equal(1f, energyOrb.ScaleX, 3);
        Assert.Equal("3/3", LabelText(h.Scene, "EnergyLabel"));
        var hero = FindEntity(h.Scene, "Hero")!.GetComponent<TransformComponent>()!;
        var heroBar = FindEntity(h.Scene, "HeroHpBarBg")!.GetComponent<TransformComponent>()!;
        Assert.Equal(1f, heroBar.ScaleX, 3);
        Assert.Equal(640f + hero.WorldPosition.X, heroBar.WorldPosition.X + 110f, 6f);
        Assert.True(heroBar.WorldPosition.Y < 360f + hero.WorldPosition.Y, "hero bar should sit above the hero");
        var enemy = FindEntity(h.Scene, "Enemy")!.GetComponent<TransformComponent>()!;
        var enemyBar = FindEntity(h.Scene, "EnemyHpBarBg")!.GetComponent<TransformComponent>()!;
        Assert.Equal(1f, enemyBar.ScaleX, 3);
        Assert.Equal(640f + enemy.WorldPosition.X, enemyBar.WorldPosition.X + 110f, 6f);
        Assert.True(enemyBar.WorldPosition.Y < 360f + enemy.WorldPosition.Y, "enemy bar should sit above the enemy");
        Assert.Equal(0f, FindEntity(h.Scene, "HeroShieldIcon")!.GetComponent<TransformComponent>()!.ScaleX, 3);
        Assert.Equal(0f, FindEntity(h.Scene, "EnemyShieldIcon")!.GetComponent<TransformComponent>()!.ScaleX, 3);

        // Actors sit in the upper-middle of the arena, well clear of the hand.
        var heroX = 640f + hero.WorldPosition.X;
        var heroY = 360f + hero.WorldPosition.Y;
        var enemyX = 640f + enemy.WorldPosition.X;
        var enemyY = 360f + enemy.WorldPosition.Y;
        Assert.InRange(heroX, 430f, 520f);
        Assert.InRange(heroY, 320f, 380f);
        Assert.InRange(enemyX, 770f, 850f);
        Assert.InRange(enemyY, 320f, 380f);
        Assert.True(heroY + hero.SizeY * 0.5f < 550f, "hero should sit fully above the hand");
        Assert.True(enemyY + enemy.SizeY * 0.5f < 550f, "enemy should sit fully above the hand");
    }

    private static Keys DigitKey(int slot) => slot switch
    {
        1 => Keys.D1,
        2 => Keys.D2,
        3 => Keys.D3,
        4 => Keys.D4,
        5 => Keys.D5,
        6 => Keys.D6,
        7 => Keys.D7,
        8 => Keys.D8,
        9 => Keys.D9,
        _ => Keys.D0,
    };

    private static string LineOf(string text, int index)
    {
        var start = text.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
        var end = text.IndexOf('\n', index);
        if (end < 0) end = text.Length;
        return text[start..end].Trim();
    }

    // ------------------------------------------------ shell pause menu (doc 35 sec.8)

    private static UICanvasComponent? ShellCanvasOf(RogueliteHarness h)
        => FindEntity(h.Scene, "PauseCanvas")?.GetComponent<UICanvasComponent>();

    private static UICanvasComponent? GameCanvasOf(RogueliteHarness h)
        => FindEntity(h.Scene, "UICanvas")?.GetComponent<UICanvasComponent>();

    [Fact]
    public void ShellPauseFocusNavigatesAndFreezesGameplayUntilResume()
    {
        using var h = new RogueliteHarness();
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        h.Frames(4);
        Assert.Equal("Combat", h.Screen);
        var ctl = h.Controller;

        // P (authored Menu action) opens the overlay and pauses the game.
        h.TapKey(Keys.P);
        Assert.True(Prop<bool>(h.Shell, "IsOpen"));
        Assert.Equal("Root", PropObj(h.Shell, "Screen")!.ToString());

        // Gameplay input is gated: EndTurn cannot start the enemy turn while
        // the overlay owns the scene.
        for (var i = 0; i < 5; i++)
        {
            h.TapKey(Keys.E);
            h.Frames(6);
            Assert.False(h.IsBusy, "no card or enemy resolution may start while paused");
        }

        // Focus navigation: the first edge enters focus on Resume, Enter
        // submits through the engine focus API and resumes.
        h.TapKey(Keys.Down);
        Assert.Equal("PauseBtnResume", ShellCanvasOf(h)!.FocusedElement?.gameObject?.Name);
        h.TapKey(Keys.Enter);
        h.Frames(2);
        Assert.False(Prop<bool>(h.Shell, "IsOpen"));

        // The encounter is live again: EndTurn runs the enemy turn (the
        // combat log changes with the enemy's summary).
        var logBefore = Prop<string>(ctl, "_combatLog");
        h.TapKey(Keys.E);
        h.WaitIdle(240);
        h.WaitIdle(240);
        Assert.NotEqual(logBefore, Prop<string>(ctl, "_combatLog"));
    }

    [Fact]
    public void ShellQuitToTitleAndRewardPickRequireExplicitConfirmation()
    {
        using var h = new RogueliteHarness();
        h.ClickEntity("TitleButton");
        h.ClickEntity("MapNode_goblin_scout");
        h.Frames(4);
        FightCombat(h, useBlock: false);
        Assert.Equal("Reward", h.Screen);
        var ctl = h.Controller;
        var rewardChoices = Prop<IReadOnlyList<string>>(ctl, "RewardChoices");

        // Reward cards are the only focusable elements here (game buttons are
        // pointer-driven), so the first focus edge lands on RewardCard_0 and
        // Confirm picks it through the focus API.
        h.Input.MousePosition = new Vector2(5f, 5f);
        h.Frames(2);
        h.TapKey(Keys.Down);
        // The first focus edge lands on one of the reward cards (draw order);
        // Confirm picks exactly that card through the focus API.
        var focusedReward = GameCanvasOf(h)!.FocusedElement?.gameObject?.Name ?? "";
        Assert.StartsWith("RewardCard_", focusedReward);
        var pickedSlot = int.Parse(focusedReward[^1].ToString());
        h.TapKey(Keys.Enter);
        h.Frames(2);
        Assert.Equal("Map", h.Screen);
        Assert.Contains(rewardChoices[pickedSlot], Prop<IReadOnlyList<string>>(ctl, "Deck"));

        // Quit: P opens the overlay; Quit -> confirm screen -> confirm.
        h.TapKey(Keys.P);
        h.TapKey(Keys.Down);   // focus enters on Resume
        h.TapKey(Keys.Down);   // Restart Run
        h.TapKey(Keys.Down);   // Quit to Title
        h.TapKey(Keys.Enter);
        Assert.Equal("ConfirmQuit", PropObj(h.Shell, "Screen")!.ToString());
        Assert.Equal("Map", h.Screen);

        h.TapKey(Keys.Down);
        h.TapKey(Keys.Enter);
        h.Frames(2);
        Assert.Equal("Title", h.Screen);
        Assert.Equal(string.Empty, Prop<string>(ctl, "CurrentRoomId"));
        Assert.False(Prop<bool>(h.Shell, "IsOpen"));
    }
}
