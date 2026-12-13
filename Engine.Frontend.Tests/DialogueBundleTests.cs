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
        Assert.Contains("lineChoiceOutputs", source, StringComparison.Ordinal);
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
        var end = File.ReadAllText(Path.Combine(directory, "dialogue.end.nodetype.yaml"));

        Assert.Contains("Id: dialogue.line", line, StringComparison.Ordinal);
        Assert.Contains("Id: dialogue.end", end, StringComparison.Ordinal);
        Assert.Contains("Type: flow", line, StringComparison.Ordinal);
        // Choices moved onto the line's row: the separate choice node is gone
        // from the palette and its descriptor ships no more.
        Assert.False(File.Exists(Path.Combine(directory, "dialogue.choice.nodetype.yaml")),
            "dialogue.choice.nodetype.yaml should be removed; choices live on the line row now.");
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
    public async Task DialogueSaveStampsRowChoicesAsLinePortsAndWritesScalarProperties()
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

        // The per-choice ports derive from the bound row's Choices list, so the
        // sample database is created and a row's choices are authored first.
        await Dispatch(host, "dialogue.sampleDatabase", new { });
        var rowId = "1a2b3c4d-5e6f-4071-8293-a4b5c6d7e8f9";
        var setRow = await Dispatch(host, "dialogue.row.set", new
        {
            databaseName = "DialogueLines",
            assetId = rowId,
            fieldName = "Choices",
            rawValue = "Yes, No",
        });
        Assert.True(setRow.Success, setRow.Error);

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
                        dataId = rowId,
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
                    id = "end",
                    type = "dialogue.end",
                    x = 430,
                    y = 10,
                    properties = new { },
                },
            },
            edges = new[]
            {
                new { from = "start.choice1", to = "end.exec" },
            },
        };

        var result = await Dispatch(host, "dialogue.save", payload);
        Assert.True(result.Success, result.Error);

        var relativePath = result.Output.GetProperty("relativePath").GetString();
        Assert.False(string.IsNullOrWhiteSpace(relativePath));

        var fullPath = Path.Combine(root, relativePath!.Replace('/', Path.DirectorySeparatorChar));
        var text = File.ReadAllText(fullPath);
        Assert.Contains("DatabaseName: DialogueLines", text, StringComparison.Ordinal);
        Assert.Contains(rowId, text, StringComparison.Ordinal);
        Assert.Contains("methodName: Refresh", text, StringComparison.Ordinal);
        Assert.Contains("start.choice1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ValueKind", text, StringComparison.Ordinal);

        var graph = GraphSerializer.Load(fullPath);
        var line = graph.FindNode("start");
        Assert.NotNull(line);
        var choice0 = line!.FindPort(NodePortDirection.Output, "choice0");
        var choice1 = line.FindPort(NodePortDirection.Output, "choice1");
        Assert.NotNull(choice0);
        Assert.NotNull(choice1);
        Assert.Equal("Yes", choice0!.Name);
        Assert.Equal("No", choice1!.Name);
        Assert.Equal("flow", choice1.Type);
        Assert.True(line.Inputs.Any(port => port.Id == "exec" && port.IsFlow));
        Assert.True(line.Outputs.Any(port => port.Id == "row" && !port.IsFlow));
    }

    [Fact]
    public async Task DialogueOpenMigratesLegacyChoiceNodesIntoRowChoices()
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

        await Dispatch(host, "dialogue.sampleDatabase", new { });

        // A pre-migration graph: line → dialogue.choice (2 branches) → ends.
        // Legacy choice nodes stored no per-branch text, so the migration
        // appends blank choices and rewires each out{i} edge by index.
        var legacyPath = Path.Combine(root, "Content", "Assets", "Graphs", "Legacy.graph");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        var rowId = "1a2b3c4d-5e6f-4071-8293-a4b5c6d7e8f9";
        await File.WriteAllTextAsync(legacyPath, $$"""
            Version: 1
            Name: Legacy
            DatabaseName: DialogueLines
            Nodes:
            - Id: start
              Type: dialogue.line
              X: 10
              Y: 10
              Inputs:
              - Id: exec
                Name: Exec
                Type: flow
              Outputs:
              - Id: exec
                Name: Exec
                Type: flow
              - Id: row
                Name: Row
                Type: data:string
              Properties:
                dataId: {{rowId}}
            - Id: pick
              Type: dialogue.choice
              X: 220
              Y: 10
              Inputs:
              - Id: exec
                Name: Exec
                Type: flow
              Outputs:
              - Id: out0
                Name: Choice 1
                Type: flow
              - Id: out1
                Name: Choice 2
                Type: flow
              Properties:
                choiceCount: 2
                dataId: {{rowId}}
            - Id: left
              Type: dialogue.end
              X: 430
              Y: 0
              Inputs:
              - Id: exec
                Name: Exec
                Type: flow
              Outputs: []
              Properties: {}
            - Id: right
              Type: dialogue.end
              X: 430
              Y: 120
              Inputs:
              - Id: exec
                Name: Exec
                Type: flow
              Outputs: []
              Properties: {}
            Edges:
            - From: start.exec
              To: pick.exec
            - From: pick.out0
              To: left.exec
            - From: pick.out1
              To: right.exec
            """);

        var firstOpen = await Dispatch(host, "dialogue.open", new { path = "Content/Assets/Graphs/Legacy.graph" });
        Assert.True(firstOpen.Success, firstOpen.Error);

        var graph = GraphSerializer.Load(legacyPath);
        Assert.DoesNotContain(graph.Nodes, node => string.Equals(node.TypeId, "dialogue.choice", StringComparison.OrdinalIgnoreCase));
        var line = graph.FindNode("start");
        Assert.NotNull(line);
        Assert.NotNull(line!.FindPort(NodePortDirection.Output, "choice0"));
        Assert.NotNull(line.FindPort(NodePortDirection.Output, "choice1"));
        Assert.Contains(graph.Edges, edge => edge.FromNode == "start" && edge.FromPort == "choice0" && edge.ToNode == "left");
        Assert.Contains(graph.Edges, edge => edge.FromNode == "start" && edge.FromPort == "choice1" && edge.ToNode == "right");
        // The conversion is reported, including the dropped prompt-row property.
        Assert.Contains("choiceMigration", firstOpen.Output.GetRawText(), StringComparison.Ordinal);

        // The migrated choices landed on the bound row.
        var rowSchema = await Dispatch(host, "dialogue.rowSchema", new
        {
            databaseName = "DialogueLines",
            assetId = rowId,
        });
        Assert.True(rowSchema.Success, rowSchema.Error);
        Assert.Contains("\"Choices\"", rowSchema.Output.GetRawText(), StringComparison.Ordinal);

        // Idempotent: the second open re-runs the migration against the
        // already-migrated files — the graph and database bytes are unchanged
        // and no new migration warnings appear.
        var graphBefore = await File.ReadAllTextAsync(legacyPath);
        var databaseBefore = await File.ReadAllTextAsync(
            Path.Combine(root, "Content", "Assets", "Databases", "DialogueLines.database"));
        var secondOpen = await Dispatch(host, "dialogue.open", new { path = "Content/Assets/Graphs/Legacy.graph" });
        Assert.True(secondOpen.Success, secondOpen.Error);
        Assert.DoesNotContain("choiceMigration", secondOpen.Output.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(graphBefore, await File.ReadAllTextAsync(legacyPath));
        Assert.Equal(databaseBefore, await File.ReadAllTextAsync(
            Path.Combine(root, "Content", "Assets", "Databases", "DialogueLines.database")));
    }

    private static async Task<CommandResult> Dispatch(EditorBackendHost host, string commandId, object payload)
    {
        var result = await host.Dispatcher.DispatchAsync(new CommandRequest(
            commandId,
            JsonSerializer.SerializeToElement(payload, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            })));
        return result;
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
