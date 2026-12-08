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
/// <c>animtree.*</c> commands it dispatches, save/open round trips, and the
/// validation rejections (unknown sheet keys, dangling transitions, missing
/// entry state).
/// </summary>
public class AnimTreeBundleTests
{
    [Fact]
    public async Task SaveAndOpenRoundTripKeepsStatesTransitionsAndEntry()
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
            states = new object[]
            {
                new
                {
                    id = "idle",
                    displayName = "Idle",
                    sheetPath = "player/idle",
                    frames = new[] { 0, 1 },
                    loop = true,
                    x = 10f,
                    y = 20f,
                },
                new
                {
                    id = "attack",
                    displayName = "Attack",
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

        var open = await Dispatch(host, "animtree.open", new { path = relativePath });
        Assert.True(open.Success, open.Error);
        Assert.Empty(IssuesOf(open));

        var tree = open.Output.GetProperty("tree");
        Assert.Equal("Player", tree.GetProperty("name").GetString());
        Assert.Equal("idle", tree.GetProperty("entryStateId").GetString());

        var states = tree.GetProperty("states");
        Assert.Equal(2, states.GetArrayLength());
        Assert.Equal("idle", states[0].GetProperty("id").GetString());
        Assert.Equal("player/idle", states[0].GetProperty("sheetPath").GetString());
        Assert.Equal(2, states[0].GetProperty("frames").GetArrayLength());
        Assert.Equal(JsonValueKind.True, states[0].GetProperty("loop").ValueKind);
        Assert.Equal(24f, states[1].GetProperty("fps").GetSingle());
        Assert.True(states[1].GetProperty("exposeCellPorts").GetBoolean());
        Assert.Equal("Hitbox", states[1].GetProperty("cellEvents")[0].GetProperty("targetComponentTypeName").GetString());
        // The state node exposes its descriptor ports plus the event-bearing cell port.
        Assert.Contains(states[1].GetProperty("outputPorts").EnumerateArray(),
            port => port.GetProperty("id").GetString() == "cell3");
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
            RepositoryRoot, "Editor.Backend", "Graphs", "NodeTypes", "anim.entry.nodetype.yaml")));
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
        Assert.Equal("idle", issue.GetProperty("stateId").GetString());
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
            states = new object[]
            {
                new { id = "idle", displayName = "Idle", sheetPath = "player/idle", x = 0f, y = 0f },
                new { id = "attack", displayName = "Attack", sheetPath = "player/attack", x = 200f, y = 0f },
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
        var transitions = open.Output.GetProperty("tree").GetProperty("transitions");
        Assert.Equal(2, transitions.GetArrayLength());
        Assert.Equal(0.5f, transitions[0].GetProperty("timerSeconds").GetSingle());
        Assert.Equal(string.Empty, transitions[1].GetProperty("fromStateId").GetString());

        // The any-state edge is not dangling; unknown condition targets surface
        // as warnings so the runtime's evaluate-false contract stays visible.
        var validate = await Dispatch(host, "animtree.validate", new { path = relativePath });
        Assert.True(validate.Success, validate.Error);
        Assert.DoesNotContain(IssuesOf(validate), issue => issue.GetProperty("code").GetString() == "danglingTransition");

        var warnSave = await Dispatch(host, "animtree.save", new
        {
            name = "Warn",
            entryStateId = "idle",
            states = new object[] { new { id = "idle", displayName = "Idle", sheetPath = "player/idle", x = 0f, y = 0f } },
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
            states = new object[]
            {
                new { id = "idle", displayName = "Idle", sheetPath, x = 0f, y = 0f },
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
