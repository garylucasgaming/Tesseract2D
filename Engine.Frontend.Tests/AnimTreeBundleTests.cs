using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Frontend.Host;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Behavioral tests for the animation tree asset backend: the
/// <c>animtree.*</c> commands it dispatches, save/open round trips (animations
/// are their own list; states bind them by id), legacy trees without an
/// Animations list opening through synthesized implicit clips, and the
/// validation rejections (unknown sheets, unknown/missing bindings, duplicate
/// animation ids, dangling transitions, missing entry state).
/// </summary>
public class AnimTreeBundleTests
{
    [Fact]
    public async Task SaveAndOpenRoundTripKeepsAnimationsStatesTransitionsAndEntry()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(ProjectOpened(root, scenePath));

        WriteSheet(root, "player/idle");
        WriteSheet(root, "player/attack");

        var result = await Dispatch(host, "animtree.save", new
        {
            name = "Player",
            entryStateId = "idle",
            anyStateX = 30f,
            anyStateY = 40f,
            animations = new object[]
            {
                new
                {
                    id = "anim-idle",
                    sheetPath = "player/idle",
                    frames = new[] { 0, 1 },
                    loop = true,
                    x = -260f,
                    y = 20f,
                },
                new
                {
                    id = "anim-attack",
                    sheetPath = "player/attack",
                    fps = 24f,
                    speed = 1.5f,
                    exposeCellPorts = true,
                    cellEvents = new object[]
                    {
                        new
                        {
                            cellIndex = 3,
                            targetGameObjectId = Guid.Empty.ToString("D"),
                            targetComponentTypeName = "Hitbox",
                            methodName = "Enable",
                        },
                    },
                    x = -260f,
                    y = 220f,
                },
            },
            states = new object[]
            {
                new
                {
                    id = "idle",
                    displayName = "Idle",
                    animationId = "anim-idle",
                    x = 10f,
                    y = 20f,
                },
                new
                {
                    id = "attack",
                    displayName = "Attack",
                    animationId = "anim-attack",
                    fps = 12f,
                    x = 220f,
                    y = 20f,
                },
            },
            transitions = new object[]
            {
                new
                {
                    fromStateId = "idle",
                    toStateId = "attack",
                    trigger = "Attack",
                    exitTimeFraction = 0.75f,
                    priority = 2,
                    conditions = new object[]
                    {
                        new
                        {
                            componentType = "AnimationComponent",
                            propertyName = "Fps",
                            @operator = ">",
                            value = "0",
                        },
                    },
                },
            },
        });

        Assert.True(result.Success, result.Error);
        var relativePath = result.Output.GetProperty("relativePath").GetString();
        Assert.False(string.IsNullOrWhiteSpace(relativePath));

        var fullPath = Path.Combine(root, relativePath!.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(fullPath));
        Assert.EndsWith(".animtree", fullPath, StringComparison.OrdinalIgnoreCase);

        // The saved file is the new shape: states carry no inline clip payload.
        var savedText = File.ReadAllText(fullPath);
        Assert.Contains("Animations:", savedText, StringComparison.Ordinal);
        Assert.Contains("AnimationId: anim-idle", savedText, StringComparison.Ordinal);

        var open = await Dispatch(host, "animtree.open", new { path = relativePath });
        Assert.True(open.Success, open.Error);
        Assert.Empty(IssuesOf(open));

        var tree = open.Output.GetProperty("tree");
        Assert.Equal("Player", tree.GetProperty("name").GetString());
        Assert.Equal("idle", tree.GetProperty("entryStateId").GetString());
        Assert.Equal(30f, tree.GetProperty("anyStateX").GetSingle());
        Assert.Equal(40f, tree.GetProperty("anyStateY").GetSingle());

        var animations = tree.GetProperty("animations");
        Assert.Equal(2, animations.GetArrayLength());
        Assert.Equal("anim-idle", animations[0].GetProperty("id").GetString());
        Assert.Equal("player/idle", animations[0].GetProperty("sheetPath").GetString());
        Assert.Equal(2, animations[0].GetProperty("frames").GetArrayLength());
        Assert.Equal(JsonValueKind.True, animations[0].GetProperty("loop").ValueKind);
        Assert.Equal(24f, animations[1].GetProperty("fps").GetSingle());
        Assert.True(animations[1].GetProperty("exposeCellPorts").GetBoolean());
        Assert.Equal("Hitbox", animations[1].GetProperty("cellEvents")[0].GetProperty("targetComponentTypeName").GetString());
        // The animation node exposes its descriptor ports plus the
        // event-bearing cell port.
        Assert.Contains(animations[1].GetProperty("outputPorts").EnumerateArray(),
            port => port.GetProperty("id").GetString() == "cell3");
        Assert.Contains(animations[0].GetProperty("outputPorts").EnumerateArray(),
            port => port.GetProperty("id").GetString() == "out");

        var states = tree.GetProperty("states");
        Assert.Equal(2, states.GetArrayLength());
        Assert.Equal("idle", states[0].GetProperty("id").GetString());
        Assert.Equal("anim-idle", states[0].GetProperty("animationId").GetString());
        Assert.Equal(12f, states[1].GetProperty("fps").GetSingle()); // per-state override
        Assert.Equal("anim-attack", states[1].GetProperty("animationId").GetString());
        // The state node keeps its descriptor ports; the clip payload left it.
        Assert.Contains(states[0].GetProperty("inputPorts").EnumerateArray(),
            port => port.GetProperty("id").GetString() == "in");

        var transitions = tree.GetProperty("transitions");
        Assert.Equal(1, transitions.GetArrayLength());
        Assert.Equal("Attack", transitions[0].GetProperty("trigger").GetString());
        Assert.Equal("AnimationComponent", transitions[0].GetProperty("conditions")[0].GetProperty("componentType").GetString());

        // The descriptors ship as declarative YAML next to the graph samples.
        var descriptor = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Graphs", "NodeTypes", "anim.state.nodetype.yaml"));
        Assert.Contains("Id: anim.state", descriptor, StringComparison.Ordinal);
        Assert.Contains("Type: flow", descriptor, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Graphs", "NodeTypes", "anim.animation.nodetype.yaml")));
        Assert.True(File.Exists(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Graphs", "NodeTypes", "anim.entry.nodetype.yaml")));
        Assert.True(File.Exists(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Graphs", "NodeTypes", "anim.any.nodetype.yaml")));
    }

    [Fact]
    public async Task LegacyDocumentWithoutAnimationsOpensThroughImplicitClips()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(ProjectOpened(root, scenePath));

        WriteSheet(root, "player/idle");
        var legacyPath = WriteLegacyTree(root);

        var open = await Dispatch(host, "animtree.open", new { path = legacyPath });
        Assert.True(open.Success, open.Error);
        var tree = open.Output.GetProperty("tree");

        // The legacy state's inline payload resolved into one implicit
        // animation with a stable derived id; the state carries the binding.
        var animations = tree.GetProperty("animations");
        Assert.Equal(1, animations.GetArrayLength());
        Assert.Equal("anim-idle", animations[0].GetProperty("id").GetString());
        Assert.Equal("player/idle", animations[0].GetProperty("sheetPath").GetString());
        // Playback values stay on the state as overrides; the implicit clip
        // carries none of its own.
        Assert.Equal(JsonValueKind.Null, animations[0].GetProperty("fps").ValueKind);
        var states = tree.GetProperty("states");
        Assert.Equal("anim-idle", states[0].GetProperty("animationId").GetString());
        Assert.Equal(12f, states[0].GetProperty("fps").GetSingle());

        // Saving the opened document through the tool migrates it: the new
        // file has the Animations list and the state references the clip.
        var saved = await Dispatch(host, "animtree.save", new
        {
            name = tree.GetProperty("name").GetString(),
            entryStateId = tree.GetProperty("entryStateId").GetString(),
            animations = new object[]
            {
                new
                {
                    id = "anim-idle",
                    sheetPath = "player/idle",
                    fps = 12f,
                    x = -240f,
                    y = 20f,
                },
            },
            states = new object[]
            {
                new { id = "idle", displayName = "Idle", animationId = "anim-idle", x = 10f, y = 20f },
            },
            transitions = Array.Empty<object>(),
        });
        Assert.True(saved.Success, saved.Error);
        var migratedPath = saved.Output.GetProperty("relativePath").GetString()!;
        var migratedText = File.ReadAllText(Path.Combine(root, migratedPath.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Contains("Animations:", migratedText, StringComparison.Ordinal);
        Assert.Contains("AnimationId: anim-idle", migratedText, StringComparison.Ordinal);

        var reopened = await Dispatch(host, "animtree.open", new { path = migratedPath });
        Assert.True(reopened.Success, reopened.Error);
        Assert.Equal(1, reopened.Output.GetProperty("tree").GetProperty("animations").GetArrayLength());
    }

    [Fact]
    public async Task ValidateRejectsUnknownSheetKeys()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(ProjectOpened(root, scenePath));

        WriteSheet(root, "player/idle");
        var path = await SaveTree(host, entryStateId: "idle", sheetPath: "player/missing-sheet");

        var validate = await Dispatch(host, "animtree.validate", new { path });
        Assert.True(validate.Success, validate.Error);

        var issue = Assert.Single(IssuesOf(validate), issue => issue.GetProperty("code").GetString() == "unknownSheet");
        Assert.Equal("error", issue.GetProperty("severity").GetString());
        Assert.Equal("anim-idle", issue.GetProperty("stateId").GetString());
    }

    [Fact]
    public async Task ValidateWarnsWhenAnAnimationHasNoSheet()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(ProjectOpened(root, scenePath));

        var path = await SaveTree(host, entryStateId: "idle", sheetPath: "");

        var validate = await Dispatch(host, "animtree.validate", new { path });
        Assert.True(validate.Success, validate.Error);

        var issue = Assert.Single(IssuesOf(validate), issue => issue.GetProperty("code").GetString() == "missingSheet");
        Assert.Equal("warning", issue.GetProperty("severity").GetString());
        Assert.Equal("anim-idle", issue.GetProperty("stateId").GetString());
    }

    [Fact]
    public async Task ValidateWarnsWhenAStateHasNoBinding()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(ProjectOpened(root, scenePath));

        WriteSheet(root, "player/idle");
        var result = await Dispatch(host, "animtree.save", new
        {
            name = "Tree",
            entryStateId = "idle",
            animations = new object[] { new { id = "anim-idle", sheetPath = "player/idle", x = 0f, y = 0f } },
            states = new object[]
            {
                new { id = "idle", displayName = "Idle", animationId = "anim-idle", x = 0f, y = 0f },
                new { id = "loose", displayName = "Loose", x = 200f, y = 0f },
            },
            transitions = Array.Empty<object>(),
        });
        Assert.True(result.Success, result.Error);
        var path = result.Output.GetProperty("relativePath").GetString()!;

        var validate = await Dispatch(host, "animtree.validate", new { path });
        Assert.True(validate.Success, validate.Error);

        var issue = Assert.Single(IssuesOf(validate), issue => issue.GetProperty("code").GetString() == "missingAnimation");
        Assert.Equal("warning", issue.GetProperty("severity").GetString());
        Assert.Equal("loose", issue.GetProperty("stateId").GetString());
    }

    [Fact]
    public async Task ValidateRejectsUnknownAnimationBindings()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(ProjectOpened(root, scenePath));

        WriteSheet(root, "player/idle");
        var result = await Dispatch(host, "animtree.save", new
        {
            name = "Tree",
            entryStateId = "idle",
            animations = new object[] { new { id = "anim-idle", sheetPath = "player/idle", x = 0f, y = 0f } },
            states = new object[]
            {
                new { id = "idle", displayName = "Idle", animationId = "anim-ghost", x = 0f, y = 0f },
            },
            transitions = Array.Empty<object>(),
        });
        Assert.True(result.Success, result.Error);
        var path = result.Output.GetProperty("relativePath").GetString()!;

        var validate = await Dispatch(host, "animtree.validate", new { path });
        Assert.True(validate.Success, validate.Error);

        var issue = Assert.Single(IssuesOf(validate), issue => issue.GetProperty("code").GetString() == "unknownAnimation");
        Assert.Equal("error", issue.GetProperty("severity").GetString());
        Assert.Equal("idle", issue.GetProperty("stateId").GetString());
    }

    [Fact]
    public async Task ValidateRejectsDuplicateAnimationIds()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(ProjectOpened(root, scenePath));

        WriteSheet(root, "player/idle");
        var result = await Dispatch(host, "animtree.save", new
        {
            name = "Tree",
            entryStateId = "idle",
            animations = new object[]
            {
                new { id = "anim-idle", sheetPath = "player/idle", x = 0f, y = 0f },
                new { id = "anim-idle", sheetPath = "player/idle", x = 0f, y = 200f },
            },
            states = new object[]
            {
                new { id = "idle", displayName = "Idle", animationId = "anim-idle", x = 0f, y = 0f },
            },
            transitions = Array.Empty<object>(),
        });
        Assert.True(result.Success, result.Error);
        var path = result.Output.GetProperty("relativePath").GetString()!;

        var validate = await Dispatch(host, "animtree.validate", new { path });
        Assert.True(validate.Success, validate.Error);

        var issue = Assert.Single(IssuesOf(validate), issue => issue.GetProperty("code").GetString() == "duplicateAnimationId");
        Assert.Equal("error", issue.GetProperty("severity").GetString());
    }

    [Fact]
    public async Task ValidateRejectsDanglingTransitions()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(ProjectOpened(root, scenePath));

        WriteSheet(root, "player/idle");
        var path = await SaveTree(host, entryStateId: "idle", sheetPath: "player/idle", toStateId: "ghost");

        var validate = await Dispatch(host, "animtree.validate", new { path });
        Assert.True(validate.Success, validate.Error);

        var issue = Assert.Single(IssuesOf(validate), issue => issue.GetProperty("code").GetString() == "danglingTransition");
        Assert.Equal("error", issue.GetProperty("severity").GetString());
    }

    [Fact]
    public async Task ValidateRejectsMissingEntryState()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(ProjectOpened(root, scenePath));

        WriteSheet(root, "player/idle");
        var path = await SaveTree(host, entryStateId: "ghost", sheetPath: "player/idle");

        var validate = await Dispatch(host, "animtree.validate", new { path });
        Assert.True(validate.Success, validate.Error);

        var issue = Assert.Single(IssuesOf(validate), issue => issue.GetProperty("code").GetString() == "missingEntryState");
        Assert.Equal("error", issue.GetProperty("severity").GetString());
    }

    [Fact]
    public async Task SaveRoundTripKeepsTimerTransitionsAndAnyStateEdges()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(ProjectOpened(root, scenePath));

        WriteSheet(root, "player/idle");
        WriteSheet(root, "player/attack");

        var result = await Dispatch(host, "animtree.save", new
        {
            name = "Timers",
            entryStateId = "idle",
            animations = new object[]
            {
                new { id = "anim-idle", sheetPath = "player/idle", x = 0f, y = -200f },
                new { id = "anim-attack", sheetPath = "player/attack", x = 0f, y = 200f },
            },
            states = new object[]
            {
                new { id = "idle", displayName = "Idle", animationId = "anim-idle", x = 0f, y = 0f },
                new { id = "attack", displayName = "Attack", animationId = "anim-attack", x = 200f, y = 0f },
            },
            transitions = new object[]
            {
                // Timer transition (Slice D).
                new { fromStateId = "idle", toStateId = "attack", timerSeconds = 0.5f },
                // Any-state edge (Slice D): empty from-state.
                new { fromStateId = "", toStateId = "idle", exitTimeFraction = 0f },
            },
        });
        Assert.True(result.Success, result.Error);
        var relativePath = result.Output.GetProperty("relativePath").GetString()!;

        var open = await Dispatch(host, "animtree.open", new { path = relativePath });
        Assert.True(open.Success, open.Error);
        var tree = open.Output.GetProperty("tree");
        var transitions = tree.GetProperty("transitions");
        Assert.Equal(2, transitions.GetArrayLength());
        Assert.Equal(0.5f, transitions[0].GetProperty("timerSeconds").GetSingle());
        Assert.Equal(string.Empty, transitions[1].GetProperty("fromStateId").GetString());
        // No Any State position sent: the fields stay null so the editor keeps
        // its computed anchor for this tree.
        Assert.Equal(JsonValueKind.Null, tree.GetProperty("anyStateX").ValueKind);
        Assert.Equal(JsonValueKind.Null, tree.GetProperty("anyStateY").ValueKind);

        // The any-state edge is not dangling; unknown condition targets surface
        // as warnings so the runtime's evaluate-false contract stays visible.
        var validate = await Dispatch(host, "animtree.validate", new { path = relativePath });
        Assert.True(validate.Success, validate.Error);
        Assert.DoesNotContain(IssuesOf(validate), issue => issue.GetProperty("code").GetString() == "danglingTransition");

        var warnSave = await Dispatch(host, "animtree.save", new
        {
            name = "Warn",
            entryStateId = "idle",
            animations = new object[] { new { id = "anim-idle", sheetPath = "player/idle", x = 0f, y = -200f } },
            states = new object[] { new { id = "idle", displayName = "Idle", animationId = "anim-idle", x = 0f, y = 0f } },
            transitions = new object[]
            {
                new
                {
                    fromStateId = "idle",
                    toStateId = "idle",
                    conditions = new object[]
                    {
                        new { componentType = "NoSuchComponent", propertyName = "X", @operator = "IsTrue", value = "" },
                    },
                },
            },
        });
        Assert.True(warnSave.Success, warnSave.Error);
        var warnValidate = await Dispatch(host, "animtree.validate", new
        {
            path = warnSave.Output.GetProperty("relativePath").GetString(),
        });
        Assert.True(warnValidate.Success, warnValidate.Error);
        Assert.Contains(IssuesOf(warnValidate),
            issue => issue.GetProperty("code").GetString() == "unknownConditionType" &&
                     issue.GetProperty("severity").GetString() == "warning");
    }

    private static async Task<string> SaveTree(
        EditorBackendHost host,
        string entryStateId,
        string sheetPath,
        string? toStateId = null)
    {
        var result = await Dispatch(host, "animtree.save", new
        {
            name = "Tree",
            entryStateId,
            animations = new object[]
            {
                new { id = "anim-idle", sheetPath, x = 0f, y = -200f },
            },
            states = new object[]
            {
                new { id = "idle", displayName = "Idle", animationId = "anim-idle", x = 0f, y = 0f },
            },
            transitions = toStateId is null
                ? Array.Empty<object>()
                : new object[] { new { fromStateId = "idle", toStateId } },
        });

        Assert.True(result.Success, result.Error);
        var relativePath = result.Output.GetProperty("relativePath").GetString()!;

        var validate = await Dispatch(host, "animtree.validate", new { path = relativePath });
        Assert.True(validate.Success, validate.Error);
        return relativePath;
    }

    /// <summary>Writes a pre-split .animtree (inline sheet payload on the state, no Animations list).</summary>
    private static string WriteLegacyTree(string rootPath)
    {
        var fullPath = Path.Combine(rootPath, "Content", "Assets", "AnimTrees", "legacy.animtree");
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath,
            "Version: 1\n" +
            "Name: Legacy\n" +
            "EntryStateId: idle\n" +
            "States:\n" +
            "- Id: idle\n" +
            "  DisplayName: Idle\n" +
            "  SheetPath: player/idle\n" +
            "  Frames: []\n" +
            "  Fps: 12\n" +
            "  Loop: \n" +
            "  Speed: \n" +
            "  CellEvents: []\n" +
            "  X: 10\n" +
            "  Y: 20\n" +
            "  ExposeCellPorts: false\n" +
            "Transitions: []\n");
        return "Content/Assets/AnimTrees/legacy.animtree";
    }

    private static IEnumerable<JsonElement> IssuesOf(CommandResult result)
        => result.Output.GetProperty("issues").EnumerateArray().ToList();

    private static async Task<CommandResult> Dispatch(EditorBackendHost host, string commandId, object payload)
    {
        string? failureMessage = null;
        host.EventBus.Subscribe(editorEvent =>
        {
            if (editorEvent.Type == EditorEventTypes.CommandFailed &&
                editorEvent.Payload.ValueKind == JsonValueKind.Object &&
                editorEvent.Payload.TryGetProperty("message", out var messageProperty))
            {
                failureMessage = messageProperty.GetString();
            }
        });

        var result = await host.Dispatcher.DispatchAsync(new CommandRequest(
            commandId,
            JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            })));

        Assert.True(result.Success, $"{result.Error}: {failureMessage ?? "(no message captured)"}");
        return result;
    }

    private static EditorEvent ProjectOpened(string rootPath, string scenePath)
        => new(
            EditorEventTypes.ProjectOpened,
            JsonSerializer.SerializeToElement(ProjectInfo(rootPath, scenePath), new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            }),
            "project.open");

    private static void WriteSheet(string rootPath, string key)
    {
        var fullPath = Path.Combine(
            rootPath,
            "Content",
            "Assets",
            "Spritesheets",
            key.Replace('/', Path.DirectorySeparatorChar) + ".sprsheet");
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, "Version: 1\nName: " + Path.GetFileName(key) + "\nTexturePath: textures/" + Path.GetFileName(key) + "\nCellWidth: 32\nCellHeight: 32\n");
    }

    private static string SettingsPath()
        => Path.Combine(Path.GetTempPath(), $"t2d-animtree-tests-{Guid.NewGuid():N}", "settings.json");

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            return root!.FullName;
        }
    }

    private static string CreateProject(out string scenePath)
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"t2d-animtree-project-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootPath);
        scenePath = "Content/Assets/Scenes/Level1.scene";

        var context = new EngineContext
        {
            CurrentProjectRoot = rootPath,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Level1" };
        scene.Spawn("Level1Root", 0f, 0f);
        var fullPath = Path.Combine(rootPath, scenePath.Replace('/', Path.DirectorySeparatorChar));
        SceneSerializer.SaveScene(scene, fullPath);
        return rootPath;
    }

    private static ProjectInfoDto ProjectInfo(string rootPath, string scenePath)
        => new(
            rootPath,
            "Demo",
            "1.0.0",
            "1",
            scenePath,
            new[] { scenePath },
            new[] { "Desktop" });
}
