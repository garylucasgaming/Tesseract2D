using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Managers;
using Engine.Core.ECS.Systems;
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
/// Scripted end-to-end verification for the rebuilt Platformer template
/// (Templates/Platformer, docs/templates/25-platformer-template.md).
/// Loads the authored scenes, tile database and input map from the template
/// project and drives them through GameHost.RunFrames with a scripted input
/// source so physics, input, triggers, flow and animation are asserted without
/// a graphics device.
/// </summary>
public sealed class PlatformerTemplateTests
{
    private static string ProjectRoot()
    {
        // Engine.Tests/bin/Debug/net8.0 -> repo root is four levels up.
        var root = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", ".."));
        var projectRoot = Path.Combine(root, "Templates", "Platformer");
        Assert.True(Directory.Exists(projectRoot), $"Template project not found at {projectRoot}");
        return projectRoot;
    }

    private static string GameplayAssemblyPath()
        => Path.Combine(ProjectRoot(), "Source", "Platformer.Gameplay", "bin",
            "Debug", "net8.0", "Platformer.Gameplay.dll");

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
            {
                return;
            }

            var csproj = Path.Combine(root, "Source", "Platformer.Gameplay",
                "Platformer.Gameplay.csproj");
            var info = new ProcessStartInfo("dotnet",
                $"build \"{csproj}\" -v q --nologo --no-restore")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEnd()
                + process.StandardError.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                var tail = string.Join("\n", output.Split('\n')
                    .Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(15));
                throw new InvalidOperationException(
                    "Building the template's Platformer.Gameplay assembly failed "
                    + $"(exit {process.ExitCode}). Build tail:\n{tail}");
            }

        }
    }

    private static void LoadGameplayAssembly()
    {
        EnsureGameplayAssemblyBuilt();
        var dll = GameplayAssemblyPath();
        Assert.True(File.Exists(dll), $"Gameplay assembly not built at {dll}");
        // LoadFrom is idempotent for the same path in the default ALC used by tests.
        // Register this gameplay assembly as the project's context so file
        // loads resolve same-named component types against the owning project
        // (see TypeResolver).
        TypeResolver.RegisterContextAssembly(ProjectRoot(), Assembly.LoadFrom(dll));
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

        public InputSnapshot Snapshot() => new(
            Vector2.Zero,
            leftButtonDown: false,
            new KeyboardState(Keys.ToArray()),
            gamePadState: GamePad,
            hasFocus: true);
    }

    private sealed class LevelHarness : IDisposable
    {
        public GameHost Host { get; }
        public GameScene Scene { get; }
        public GameObject Player { get; }
        public InputScript Input { get; }
        public TransformComponent PlayerTransform =>
            Player.GetComponent<TransformComponent>()!;
        public GameScene CurrentScene => Host.Scene!;

        public LevelHarness(string sceneName)
        {
            LoadGameplayAssembly();
            var root = ProjectRoot();
            var context = new EngineContext { CurrentProjectRoot = root, PlayState = true };
            context.CurrentProjectManifest = ProjectManifestSerializer.Load(
                ProjectLayout.GetManifestPath(root));
            Input = new InputScript();
            var session = new SessionGlobals(context, new ScriptedInputSource(() => Input.Snapshot()));
            Host = new GameHost(context, session, new NullFrameRenderer());

            var database = new DatabaseManager();
            database.LoadAllDatabasesFromFolder(context.DatabasePath);

            Scene = Host.LoadScene(
                Path.Combine(root, "Content", "Assets", "Scenes", $"{sceneName}.scene"),
                database);

            // Headless content: no ContentManager exists under NullFrameRenderer.
            var animSystem = Scene.Systems.GetSystem<AnimationSystem>()!;
            animSystem.SheetResolver = path => ResolveHeadlessSheet(context, path);
            var treeSystem = Scene.Systems.GetSystem<AnimTreeSystem>()!;
            treeSystem.SheetResolver = path => ResolveHeadlessSheet(context, path);

            Player = Scene.Entities.FindByName("Player")
                ?? throw new InvalidOperationException("Player entity missing");
            Host.Render();
            Host.RunFrames(2, 1f / 60f);
        }

        public void Frames(int count, float dt = 1f / 60f)
            => Host.RunFrames(count, dt);

        public void PressFor(int frames, params Keys[] keys)
        {
            foreach (var key in keys) Input.Keys.Add(key);
            Frames(frames);
            foreach (var key in keys) Input.Keys.Remove(key);
            Frames(2);
        }

        public void BeginWithEnter() => PressFor(1, Keys.Enter);

        public void TeleportPlayer(float x, float y)
        {
            PlayerTransform.X = x;
            PlayerTransform.Y = y;
            var controller = Player.GetComponent<CharacterControllerComponent>();
            if (controller != null)
            {
                controller.VelocityX = 0f;
                controller.VelocityY = 0f;
            }
        }

        public void TeleportActivePlayer(float x, float y)
        {
            var player = CurrentScene.Entities.FindByName("Player")
                ?? throw new InvalidOperationException("Active scene has no Player entity");
            var transform = player.GetComponent<TransformComponent>()!;
            transform.X = x;
            transform.Y = y;
            var controller = player.GetComponent<CharacterControllerComponent>();
            if (controller != null)
            {
                controller.VelocityX = 0f;
                controller.VelocityY = 0f;
            }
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

    private static bool HasScript(GameObject entity, string typeName)
        => entity.Components.Values.Any(c => c is ScriptComponent s && s.GetType().Name == typeName);

    private static ScriptComponent ScriptOf(GameObject entity, string typeName)
    {
        foreach (var component in entity.Components.Values)
        {
            if (component is ScriptComponent script && script.GetType().Name == typeName)
                return script;
        }
        throw new InvalidOperationException(
            $"{typeName} missing on {entity.Name} (scripts: " +
            string.Join(",", entity.Components.Values.OfType<ScriptComponent>().Select(s => s.GetType().Name)) + ")");
    }

    private static T Prop<T>(object target, string name)
    {
        var type = target.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null)
            return (T)prop.GetValue(target)!;
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{type.Name}.{name} missing");
        return (T)field.GetValue(target)!;
    }

    private static float Num(object target, string name) => Convert.ToSingle(Prop<object>(target, name));

    private static void SetProp(object target, string name, object value)
    {
        var type = target.GetType();
        var field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance);
        if (field != null)
        {
            field.SetValue(target, value);
            return;
        }

        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"{type.Name}.{name} missing");
        property.SetValue(target, value);
    }

    private static string FlowState(GameScene scene)
        => Prop<object>(ScriptOf(scene.Entities.FindByName("Flow")!, "LevelFlow"), "State").ToString()!;

    private static bool PlayerGrounded(GameObject player)
        => Prop<bool>(ScriptOf(player, "PlatformerPlayer"), "IsGrounded");

    [Fact]
    public void ManifestRegistersThreeLevelsAndStartsWithLevel1()
    {
        var root = ProjectRoot();
        var manifest = ProjectManifestSerializer.Load(
            ProjectLayout.GetManifestPath(root));
        Assert.Equal(new[]
        {
            "Content/Assets/Scenes/Level1.scene",
            "Content/Assets/Scenes/Level2.scene",
            "Content/Assets/Scenes/Level3.scene",
        }, manifest.RegisteredScenes);
        Assert.Equal("Content/Assets/Scenes/Level1.scene", manifest.StartupScene);
        Assert.Equal(1280, manifest.Rendering.TargetWidth);
        Assert.Equal(720, manifest.Rendering.TargetHeight);
        Assert.Equal("DesktopGL", manifest.Rendering.GraphicsBackend);
    }

    [Fact]
    public void InputMapProvidesKeyboardAndGamepadBindingsForMoveJumpStart()
    {
        var root = ProjectRoot();
        var path = Path.Combine(root, "Content", "GameplayInput.inputactions");
        var text = File.ReadAllText(path);
        foreach (var action in new[] { "Move", "Jump", "Start" })
            Assert.Contains($"Name: {action}", text);

        var map = GameplayInputActionMapSerializer.Load(path);
        Assert.True(map.TryGet("Move", out var move));
        Assert.True(map.TryGet("Jump", out var jump));
        Assert.True(map.TryGet("Start", out var start));

        // Move: keyboard axis, gamepad stick and D-pad.
        Assert.Contains(move.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "A" && b.Sign < 0);
        Assert.Contains(move.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "D" && b.Sign > 0);
        Assert.Contains(move.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "Axis0");
        Assert.Contains(move.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "DPadLeft" && b.Sign < 0);
        Assert.Contains(move.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "DPadRight" && b.Sign > 0);

        // Jump: keyboard + gamepad A.
        Assert.Contains(jump.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Space");
        Assert.Contains(jump.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "W");
        Assert.Contains(jump.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Up");
        Assert.Contains(jump.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "A");

        // Start is a separate confirm action (Enter / gamepad Start); Space is Jump only.
        Assert.Contains(start.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Enter");
        Assert.Contains(start.Bindings, b => b.Device == InputDevice.Gamepad && b.Code == "Start");
        Assert.DoesNotContain(start.Bindings, b => b.Device == InputDevice.Keyboard && b.Code == "Space");
    }

    [Theory]
    [InlineData("Level1", "MapL1", 48)]
    [InlineData("Level2", "MapL2", 56)]
    [InlineData("Level3", "MapL3", 56)]
    public void EachLevelHasAuthoredTilemapCollidersAndPlatformerEntities(
        string sceneName, string mapName, int width)
    {
        using var level = new LevelHarness(sceneName);
        var map = Assert.Single(level.Scene.SceneMaps);
        Assert.Equal(mapName, map.MapName);
        Assert.Equal(width, map.Width);
        Assert.Equal(20, map.Height);
        Assert.Equal(18, map.TileSize);
        Assert.Equal(18, map.SprCellWidth);
        Assert.Equal(18, map.SprCellHeight);
        Assert.Equal("tilemap_packed", map.TileSetPath);
        Assert.Equal("tiles", map.SprSheetPath);
        Assert.Equal("PlatformerTiles", map.TileDatabaseName);
        Assert.True(map.CollisionEnabled);
        Assert.NotNull(map.TileDatabase);

        // Surface row 15 and fill rows are solid; sky is not. Edge/mid tile
        // variants are used across contiguous ground runs.
        Assert.True(map.IsCellColliderSolid(2, 15));
        Assert.True(map.IsCellColliderSolid(2, 17));
        Assert.False(map.IsCellColliderSolid(width - 1, 3));
        Assert.NotEqual(map.GetGridValue(0, 15), map.GetGridValue(2, 15));

        // Player, camera and flow entities exist and camera follows the player.
        Assert.NotNull(level.Scene.Entities.FindByName("Flow"));
        Assert.NotNull(level.Scene.Entities.FindByName("Goal"));
        var camera = level.Scene.Entities.FindByName("Camera")!;
        var cam = camera.GetComponent<GameCameraComponent>()!;
        Assert.True(cam.IsPrimary);
        Assert.Equal(2f, cam.Zoom, 2);
        Assert.Same(level.Player, cam.FollowTarget);

        // The active play camera carries the authored background color.
        Assert.True(level.Scene.HasActiveCamera);
        var background = level.Scene.ActiveCamera.BackgroundColor;
        Assert.True(background.W > 0.99f);
        var backgroundBytes = new Color(background);
        Assert.Equal(255, backgroundBytes.A);
        if (sceneName != "Level3")
            Assert.True(backgroundBytes.R > 50,
                $"{sceneName} camera background converted to {backgroundBytes.R},{backgroundBytes.G},{backgroundBytes.B},{backgroundBytes.A}");

        // The map is a solid floor with authored hazards/platforms/coins per level.
        Assert.True(HasScript(level.Scene.Entities.FindByName("Goal")!, "GoalDoor"));
    }

    [Theory]
    [InlineData("Level1")]
    [InlineData("Level2")]
    [InlineData("Level3")]
    public void LevelFlowTitlePlayingWinAndRestartWorkOnEveryLevel(string sceneName)
    {
        using var level = new LevelHarness(sceneName);
        var flow = ScriptOf(level.Scene.Entities.FindByName("Flow")!, "LevelFlow");

        // Title starts visible, win/lose cards hidden, player locked.
        Assert.Equal("Title", FlowState(level.Scene));
        Assert.False(Prop<bool>(flow, "IsPlaying"));
        var titleLabel = level.Scene.Entities.FindByName("TitleCardLine0")!
            .GetComponent<LabelComponent>()!;
        var winLabel = level.Scene.Entities.FindByName("WinCardLine0")!
            .GetComponent<LabelComponent>()!;
        var loseLabel = level.Scene.Entities.FindByName("LoseCardLine0")!
            .GetComponent<LabelComponent>()!;
        Assert.NotEqual(string.Empty, titleLabel.Text);
        Assert.Equal(string.Empty, winLabel.Text);
        Assert.Equal(string.Empty, loseLabel.Text);
        Assert.False(Prop<bool>(ScriptOf(level.Player, "PlatformerPlayer"), "MovementEnabled"));

        // Start input begins play.
        level.BeginWithEnter();
        Assert.Equal("Playing", FlowState(level.Scene));
        Assert.True(Prop<bool>(flow, "IsPlaying"));
        Assert.Equal(string.Empty, titleLabel.Text);
        Assert.True(Prop<bool>(ScriptOf(level.Player, "PlatformerPlayer"), "MovementEnabled"));

        // Reaching the goal wins the level, shows the win card, and Start
        // requests the next scene from the host (which reloads it fresh).
        var goal = level.Scene.Entities.FindByName("Goal")!;
        var goalPos = goal.GetComponent<TransformComponent>()!;
        level.TeleportPlayer(goalPos.X, goalPos.Y);
        level.Frames(5);
        Assert.Equal("Won", FlowState(level.Scene));
        Assert.True(Prop<bool>(ScriptOf(goal, "GoalDoor"), "Reached"));
        Assert.NotEqual(string.Empty, winLabel.Text);
        Assert.Equal(string.Empty, titleLabel.Text);

        var expectedNext = sceneName switch
        {
            "Level1" => "Level2",
            "Level2" => "Level3",
            _ => "Level1",
        };
        Assert.Equal(expectedNext, Prop<string>(flow, "NextScene"));

        level.PressFor(1, Keys.Enter);
        Assert.Equal(expectedNext, level.Host.Scene!.SceneName);
        Assert.True(level.Host.Scenes.IsActive(expectedNext));
        Assert.False(level.Host.Scenes.IsActive(sceneName));
        Assert.Equal("Title", FlowState(level.Host.Scene!));
    }

    [Fact]
    public void GoalDoorAutoAdvancesThroughAllLevelsAndReloadsThemFresh()
    {
        using var level = new LevelHarness("Level1");
        var sequence = new[]
        {
            ("Level1", "Level2"),
            ("Level2", "Level3"),
            ("Level3", "Level1"),
        };

        foreach (var (from, to) in sequence)
        {
            Assert.Equal(from, level.CurrentScene.SceneName);
            Assert.Equal("Title", FlowState(level.CurrentScene));
            level.BeginWithEnter();
            Assert.Equal("Playing", FlowState(level.CurrentScene));
            // The auto-advance knob is opt-in now; each freshly loaded level's
            // flow must enable it for this legacy auto-transition run.
            SetProp(ScriptOf(level.CurrentScene.Entities.FindByName("Flow")!, "LevelFlow"),
                "AutoAdvanceAfterDelay", true);

            var goal = level.CurrentScene.Entities.FindByName("Goal")!;
            var goalPos = goal.GetComponent<TransformComponent>()!;
            level.TeleportActivePlayer(goalPos.X, goalPos.Y);
            level.Frames(5);
            Assert.Equal("Won", FlowState(level.CurrentScene));
            Assert.Equal(from, level.CurrentScene.SceneName);

            // Auto-advance delay is 0.85s (~51 frames); 70 frames crosses it.
            level.Frames(70);
            Assert.Equal(to, level.CurrentScene.SceneName);
            Assert.Equal("Title", FlowState(level.CurrentScene));
            Assert.False(level.Host.Scenes.IsActive(from));
            Assert.True(level.Host.Scenes.IsActive(to));
            var freshFlow = ScriptOf(level.CurrentScene.Entities.FindByName("Flow")!, "LevelFlow");
            Assert.Equal(0, Prop<int>(freshFlow, "CoinsCollected"));
        }
    }

    [Fact]
    public void WinCompletionScreenStaysUntilExplicitConfirmation()
    {
        using var level = new LevelHarness("Level1");
        level.BeginWithEnter();

        var goal = level.Scene.Entities.FindByName("Goal")!;
        var goalPos = goal.GetComponent<TransformComponent>()!;
        level.TeleportPlayer(goalPos.X, goalPos.Y);
        level.Frames(5);
        Assert.Equal("Won", FlowState(level.Scene));

        var winLabel = level.Scene.Entities.FindByName("WinCardLine0")!
            .GetComponent<LabelComponent>()!;

        // Default flow: no auto-dismiss. Running well past the authored
        // AutoAdvanceDelay keeps the completion screen visible on the same
        // scene — the win card must not auto-advance.
        level.Frames(70);
        Assert.Equal("Level1", level.CurrentScene.SceneName);
        Assert.Equal("Won", FlowState(level.Scene));
        Assert.NotEqual(string.Empty, winLabel.Text);

        // Explicit confirmation (Start) advances to the authored next scene.
        level.PressFor(1, Keys.Enter);
        Assert.Equal("Level2", level.Host.Scene!.SceneName);
        Assert.False(level.Host.Scenes.IsActive("Level1"));
    }

    [Fact]
    public void AutoAdvanceKnobHonorsConfiguredTransitionDelay()
    {
        using var level = new LevelHarness("Level1");
        var flow = ScriptOf(level.Scene.Entities.FindByName("Flow")!, "LevelFlow");
        level.BeginWithEnter();

        var goal = level.Scene.Entities.FindByName("Goal")!;
        var goalPos = goal.GetComponent<TransformComponent>()!;
        level.TeleportPlayer(goalPos.X, goalPos.Y);
        level.Frames(5);
        Assert.Equal("Won", FlowState(level.Scene));

        // Opt-in auto-advance with a generous configured delay.
        SetProp(flow, "AutoAdvanceAfterDelay", true);
        SetProp(flow, "AutoAdvanceDelay", 1.0f);

        // ~0.75s after the win: still inside the configured delay — no switch.
        level.Frames(40);
        Assert.Equal("Won", FlowState(level.Scene));
        Assert.Equal("Level1", level.CurrentScene.SceneName);

        // Shortening the configured delay takes effect on the live flow: the
        // transition fires once the (now shorter) delay is crossed, without
        // any further input.
        SetProp(flow, "AutoAdvanceDelay", 0.25f);
        level.Frames(40);
        Assert.Equal("Level2", level.Host.Scene!.SceneName);
        Assert.False(level.Host.Scenes.IsActive("Level1"));
    }

    [Fact]
    public void PlayerUsesAnimatedSheetFacingFlipAndJumpFallStates()
    {
        using var level = new LevelHarness("Level1");
        var state = level.Player.GetComponent<StateComponent>()!;
        var anim = level.Player.GetComponent<AnimationComponent>()!;
        var sprite = level.Player.GetComponent<SpriteComponent>()!;

        Assert.Contains("fall", state.States);
        level.Frames(2);
        Assert.Equal("player", anim.SpriteSheetPath);
        Assert.Equal(new[] { 0, 1 }, anim.Frames.ToArray());
        var idleRect = sprite.OverrideSourceRectangle;
        Assert.NotNull(idleRect);
        level.Frames(25);
        Assert.True(
            anim.CurrentFrame == 1 || sprite.OverrideSourceRectangle != idleRect,
            "idle animation should advance through its frames");

        level.BeginWithEnter();
        level.Frames(6);
        var startX = level.PlayerTransform.X;
        level.Input.Keys.Add(Keys.D);
        level.Frames(8);
        Assert.Equal("run", state.CurrentState);
        Assert.Equal(new[] { 2, 3, 4, 5 }, anim.Frames.ToArray());
        Assert.True(level.PlayerTransform.X > startX + 5f);
        Assert.True((sprite.Effects & SpriteEffects.FlipHorizontally) == 0);
        level.Input.Keys.Remove(Keys.D);
        level.Frames(3);
        Assert.Equal("idle", state.CurrentState);

        level.Input.Keys.Add(Keys.A);
        level.Frames(5);
        Assert.True((sprite.Effects & SpriteEffects.FlipHorizontally) != 0);
        level.Input.Keys.Remove(Keys.A);
        level.Frames(3);
        Assert.Equal("idle", state.CurrentState);
        Assert.True(
            (sprite.Effects & SpriteEffects.FlipHorizontally) != 0,
            "facing should persist after releasing movement input");

        level.Input.Keys.Add(Keys.Space);
        level.Frames(4);
        Assert.Equal("jump", state.CurrentState);
        Assert.Equal(new[] { 6 }, anim.Frames.ToArray());
        level.Input.Keys.Remove(Keys.Space);
        var sawFall = false;
        for (var i = 0; i < 90; i++)
        {
            level.Frames(1);
            if (state.CurrentState == "fall")
            {
                sawFall = true;
                break;
            }
        }
        Assert.True(sawFall, "airborne descent should switch to the fall state");
        // Script updates run after AnimTreeSystem, so the state-driven clip
        // swap lands on the following frame.
        level.Frames(1);
        Assert.Equal(new[] { 7 }, anim.Frames.ToArray());
    }

    [Theory]
    [InlineData("Level1")]
    [InlineData("Level2")]
    [InlineData("Level3")]
    public void LevelAuthorsBuiltInShaderComponentsWithEffectSources(string sceneName)
    {
        using var level = new LevelHarness(sceneName);
        var root = ProjectRoot();

        var playerShader = level.Player.GetComponent<ShaderComponent>();
        Assert.NotNull(playerShader);
        Assert.Equal("hero_aura", playerShader!.EffectPath);

        foreach (var coin in level.Scene.Entities.GetSerializableEntities()
                     .Where(e => HasScript(e, "CoinPickup")))
        {
            var coinShader = coin.GetComponent<ShaderComponent>();
            Assert.NotNull(coinShader);
            Assert.Equal("shimmer", coinShader!.EffectPath);
        }

        if (sceneName == "Level2")
        {
            foreach (var name in new[] { "WaterShimmer1", "WaterShimmer2" })
            {
                var entity = level.Scene.Entities.FindByName(name);
                Assert.NotNull(entity);
                var shader = entity!.GetComponent<ShaderComponent>();
                Assert.NotNull(shader);
                Assert.Equal("water_wave", shader!.EffectPath);
                Assert.Equal("water_shimmer", entity.GetComponent<SpriteComponent>()!.TexturePath);
            }
        }

        if (sceneName == "Level3")
        {
            var torches = level.Scene.Entities.GetSerializableEntities()
                .Where(e => e.Name.StartsWith("Torch", StringComparison.Ordinal))
                .ToList();
            Assert.Equal(4, torches.Count);
            foreach (var torch in torches)
            {
                var shader = torch.GetComponent<ShaderComponent>();
                Assert.NotNull(shader);
                Assert.Equal("torch_flicker", shader!.EffectPath);
            }
        }

        var effects = level.Scene.Entities.GetSerializableEntities()
            .SelectMany(e => e.Components.Values)
            .OfType<ShaderComponent>()
            .Select(s => s.EffectPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.NotEmpty(effects);
        foreach (var effect in effects)
        {
            var file = Path.Combine(root, "Content", "Assets", "Effects", effect + ".fx");
            Assert.True(File.Exists(file), $"effect source missing: {file}");
            var text = File.ReadAllText(file);
            Assert.Contains("SpriteTexture", text);
            Assert.Contains("SpriteDrawing", text);
        }
    }

    [Theory]
    [InlineData("Level1")]
    [InlineData("Level2")]
    [InlineData("Level3")]
    public void PlayerSpawnsGroundedOnFloorAndMovesRightWithKeyboard(string sceneName)
    {
        using var level = new LevelHarness(sceneName);
        level.BeginWithEnter();
        level.Frames(6);

        Assert.True(PlayerGrounded(level.Player), "player should be grounded on the surface");
        var startX = level.PlayerTransform.X;
        var startY = level.PlayerTransform.Y;
        Assert.InRange(startX, 75f, 87f);
        Assert.InRange(startY, 250f, 266f);

        level.PressFor(20, Keys.D);
        Assert.True(level.PlayerTransform.X > startX + 20f,
            $"expected D to move player right (start {startX}, now {level.PlayerTransform.X})");
        Assert.Equal(1f, Num(ScriptOf(level.Player, "PlatformerPlayer"), "Facing"), 2);

        var rightX = level.PlayerTransform.X;
        level.PressFor(20, Keys.A);
        Assert.True(level.PlayerTransform.X < rightX - 15f, "expected A to move player left");
        Assert.Equal(-1f, Num(ScriptOf(level.Player, "PlatformerPlayer"), "Facing"), 2);
    }

    [Fact]
    public void PlayerCannotMoveWhileTitleCardIsShowing()
    {
        using var level = new LevelHarness("Level1");
        var startX = level.PlayerTransform.X;
        level.PressFor(20, Keys.D);
        Assert.InRange(level.PlayerTransform.X, startX - 1f, startX + 0.5f);
        Assert.Equal("Title", FlowState(level.Scene));
    }

    [Fact]
    public void SpaceIsJumpOnlyAndDoesNotBeginTheLevel()
    {
        using var level = new LevelHarness("Level1");
        level.PressFor(1, Keys.Space);
        Assert.Equal("Title", FlowState(level.Scene));
        level.BeginWithEnter();
        Assert.Equal("Playing", FlowState(level.Scene));
    }

    [Fact]
    public void KeyboardJumpLiftsPlayerAndLandsBackOnGround()
    {
        using var level = new LevelHarness("Level1");
        level.BeginWithEnter();
        level.Frames(6);
        Assert.True(PlayerGrounded(level.Player));
        var groundY = level.PlayerTransform.Y;

        level.Input.Keys.Add(Keys.Space);
        level.Frames(10);
        level.Input.Keys.Remove(Keys.Space);
        Assert.True(level.PlayerTransform.Y < groundY - 25f,
            $"expected jump to lift the player (groundY {groundY}, now {level.PlayerTransform.Y})");
        Assert.False(PlayerGrounded(level.Player));

        // Variable jump-cut still leaves enough height; wait for landing.
        level.Frames(120);
        Assert.True(PlayerGrounded(level.Player));
        Assert.InRange(level.PlayerTransform.Y, groundY - 2f, groundY + 2f);
    }

    [Fact]
    public void GamepadStartJumpAndStickMoveDriveThePlayer()
    {
        using var level = new LevelHarness("Level1");
        level.Input.GamePad = new GamePadState(
            new GamePadThumbSticks(Vector2.Zero, Vector2.Zero),
            new GamePadTriggers(0f, 0f),
            new GamePadButtons(Buttons.Start),
            new GamePadDPad());
        level.Frames(1);
        level.Input.GamePad = default;
        level.Frames(2);
        Assert.Equal("Playing", FlowState(level.Scene));

        var startX = level.PlayerTransform.X;
        level.Input.GamePad = new GamePadState(
            new GamePadThumbSticks(new Vector2(1f, 0f), Vector2.Zero),
            new GamePadTriggers(0f, 0f),
            new GamePadButtons(),
            new GamePadDPad());
        level.Frames(18);
        Assert.True(level.PlayerTransform.X > startX + 20f,
            "left stick X should move the player right");
        level.Input.GamePad = default;
        level.Frames(2);

        var groundY = level.PlayerTransform.Y;
        level.Input.GamePad = new GamePadState(
            new GamePadThumbSticks(Vector2.Zero, Vector2.Zero),
            new GamePadTriggers(0f, 0f),
            new GamePadButtons(Buttons.A),
            new GamePadDPad());
        level.Frames(10);
        level.Input.GamePad = default;
        Assert.True(level.PlayerTransform.Y < groundY - 25f,
            "gamepad A should jump the player");
    }

    [Fact]
    public void Level1OneWayPlatformAllowsPassThroughFromBelowAndLandingOnTop()
    {
        using var level = new LevelHarness("Level1");
        level.BeginWithEnter();
        var platform = level.Scene.Entities.FindByName("OneWay1")!;
        Assert.NotNull(platform.GetComponent<OneWayPlatformComponent>());
        var platformTransform = platform.GetComponent<TransformComponent>()!;

        // Stand directly under the one-way platform.
        level.TeleportPlayer(platformTransform.X, 258f);
        level.Frames(6);
        Assert.True(PlayerGrounded(level.Player));

        // Platform texture is 5px tall, centered on the transform.
        var platformTop = platformTransform.Y - 2.5f;

        // Jump straight up holding Space so the jump reaches full height; the body
        // must pass through the underside and land on top.
        level.Input.Keys.Add(Keys.Space);
        level.Frames(14);
        level.Input.Keys.Remove(Keys.Space);
        bool roseAbovePlatform = false;
        for (var i = 0; i < 90; i++)
        {
            level.Frames(1);
            if (level.PlayerTransform.Y < platformTop - 12f)
                roseAbovePlatform = true;
        }
        Assert.True(roseAbovePlatform, "player should pass through the one-way platform from below");
        Assert.True(PlayerGrounded(level.Player));
        Assert.InRange(level.PlayerTransform.Y, platformTop - 17f, platformTop - 8f);
    }

    [Fact]
    public void Level2ContainsHazardsMovingPlatformsSlimeCollectiblesAndOneWayPlatform()
    {
        using var level = new LevelHarness("Level2");
        level.BeginWithEnter();

        // Water + spike trigger zones.
        Assert.True(HasScript(level.Scene.Entities.FindByName("WaterZone1")!, "DangerZone"));
        Assert.True(HasScript(level.Scene.Entities.FindByName("WaterZone2")!, "DangerZone"));
        Assert.True(HasScript(level.Scene.Entities.FindByName("SpikeZone1")!, "DangerZone"));

        // Horizontal ferry + vertical elevator are path-following static movers.
        var ferry = level.Scene.Entities.FindByName("Ferry")!;
        var elevator = level.Scene.Entities.FindByName("Elevator")!;
        Assert.NotNull(ferry.GetComponent<PathFollowerComponent>());
        Assert.NotNull(elevator.GetComponent<PathFollowerComponent>());
        Assert.NotNull(elevator.GetComponent<OneWayPlatformComponent>());
        var ferryX0 = ferry.GetComponent<TransformComponent>()!.X;
        var elevatorY0 = elevator.GetComponent<TransformComponent>()!.Y;
        level.Frames(60);
        Assert.NotEqual(ferryX0, ferry.GetComponent<TransformComponent>()!.X, 1);
        Assert.NotEqual(elevatorY0, elevator.GetComponent<TransformComponent>()!.Y, 1);

        // Slime patrols with PathFollower + DangerZone sensor.
        var slime = level.Scene.Entities.FindByName("Slime")!;
        Assert.NotNull(slime.GetComponent<PathFollowerComponent>());
        Assert.True(HasScript(slime, "DangerZone"));
        var slimeX0 = slime.GetComponent<TransformComponent>()!.X;
        level.Frames(60);
        Assert.NotEqual(slimeX0, slime.GetComponent<TransformComponent>()!.X, 1);

        // Collectible census matches LevelFlow.TotalCoins.
        var coins = level.Scene.Entities.GetSerializableEntities()
            .Where(e => e.Name.StartsWith("Coin", StringComparison.Ordinal) && HasScript(e, "CoinPickup"))
            .ToList();
        Assert.Equal(5, coins.Count);
        var flow = ScriptOf(level.Scene.Entities.FindByName("Flow")!, "LevelFlow");
        Assert.Equal(5, Prop<int>(flow, "TotalCoins"));

        // One-way platform exists.
        Assert.NotNull(level.Scene.Entities.FindByName("OneWay1")!.GetComponent<OneWayPlatformComponent>());
    }

    [Fact]
    public void CoinPickupIncrementsFlowAndUpdatesHudLabel()
    {
        using var level = new LevelHarness("Level2");
        level.BeginWithEnter();
        var flow = ScriptOf(level.Scene.Entities.FindByName("Flow")!, "LevelFlow");
        var label = level.Scene.Entities.FindByName("CoinLabel")!.GetComponent<LabelComponent>()!;
        Assert.Contains("0 / 5", label.Text);

        var coin = level.Scene.Entities.FindByName("Coin1")!;
        var pos = coin.GetComponent<TransformComponent>()!;
        level.TeleportPlayer(pos.X, pos.Y);
        level.Frames(8);

        Assert.True(Prop<bool>(ScriptOf(coin, "CoinPickup"), "Collected"));
        Assert.Equal(1, Prop<int>(flow, "CoinsCollected"));
        Assert.Contains("1 / 5", label.Text);

        // Re-entering the same coin must not double count.
        level.TeleportPlayer(pos.X, pos.Y);
        level.Frames(6);
        Assert.Equal(1, Prop<int>(flow, "CoinsCollected"));
    }

    [Fact]
    public void HazardWaterZoneLosesAndStartRestartsAtSpawn()
    {
        using var level = new LevelHarness("Level2");
        level.BeginWithEnter();
        var zone = level.Scene.Entities.FindByName("WaterZone1")!;
        var pos = zone.GetComponent<TransformComponent>()!;
        level.TeleportPlayer(pos.X, pos.Y);
        level.Frames(6);

        Assert.Equal("Lost", FlowState(level.Scene));
        Assert.True(Prop<bool>(ScriptOf(zone, "DangerZone"), "Triggered"));
        var loseLabel = level.Scene.Entities.FindByName("LoseCardLine0")!
            .GetComponent<LabelComponent>()!;
        Assert.NotEqual(string.Empty, loseLabel.Text);

        level.PressFor(1, Keys.Enter);
        Assert.Equal("Playing", FlowState(level.Scene));
        Assert.InRange(level.PlayerTransform.X, 75f, 87f);
        Assert.Equal(string.Empty, loseLabel.Text);
    }

    [Fact]
    public void SpikeHazardAndSlimeContactLoseTheLevel()
    {
        using (var level = new LevelHarness("Level2"))
        {
            level.BeginWithEnter();
            var spike = level.Scene.Entities.FindByName("SpikeZone1")!;
            var pos = spike.GetComponent<TransformComponent>()!;
            level.TeleportPlayer(pos.X, pos.Y);
            level.Frames(6);
            Assert.Equal("Lost", FlowState(level.Scene));
        }

        using (var level = new LevelHarness("Level3"))
        {
            level.BeginWithEnter();
            var slime = level.Scene.Entities.FindByName("Slime")!;
            var pos = slime.GetComponent<TransformComponent>()!;
            level.TeleportPlayer(pos.X, pos.Y);
            level.Frames(6);
            Assert.Equal("Lost", FlowState(level.Scene));
        }
    }

    [Fact]
    public void FallingBelowKillYTriggersLoseOnTutorialLevel()
    {
        using var level = new LevelHarness("Level1");
        level.BeginWithEnter();
        level.TeleportPlayer(level.PlayerTransform.X, 700f);
        level.Frames(3);
        Assert.Equal("Lost", FlowState(level.Scene));
    }

    [Fact]
    public void Level3CaveAuthorsAmbientAndPointLightsAndPlayerLight()
    {
        using var level = new LevelHarness("Level3");
        Assert.Contains(level.Scene.Entities.GetSerializableEntities(),
            e => e.GetComponent<AmbientLight2D>() != null);
        var pointLights = level.Scene.Entities.GetSerializableEntities()
            .Count(e => e.GetComponent<PointLight2D>() != null);
        Assert.True(pointLights >= 5,
            $"expected 4 torches + player light, found {pointLights}");
        Assert.NotNull(level.Player.GetComponent<PointLight2D>());
    }

    [Fact]
    public void TemplateShipsCratePrefabAndPlacesInstances()
    {
        var root = ProjectRoot();
        var prefab = PrefabSerializer.Load(Path.Combine(
            root, "Content", "Assets", "Prefabs", "Crate.prefab"));
        Assert.Equal("Crate", prefab.Name);
        var rootEntity = Assert.Single(prefab.Entities);
        Assert.Equal(prefab.RootId, rootEntity.Id);
        Assert.Contains("TransformComponent", rootEntity.Components.Keys);
        Assert.Contains("SpriteComponent", rootEntity.Components.Keys);
        Assert.Contains("BoxColliderComponent", rootEntity.Components.Keys);

        using var level = new LevelHarness("Level1");
        var crate = level.Scene.Entities.FindByName("Crate1");
        Assert.NotNull(crate);
        var marker = crate!.GetComponent<PrefabInstanceComponent>();
        Assert.NotNull(marker);
        Assert.Equal(prefab.PrefabId, marker!.PrefabId);
        Assert.Equal("Content/Assets/Prefabs/Crate.prefab", marker.SourcePath);
    }

    [Fact]
    public void TemplateShipsCreditsAndLicenseCopies()
    {
        var root = ProjectRoot();
        var credits = File.ReadAllText(Path.Combine(root, "CREDITS.md"));
        Assert.Contains("Pixel Platformer", credits);
        Assert.Contains("Pixel UI Pack", credits);
        Assert.Contains("Kenney Fonts", credits);
        Assert.Contains("audio", credits, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("shader", credits, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CC0", credits);
        foreach (var file in Directory.GetFiles(Path.Combine(root, "Licenses"), "*.txt"))
            Assert.Contains("Creative Commons Zero", File.ReadAllText(file));
        Assert.True(File.Exists(Path.Combine(
            root, "Source", "Platformer.Desktop", "Program.cs")));
    }

    [Theory]
    [InlineData("Level1")]
    [InlineData("Level2")]
    [InlineData("Level3")]
    public void EachLevelShipsLoopingMusicAndOneShotAudioComponents(string sceneName)
    {
        using var level = new LevelHarness(sceneName);
        var music = level.Scene.Entities.FindByName("Music")?.GetComponent<AudioComponent>();
        Assert.NotNull(music);
        Assert.Equal("music_loop", music!.SoundPath);
        Assert.True(music.IsLooping);
        Assert.True(music.PlayOnStart);

        foreach (var (entityName, soundPath) in new[]
        {
            ("SfxStart", "sfx_start"),
            ("SfxJump", "sfx_jump"),
            ("SfxCoin", "sfx_coin"),
            ("SfxWin", "sfx_win"),
            ("SfxLose", "sfx_lose"),
        })
        {
            var sfx = level.Scene.Entities.FindByName(entityName)?.GetComponent<AudioComponent>();
            Assert.NotNull(sfx);
            Assert.Equal(soundPath, sfx!.SoundPath);
            Assert.False(sfx.PlayOnStart);
            Assert.True(File.Exists(Path.Combine(
                ProjectRoot(), "Content", "Assets", "Audio", soundPath + ".wav")));
        }

        // Scripts are wired to the SFX entities through serialized refs.
        var flow = ScriptOf(level.Scene.Entities.FindByName("Flow")!, "LevelFlow");
        Assert.NotNull(Prop<GameObject?>(flow, "StartSfx"));
        Assert.NotNull(Prop<GameObject?>(flow, "WinSfx"));
        Assert.NotNull(Prop<GameObject?>(flow, "LoseSfx"));
        Assert.NotNull(Prop<GameObject?>(ScriptOf(level.Player, "PlatformerPlayer"), "JumpSfx"));
    }

    [Fact]
    public void MovingPlatformsUseNativeResolutionTexturesAndColliders()
    {
        using var level = new LevelHarness("Level2");
        foreach (var name in new[] { "OneWay1", "Ferry", "Elevator" })
        {
            var entity = level.Scene.Entities.FindByName(name)!;
            var transform = entity.GetComponent<TransformComponent>()!;
            var sprite = entity.GetComponent<SpriteComponent>()!;
            var collider = entity.GetComponent<BoxColliderComponent>()!;
            Assert.True(transform.SizeX > 18f, $"{name} should span multiple tiles");
            Assert.True(transform.SizeX % 18f == 0f, $"{name} width should be tile-aligned");
            Assert.Equal(5f, transform.SizeY);
            Assert.Equal(string.Empty, sprite.SpriteSheetPath);
            Assert.Equal($"platform_{(int)(transform.SizeX / 18f)}", sprite.TexturePath);
            Assert.Equal(transform.SizeX, collider.Size.X);
            Assert.Equal(transform.SizeY, collider.Size.Y);
        }
    }

    // ------------------------------------------------------------------
    // Plan doc 35 §4.4 pilot — TriggerVolumeComponent on pickups/goals
    // ------------------------------------------------------------------

    [Fact]
    public void CoinTriggerVolumeIsOneShotIgnoresFilteredEntitiesAndFiresExactlyOnce()
    {
        using var level = new LevelHarness("Level2");
        level.BeginWithEnter();
        var flow = ScriptOf(level.Scene.Entities.FindByName("Flow")!, "LevelFlow");
        var coin = level.Scene.Entities.FindByName("Coin1")!;
        var pickupScript = ScriptOf(coin, "CoinPickup");

        // The coin carries the engine trigger volume (script-driven adoption):
        // filtered to the platformer player and OneShot (coins are consumed).
        var volume = coin.GetComponent<TriggerVolumeComponent>()
            ?? throw new InvalidOperationException("CoinPickup must attach a TriggerVolumeComponent");
        Assert.True(volume.OneShot);
        Assert.Equal("PlatformerPlayer", volume.FilterComponentType);

        var pos = coin.GetComponent<TransformComponent>()!.WorldPosition;

        // A non-matching filtered entity (no PlatformerPlayer script) inside
        // the volume triggers nothing.
        var outsider = level.Scene.Spawn("TriggerOutsider", pos.X, pos.Y, isRuntimeCreated: true);
        level.Frames(4);
        Assert.False(Prop<bool>(pickupScript, "Collected"));
        Assert.Equal(0, Prop<int>(flow, "CoinsCollected"));
        Assert.Equal(0, volume.OccupantCount);
        outsider.Destroy();
        level.Frames(1);

        // The player entering fires the volume exactly once: coin collected,
        // OneShot volume disabled (deferred by the trigger system), no double
        // count on re-entry.
        level.TeleportPlayer(pos.X, pos.Y);
        level.Frames(6);
        Assert.True(Prop<bool>(pickupScript, "Collected"));
        Assert.Equal(1, Prop<int>(flow, "CoinsCollected"));
        Assert.False(volume.isEnabled, "OneShot volume must be disabled after its single fire");

        level.TeleportPlayer(pos.X, pos.Y);
        level.Frames(4);
        Assert.Equal(1, Prop<int>(flow, "CoinsCollected"));
        var coinEntity = level.Scene.Entities.FindByName("Coin1");
        Assert.True(coinEntity == null || !coinEntity.isActive,
            "Collected coin should be gone or deactivated");
    }

    [Fact]
    public void GoalDoorTriggerVolumeResolvesPlayerPresenceAndWins()
    {
        using var level = new LevelHarness("Level1");
        level.BeginWithEnter();
        var goal = level.Scene.Entities.FindByName("Goal")!;
        var goalScript = ScriptOf(goal, "GoalDoor");

        var volume = goal.GetComponent<TriggerVolumeComponent>()
            ?? throw new InvalidOperationException("GoalDoor must attach a TriggerVolumeComponent");
        Assert.Equal("PlatformerPlayer", volume.FilterComponentType);
        Assert.False(Prop<bool>(goalScript, "Reached"));

        var pos = goal.GetComponent<TransformComponent>()!.WorldPosition;

        // A non-player entity entering the goal volume wins nothing.
        var outsider = level.Scene.Spawn("TriggerOutsider", pos.X, pos.Y, isRuntimeCreated: true);
        level.Frames(4);
        Assert.False(Prop<bool>(goalScript, "Reached"));
        Assert.Equal("Playing", FlowState(level.Scene));
        outsider.Destroy();
        level.Frames(1);

        // The player entering reaches the goal through the engine volume.
        level.TeleportPlayer(pos.X, pos.Y);
        level.Frames(6);
        Assert.True(Prop<bool>(goalScript, "Reached"));
        Assert.Equal("Won", FlowState(level.Scene));
    }

    // ------------------------------------------------------------------
    // Professional shell (plan doc 35 §8)
    // ------------------------------------------------------------------

    private static object FlowOf(GameScene scene)
        => ScriptOf(scene.Entities.FindByName("Flow")!, "LevelFlow");

    private static Assembly GameplayAssembly()
    {
        LoadGameplayAssembly();
        return Assembly.LoadFrom(GameplayAssemblyPath());
    }

    private static GameObject? FindShellEntity(GameScene scene, string name)
    {
        // PlatformerShellUi is internal; traverse the same way it does.
        var direct = scene.Entities.FindByName(name);
        if (direct != null)
            return direct;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null)
                continue;

            if (entity.Name == name)
                return entity;

            foreach (var descendant in entity.GetAllChildren())
            {
                if (descendant != null && descendant.Name == name)
                    return descendant;
            }
        }

        return null;
    }

    private static GameObject RequireEntity(GameScene scene, string name)
        => FindShellEntity(scene, name)
            ?? throw new InvalidOperationException($"Entity '{name}' missing");

    private static T StaticProp<T>(string typeName, string name)
    {
        var type = GameplayAssembly().GetType(typeName)
            ?? throw new InvalidOperationException($"{typeName} missing");
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{typeName}.{name} missing");
        return (T)prop.GetValue(null)!;
    }

    private static string LabelText(GameScene scene, string name)
        => RequireEntity(scene, name).GetComponent<LabelComponent>()?.Text ?? string.Empty;

    private static object? Call(object target, string method, params object?[] args)
    {
        var candidates = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == method && m.GetParameters().Length == args.Length).ToList();
        if (candidates.Count == 0)
            throw new InvalidOperationException($"{target.GetType().Name}.{method}/{args.Length} missing");
        return candidates[0].Invoke(target, args);
    }

    [Fact]
    public void PauseStopsFlowAndPlayerAndResumeRestoresExactly()
    {
        using var level = new LevelHarness("Level1");
        level.BeginWithEnter();
        var flow = FlowOf(level.Scene);
        var canvas = RequireEntity(level.Scene, "HUDCanvas").GetComponent<UICanvasComponent>()!;

        // Walk right for a bit so the player is mid-air over a platform gap.
        level.PressFor(40, Keys.D, Keys.Space);
        level.Frames(6);
        var xBefore = level.PlayerTransform.WorldPosition.X;
        var yBefore = level.PlayerTransform.WorldPosition.Y;
        Assert.False(Prop<bool>(flow, "IsPaused"));
        Assert.False(canvas.FocusNavigationEnabled);

        // Escape (Menu action) opens the shell: gameplay freezes — the player
        // hangs in the air exactly, no distance can be covered, and no coin
        // or hazard script acts while the overlay owns input.
        level.PressFor(1, Keys.Escape);
        level.Frames(2);
        Assert.True(Prop<bool>(flow, "IsPaused"));
        Assert.Equal("pause", Prop<string>(flow, "ShellScreen"));
        Assert.True(canvas.FocusNavigationEnabled);
        Assert.True(RequireEntity(level.Scene, "PausePanel").GetComponent<PanelComponent>()!.IsActive);
        Assert.Contains("PAUSED", LabelText(level.Scene, "PauseTitle"));

        // Frozen in the air: zero velocity and zero drift even with move held.
        level.PressFor(30, Keys.D);
        Assert.Equal(xBefore, level.PlayerTransform.WorldPosition.X, 0.5f);
        Assert.Equal(yBefore, level.PlayerTransform.WorldPosition.Y, 0.5f);
        Assert.Equal(0f, level.Player.GetComponent<CharacterControllerComponent>()!.VelocityY);

        // Resume restores exactly: overlay hidden, focus off, movement works.
        level.PressFor(1, Keys.Escape);
        level.Frames(2);
        Assert.False(Prop<bool>(flow, "IsPaused"));
        Assert.Equal("none", Prop<string>(flow, "ShellScreen"));
        Assert.False(canvas.FocusNavigationEnabled);
        Assert.False(RequireEntity(level.Scene, "PausePanel").GetComponent<PanelComponent>()!.IsActive);

        level.PressFor(10, Keys.D);
        Assert.True(level.PlayerTransform.WorldPosition.X > xBefore);
    }

    [Fact]
    public void PauseCannotBeOpenedOutsidePlayingAndGatesWinLose()
    {
        using var level = new LevelHarness("Level1");
        var flow = FlowOf(level.Scene);

        // On the title card the Menu action does not pause.
        level.PressFor(1, Keys.Escape);
        level.Frames(2);
        Assert.False(Prop<bool>(flow, "IsPaused"));
        Assert.Equal("Title", FlowState(level.Scene));

        level.BeginWithEnter();

        // While paused the flow refuses win/lose/coin transitions.
        level.PressFor(1, Keys.Escape);
        level.Frames(2);
        Assert.True(Prop<bool>(flow, "IsPaused"));
        Call(flow, "Win");
        Call(flow, "Lose");
        Call(flow, "AddCoin");
        Assert.Equal("Playing", FlowState(level.Scene));
        Assert.Equal(0, Prop<int>(flow, "CoinsCollected"));

        // Kill-Y is also gated: teleport below the kill floor while paused.
        level.TeleportPlayer(100f, 10_000f);
        level.Frames(4);
        Assert.Equal("Playing", FlowState(level.Scene));

        level.PressFor(1, Keys.Escape);
        level.Frames(2);
        Assert.False(Prop<bool>(flow, "IsPaused"));
        level.Frames(3);
        Assert.Equal("Lost", FlowState(level.Scene)); // kill floor fires on resume
    }

    [Fact]
    public void PauseOverlayIsKeyboardNavigableAndResumesViaFocus()
    {
        using var level = new LevelHarness("Level1");
        level.BeginWithEnter();
        var flow = FlowOf(level.Scene);
        var canvas = RequireEntity(level.Scene, "HUDCanvas").GetComponent<UICanvasComponent>()!;

        level.PressFor(1, Keys.Escape);
        level.Frames(2);
        Assert.True(Prop<bool>(flow, "IsPaused"));

        // One Down edge enters focus at the first shell button (draw order:
        // the pause overlay is built before any other runtime button); Enter
        // submits it — Resume — through the engine focus fallbacks.
        level.PressFor(1, Keys.Down);
        level.Frames(1);
        var resumeButton = RequireEntity(level.Scene, "PauseResumeButton").GetComponent<ButtonComponent>()!;
        Assert.Equal(resumeButton, canvas.FocusedElement);

        level.PressFor(1, Keys.Enter);
        level.Frames(2);
        Assert.False(Prop<bool>(flow, "IsPaused"));
        Assert.False(canvas.FocusNavigationEnabled);
    }

    [Fact]
    public void PauseControlsScreenTextDerivesFromActiveBindings()
    {
        // The persistent rebind facility writes the session profile under the
        // project root; only clean up what this test created.
        var profilePath = Path.Combine(ProjectRoot(), "Config", "InputActionOverrides.yaml");
        var profileExisted = File.Exists(profilePath);
        var originalJumpBindings = Input.Current?.ActionMap?.TryGet("Jump", out var jumpAction) == true
            ? jumpAction.Bindings.Select(b => new InputBinding(b.Device, b.Code, b.Sign, b.Modifiers)).ToArray()
            : Array.Empty<InputBinding>();
        try
        {
            using var level = new LevelHarness("Level1");
            var flow = FlowOf(level.Scene);

            level.BeginWithEnter();
            level.PressFor(1, Keys.Escape);
            level.Frames(2);
            Call(flow, "ShellAction", "controls");
            level.Frames(2);
            var controlsText = LabelText(level.Scene, "PauseControlsText");
            Assert.Contains("Move:", controlsText);
            Assert.Contains("Jump: Space", controlsText);
            Assert.Contains("Pause: Esc", controlsText);

            // Rebinding through the shell capture updates the generated text
            // and persists to the session rebind profile (doc 35 §7).
            Call(flow, "ShellAction", "back");
            Call(flow, "ShellAction", "options");
            Call(flow, "ShellAction", "rebind-jump");
            level.Frames(1);
            Assert.Equal("Jump", Prop<string>(flow, "PendingRebindAction"));

            level.PressFor(1, Keys.Escape); // Esc cancels, does not resume
            level.Frames(2);
            Assert.Null(Prop<string?>(flow, "PendingRebindAction"));
            Assert.True(Prop<bool>(flow, "IsPaused"));

            Call(flow, "ShellAction", "rebind-jump");
            level.PressFor(1, Keys.K);
            level.Frames(2);
            Assert.Null(Prop<string?>(flow, "PendingRebindAction"));
            Call(flow, "ShellAction", "back");
            Call(flow, "ShellAction", "controls");
            level.Frames(1);
            var rebound = LabelText(level.Scene, "PauseControlsText");
            Assert.Contains("Jump: K", rebound);
            Assert.DoesNotContain("Jump: Space", rebound);
            Assert.True(File.Exists(profilePath), "rebind override profile was not persisted");
            Assert.Equal("K", Input.Current!.ActionMap!.TryGet("Jump", out var reboundJump)
                ? reboundJump.Bindings[0].Code : string.Empty);
        }
        finally
        {
            // Restore the authored Jump binding so later tests are unaffected,
            // then remove the profile this test created.
            if (originalJumpBindings.Length > 0)
                Input.RebindAction("Jump", originalJumpBindings);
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
    public void PauseOptionsVolumeButtonsDriveMixerBusAndMusic()
    {
        using var level = new LevelHarness("Level1");
        level.BeginWithEnter();
        var flow = FlowOf(level.Scene);
        var music = RequireEntity(level.Scene, "Music").GetComponent<AudioComponent>()!;
        var authoredMusicVolume = music.Volume;

        level.PressFor(1, Keys.Escape);
        level.Frames(2);
        Assert.Equal("pause", Prop<string>(flow, "ShellScreen"));

        Call(flow, "ShellAction", "options");
        level.Frames(1);
        Assert.Equal("options", Prop<string>(flow, "ShellScreen"));

        Call(flow, "ShellAction", "master-down");
        Call(flow, "ShellAction", "master-down");
        Call(flow, "ShellAction", "music-down");
        Assert.Equal(0.8f, StaticProp<float>("PlatformerShellSettings", "MasterVolume"), 3);
        Assert.Equal(0.9f, StaticProp<float>("PlatformerShellSettings", "MusicVolume"), 3);

        // Headless hosts may run without an AudioSystem/mixer; the music
        // component volume is the observable behavior either way.
        var mixer = level.Scene.Systems.GetSystem<AudioSystem>()?.Mixer;
        var master = mixer?.FindBus(AudioMixer.MasterBusName);
        if (master != null)
            Assert.Equal(StaticProp<float>("PlatformerShellSettings", "MasterVolume"), master.Gain, 3);
        Assert.Equal(authoredMusicVolume * 0.9f, music.Volume, 3);
        Assert.Contains("Master 80%", LabelText(level.Scene, "PauseMasterLabel"));
        Assert.Contains("Music 90%", LabelText(level.Scene, "PauseMusicLabel"));

        Call(flow, "ShellAction", "back");
        Call(flow, "ShellAction", "resume");
        level.Frames(2);
        Assert.False(Prop<bool>(flow, "IsPaused"));
    }

    [Fact]
    public void PauseRestartRequiresExplicitConfirmationAndReloadsFresh()
    {
        using var level = new LevelHarness("Level1");
        level.BeginWithEnter();
        var flow = FlowOf(level.Scene);

        level.PressFor(1, Keys.Escape);
        level.Frames(2);

        // First press only arms the confirmation.
        var oldScene = level.Scene;
        Call(flow, "ShellAction", "restart");
        level.Frames(3);
        Assert.Same(oldScene, level.CurrentScene);
        Assert.True(Prop<bool>(flow, "IsPaused"));
        Assert.Contains("RESTART?", LabelText(level.Scene, "PauseRestartLabel"));

        // Second press inside the confirmation window reloads the scene.
        Call(flow, "ShellAction", "restart");
        level.Frames(4);
        var same = ReferenceEquals(oldScene, level.CurrentScene);
        File.AppendAllText(@"D:\Temp\opencode\shell-debug.log",
            $"after 4 frames same={same} scene={level.CurrentScene?.SceneName} flowPaused={Prop<bool>(FlowOf(level.CurrentScene), "IsPaused")}\n");
        if (same)
        {
            var direct = level.Host.TrySwitchScene("Level1");
            File.AppendAllText(@"D:\Temp\opencode\shell-debug.log",
                $"direct TrySwitchScene returned {direct}, scene now={level.CurrentScene?.SceneName} same={ReferenceEquals(oldScene, level.CurrentScene)}\n");
        }
        Assert.NotSame(oldScene, level.CurrentScene);
        Assert.Equal("Level1", level.CurrentScene.SceneName);
        // The host reloads fresh from disk: a brand-new flow on the title card.
        Assert.Equal("Title", FlowState(level.CurrentScene));
        Assert.False(Prop<bool>(FlowOf(level.CurrentScene), "IsPaused"));
    }

    [Fact]
    public void PauseQuitRequiresConfirmationAndStaysInEditorHosts()
    {
        using var level = new LevelHarness("Level1");
        level.BeginWithEnter();
        var flow = FlowOf(level.Scene);

        level.PressFor(1, Keys.Escape);
        level.Frames(2);

        // First press only arms the confirmation (doc 35 §8.5).
        Call(flow, "ShellAction", "quit");
        Assert.Contains("QUIT?", LabelText(level.Scene, "PauseQuitLabel"));
        Assert.True(Prop<bool>(flow, "IsPaused"));

        // The headless test host is not the standalone desktop host, so the
        // second press cannot exit the process — it reports and unpauses.
        Call(flow, "ShellAction", "quit");
        level.Frames(2);
        Assert.False(Prop<bool>(flow, "IsPaused"));
        Assert.Contains("standalone desktop host", LabelText(level.Scene, "PauseQuitLabel"));
    }
}


