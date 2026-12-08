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
/// Guards the Dialogue tool: ToolHost body registration, the <c>dialogue.*</c>
/// commands it dispatches, the declarative node descriptors, and the
/// manifest/README/sample-database contracts.
/// </summary>
public class DialogueBundleTests
{
    private static readonly string[] DialogueCommands =
    {
        "dialogue.list",
        "dialogue.open",
        "dialogue.save",
        "dialogue.validate",
        "dialogue.nodeTypes",
        "dialogue.databases",
        "dialogue.rows",
        "dialogue.rowSchema",
        "dialogue.row.set",
        "dialogue.sampleDatabase",
    };

    [Fact]
    public void ToolHostRegistersTheDialogueEditorBody()
    {
        var host = ReadComponent("ToolHost.jsx");

        Assert.Contains("'dialogue-editor': DialogueEditorTool", host, StringComparison.Ordinal);
        Assert.Contains("import DialogueEditorTool from './DialogueEditorTool.jsx'", host, StringComparison.Ordinal);
    }

    [Fact]
    public void DialogueEditorSourceWiresAllDialogueCommands()
    {
        var source = ReadDialogueEditorSource();

        foreach (var commandId in DialogueCommands)
        {
            Assert.Contains(commandId, source, StringComparison.Ordinal);
        }

        // Saving/row writes are asset/database writes: never MutatesScene.
        Assert.Contains("SELF_SOURCES = new Set(['dialogue.save', 'dialogue.row.set', 'dialogue.sampleDatabase'])",
            source, StringComparison.Ordinal);
        Assert.Contains("function portTypesCompatible(", source, StringComparison.Ordinal);
        Assert.Contains("updateChoiceCount", source, StringComparison.Ordinal);
    }

    [Fact]
    public void DialogueEditorManifestDeclaresCommandsAndReadmeListsThem()
    {
        var manifest = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "dialogue-editor", "tool.json"));
        var readme = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "dialogue-editor", "README.md"));

        foreach (var commandId in DialogueCommands)
        {
            Assert.Contains($"\"{commandId}\"", manifest, StringComparison.Ordinal);
            Assert.Contains($"`{commandId}`", readme, StringComparison.Ordinal);
        }

        Assert.Contains("\"database:read\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"database:write\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"files:read\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"files:write\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"surface\": \"react\"", manifest, StringComparison.Ordinal);
        Assert.Contains("tool.json", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("copy", readme, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DialogueNodeTypesShipAsDeclarativeDescriptors()
    {
        var directory = Path.Combine(RepositoryRoot, "Editor.Backend", "Graphs", "NodeTypes");

        var line = File.ReadAllText(Path.Combine(directory, "dialogue.line.nodetype.yaml"));
        var choice = File.ReadAllText(Path.Combine(directory, "dialogue.choice.nodetype.yaml"));
        var end = File.ReadAllText(Path.Combine(directory, "dialogue.end.nodetype.yaml"));

        Assert.Contains("Id: dialogue.line", line, StringComparison.Ordinal);
        Assert.Contains("Id: dialogue.choice", choice, StringComparison.Ordinal);
        Assert.Contains("choiceCount", choice, StringComparison.Ordinal);
        Assert.Contains("Id: dialogue.end", end, StringComparison.Ordinal);
        Assert.Contains("Type: flow", line, StringComparison.Ordinal);
    }

    [Fact]
    public void SampleDialogueDatabaseShipsWithTheTool()
    {
        var sample = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "dialogue-editor", "sample",
            "DialogueLines.database"));

        Assert.Contains("DataType: DialogueLineDataComponent", sample, StringComparison.Ordinal);
        Assert.Contains("Name: DialogueLines", sample, StringComparison.Ordinal);
        Assert.Contains("DataEntries:", sample, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DialogueSaveStampsChoicePortsAndWritesScalarProperties()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var root = CreateProject(out var scenePath);
        host.EventBus.Publish(new EditorEvent(
            EditorEventTypes.ProjectOpened,
            JsonSerializer.SerializeToElement(ProjectInfo(root, scenePath), new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            }),
            "project.open"));

        var rowId = Guid.NewGuid();
        var payload = new
        {
            name = "Intro",
            databaseName = "DialogueLines",
            nodes = new object[]
            {
                new
                {
                    id = "start",
                    type = "dialogue.line",
                    x = 10,
                    y = 10,
                    properties = new
                    {
                        dataId = rowId.ToString("D"),
                        onEnter = new
                        {
                            targetGameObjectId = Guid.NewGuid().ToString("D"),
                            targetComponentTypeName = "DialogueUI",
                            methodName = "Refresh",
                        },
                    },
                },
                new
                {
                    id = "pick",
                    type = "dialogue.choice",
                    x = 220,
                    y = 10,
                    properties = new { choiceCount = 3, dataId = rowId.ToString("D") },
                },
                new
                {
                    id = "end",
                    type = "dialogue.end",
                    x = 430,
                    y = 10,
                    properties = new { },
                },
            },
            edges = new[]
            {
                new { from = "start.exec", to = "pick.exec" },
                new { from = "pick.out2", to = "end.exec" },
            },
        };

        var result = await host.Dispatcher.DispatchAsync(new CommandRequest(
            "dialogue.save",
            JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            })));

        Assert.True(result.Success, result.Error);
        var relativePath = result.Output.GetProperty("relativePath").GetString();
        Assert.False(string.IsNullOrWhiteSpace(relativePath));

        var fullPath = Path.Combine(root, relativePath!.Replace('/', Path.DirectorySeparatorChar));
        var text = File.ReadAllText(fullPath);
        Assert.Contains("DatabaseName: DialogueLines", text, StringComparison.Ordinal);
        Assert.Contains(rowId.ToString("D"), text, StringComparison.Ordinal);
        Assert.Contains("methodName: Refresh", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ValueKind", text, StringComparison.Ordinal);

        var graph = GraphSerializer.Load(fullPath);
        var choice = graph.FindNode("pick");
        Assert.NotNull(choice);
        Assert.Equal(3, choice!.Outputs.Count(port => port.Id.StartsWith("out", StringComparison.Ordinal)));
        Assert.Equal("flow", choice.FindPort(NodePortDirection.Output, "out2")!.Type);
        Assert.True(choice.Inputs.Any(port => port.Id == "exec" && port.IsFlow));
    }

    private static string SettingsPath()
        => Path.Combine(Path.GetTempPath(), $"t2d-dialogue-tests-{Guid.NewGuid():N}", "settings.json");

    private static string CreateProject(out string scenePath)
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"t2d-dialogue-project-{Guid.NewGuid():N}");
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

    private static string ReadDialogueEditorSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "DialogueEditorTool.jsx"));

    private static string ReadComponent(string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", fileName));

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
}
