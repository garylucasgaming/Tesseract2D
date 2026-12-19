using Engine.Core.ECS;
using Engine.Core.ECS.Managers;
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
/// Two-host state-isolation verification for the template runtime-state work
/// (plan doc 35, section 5): process-wide statics were replaced with
/// scene-owned or session-owned state, so constructing two host/session
/// instances in one process must never share gameplay state — run state
/// mutated in host A is not visible in host B, scene-owned match state does
/// not outlive its scene, and per-scene systems are distinct instances.
/// </summary>
public sealed class TemplateStateIsolationTests
{
    private static string RepoRoot()
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    private static string TemplateRoot(string template)
    {
        var root = Path.Combine(RepoRoot(), "Templates", template);
        Assert.True(Directory.Exists(root), $"Template project not found at {root}");
        return root;
    }

    private static string GameplayAssemblyPath(string templateRoot, string project, string assembly)
        => Path.Combine(templateRoot, "Source", project, "bin", "Debug", "net8.0", assembly + ".dll");

    private static void EnsureGameplayAssemblyBuilt(string templateRoot, string project, string assembly)
    {
        lock (typeof(TemplateStateIsolationTests))
        {
            var csproj = Path.Combine(templateRoot, "Source", project, project + ".csproj");
            var scriptsDir = Path.Combine(templateRoot, "Content", "Assets", "Scripts");
            var dll = GameplayAssemblyPath(templateRoot, project, assembly);
            var scriptsNewest = Directory.Exists(scriptsDir)
                ? Directory.GetFiles(scriptsDir, "*.cs").Select(File.GetLastWriteTimeUtc)
                    .DefaultIfEmpty(DateTime.MinValue).Max()
                : DateTime.MinValue;

            if (File.Exists(dll) && File.GetLastWriteTimeUtc(dll) >= scriptsNewest)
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
                var tail = string.Join("\n", output.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).TakeLast(15));
                throw new InvalidOperationException($"Building {project} failed (exit {process.ExitCode}):\n{tail}");
            }
        }
    }

    private static Assembly GameplayAssembly(string template, string project, string assembly)
    {
        var templateRoot = TemplateRoot(template);
        EnsureGameplayAssemblyBuilt(templateRoot, project, assembly);
        var dll = GameplayAssemblyPath(templateRoot, project, assembly);
        Assert.True(File.Exists(dll), $"{assembly} not built at {dll}");
        var loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == assembly);
        return loaded ?? Assembly.LoadFrom(dll);
    }

    private static Type GameplayType(Assembly gameplay, string name)
    {
        var type = gameplay.GetType(name);
        Assert.True(type != null, $"Type {name} missing from {gameplay.GetName().Name}");
        return type!;
    }

    private static object PropObj(object target, string name)
    {
        var type = target.GetType();
        var prop = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null) return prop.GetValue(target)!;
        return type.GetField(name, BindingFlags.Public | BindingFlags.Instance)!
            .GetValue(target)!;
    }

    private static void SetProp(object target, string name, object? value)
    {
        var prop = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (prop != null && prop.CanWrite)
        {
            prop.SetValue(target, value);
            return;
        }

        var field = target.GetType().GetField(name, BindingFlags.Public | BindingFlags.Instance);
        Assert.True(field != null, $"{target.GetType().Name}.{name} is not settable");
        field!.SetValue(target, value);
    }

    private static object CallStatic(Type type, string method, params object?[] args)
    {
        var info = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static)!;
        return info.Invoke(null, args)!;
    }

    private sealed class ScriptedInputSource : IInputSource
    {
        private readonly Func<InputSnapshot> _capture;
        public ScriptedInputSource(Func<InputSnapshot> capture) => _capture = capture;
        public InputSnapshot Capture() => _capture();
    }

    /// <summary>A minimal host: per-test context + session + scene load, no graphics device.</summary>
    private sealed class HostHandle : IDisposable
    {
        public EngineContext Context { get; }
        public SessionGlobals Session { get; }
        public GameHost Host { get; }

        public HostHandle(string projectRoot)
        {
            Context = new EngineContext { CurrentProjectRoot = projectRoot, PlayState = true };
            Context.CurrentProjectManifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(projectRoot));
            Session = new SessionGlobals(Context, new ScriptedInputSource(() => new InputSnapshot(
                Vector2.Zero, false, new KeyboardState(), false, true)));
            Host = new GameHost(Context, Session, new NullFrameRenderer());
        }

        public GameScene Scene => Host.Scene!;

        public void Load(string templateRoot, string sceneFile, bool headlessSheets = false, int warmFrames = 3)
        {
            var database = new DatabaseManager();
            database.LoadAllDatabasesFromFolder(Context.DatabasePath);
            Host.LoadScene(Path.Combine(templateRoot, "Content", "Assets", "Scenes", sceneFile), database);
            if (headlessSheets)
            {
                var animSystem = Scene.Systems.GetSystem<Engine.Core.ECS.Systems.AnimationSystem>()!;
                animSystem.SheetResolver = path => ResolveHeadlessSheet(Context, path);
                var treeSystem = Scene.Systems.GetSystem<Engine.Core.ECS.Systems.AnimTreeSystem>()!;
                treeSystem.SheetResolver = path => ResolveHeadlessSheet(Context, path);
            }
            Host.Render();
            Host.RunFrames(warmFrames, 1f / 60f);
        }

        public void Dispose() => Host.Shutdown();
    }

    /// <summary>Headless spritesheet resolution (same approach as TopDownRpgTemplateTests).</summary>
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

    // ------------------------------------------------------------------
    // TopDownRpg: session-owned run state
    // ------------------------------------------------------------------

    [Fact]
    public void RpgRunState_IsIsolatedAcrossHostsAndSurvivesSceneSwitch()
    {
        var gameplay = GameplayAssembly("TopDownRpg", "TopDownRpg.Gameplay", "TopDownRpg.Gameplay");
        var runStateType = GameplayType(gameplay, "RpgRunState");
        var root = TemplateRoot("TopDownRpg");

        using var hostA = new HostHandle(root);
        hostA.Load(root, "Town.scene", headlessSheets: true);
        using var hostB = new HostHandle(root);
        hostB.Load(root, "Town.scene", headlessSheets: true);

        // Each host's hero wrote its own fresh-run defaults; remember host B's.
        var stateB = CallStatic(runStateType, "For", hostB.Scene);
        var hostBArmorRow = (string)PropObj(stateB, "ArmorRow");
        Assert.NotEqual(string.Empty, hostBArmorRow);

        // Mutate host A's run state through the per-scene view.
        var stateA = CallStatic(runStateType, "For", hostA.Scene);
        SetProp(stateA, "ArmorRow", "IronMail");
        SetProp(stateA, "Kills", 3);
        SetProp(stateA, "Health", 77);
        var addRelic = runStateType.GetMethod("AddOwnedRelic", BindingFlags.Public | BindingFlags.Instance)!;
        addRelic.Invoke(stateA, new object?[] { "SunSigil" });

        // Host B has its own GlobalState store: none of A's values are visible,
        // only B's own gameplay-written defaults.
        Assert.NotEqual("IronMail", (string)PropObj(stateB, "ArmorRow"));
        Assert.Equal(hostBArmorRow, (string)PropObj(stateB, "ArmorRow"));
        Assert.Equal(0, (int)PropObj(stateB, "Kills"));
        Assert.Empty((List<string>)PropObj(stateB, "OwnedRelics"));
        Assert.NotSame(stateA, stateB);

        // Host A keeps its own values and they survive a scene switch.
        hostA.Load(root, "Dungeon.scene", headlessSheets: true);
        var stateA2 = CallStatic(runStateType, "For", hostA.Scene);
        Assert.Equal("IronMail", (string)PropObj(stateA2, "ArmorRow"));
        Assert.Equal(3, (int)PropObj(stateA2, "Kills"));
        Assert.Equal(77, (int)PropObj(stateA2, "Health"));
        Assert.Contains("SunSigil", (List<string>)PropObj(stateA2, "OwnedRelics"));

        // ...while host B still holds its own run, not A's.
        Assert.Equal(hostBArmorRow, (string)PropObj(CallStatic(runStateType, "For", hostB.Scene), "ArmorRow"));
    }

    // ------------------------------------------------------------------
    // RTS: scene-owned match state
    // ------------------------------------------------------------------

    [Fact]
    public void RtsMatchState_IsSceneOwnedAndDoesNotOutliveItsScene()
    {
        var gameplay = GameplayAssembly("Rts", "Rts.Gameplay", "Rts.Gameplay");
        var runtimeType = GameplayType(gameplay, "RtsRuntime");
        var root = TemplateRoot("Rts");

        using var hostA = new HostHandle(root);
        hostA.Load(root, "Skirmish.scene");
        using var hostB = new HostHandle(root);
        hostB.Load(root, "Skirmish.scene");

        var matchA = CallStatic(runtimeType, "Ensure", hostA.Scene);
        var matchB = CallStatic(runtimeType, "Ensure", hostB.Scene);
        Assert.NotSame(matchA, matchB);

        // Mutate host A's match; host B's fresh scene state is untouched.
        SetProp(matchA, "Crystals", 42);
        var phase = Enum.Parse(runtimeType.GetProperty("Phase")!.PropertyType, "Victory");
        SetProp(matchA, "Phase", phase);
        Assert.Equal(150, (int)PropObj(matchB, "Crystals"));
        Assert.Equal("Playing", PropObj(matchB, "Phase")!.ToString());

        // A fresh scene load in host A gets a clean match: scene-owned state
        // does not outlive its scene.
        hostA.Load(root, "Skirmish.scene");
        var matchA2 = CallStatic(runtimeType, "Ensure", hostA.Scene);
        Assert.NotSame(matchA, matchA2);
        Assert.Equal(150, (int)PropObj(matchA2, "Crystals"));
        Assert.Equal("Playing", PropObj(matchA2, "Phase")!.ToString());

        // ...and host B is still independent.
        Assert.Equal(150, (int)PropObj(CallStatic(runtimeType, "Ensure", hostB.Scene), "Crystals"));
    }

    // ------------------------------------------------------------------
    // IsoTactics: per-scene system lookup instead of a static bridge
    // ------------------------------------------------------------------

    [Fact]
    public void IsoTacticsTurnSystem_IsPerSceneAndNotSharedAcrossHosts()
    {
        var gameplay = GameplayAssembly("IsoTactics", "IsoTactics.Gameplay", "IsoTactics.Gameplay");
        var turnType = GameplayType(gameplay, "TurnSystem");
        var root = TemplateRoot("IsoTactics");

        using var hostA = new HostHandle(root);
        hostA.Load(root, "SunderedBridge.scene");
        using var hostB = new HostHandle(root);
        hostB.Load(root, "SunderedBridge.scene");

        var turnA = GetSystem(hostA.Scene, turnType);
        var turnB = GetSystem(hostB.Scene, turnType);
        Assert.NotSame(turnA, turnB);

        // Tuning one host's system does not leak into the other's.
        SetProp(turnA, "MoveSecondsPerCell", 0.02f);
        Assert.Equal(0.11f, (float)PropObj(turnB, "MoveSecondsPerCell"), 4);

        // Reloading the scene resolves a fresh system instance.
        hostA.Load(root, "SunderedBridge.scene");
        var turnA2 = GetSystem(hostA.Scene, turnType);
        Assert.NotSame(turnA, turnA2);
        Assert.Equal(0.11f, (float)PropObj(turnA2, "MoveSecondsPerCell"), 4);
    }

    private static object GetSystem(GameScene scene, Type systemType)
    {
        var systems = typeof(GameScene).GetProperty("Systems")!.GetValue(scene)!;
        var getSystem = systems.GetType().GetMethod("GetSystem", new[] { typeof(Type) })!;
        var system = getSystem.Invoke(systems, new object?[] { systemType });
        Assert.True(system != null, $"{systemType.Name} not registered on the scene's SystemsManager");
        return system!;
    }
}
