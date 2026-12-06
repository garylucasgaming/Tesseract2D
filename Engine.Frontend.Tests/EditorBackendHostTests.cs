using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Engine.Frontend.Host;
using Xunit;

namespace Engine.Frontend.Tests;

[Collection("Backend bridge and host")]
public class EditorBackendHostTests : IDisposable
{
    private static readonly JsonSerializerOptions PayloadOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _root;

    public EditorBackendHostTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-frontend-host-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task HostRegistersEveryRequiredCommand()
    {
        using var host = new EditorBackendHost(SettingsPath);

        var expected = new[]
        {
            "build.reveal",
            "build.run",
            "build.targets.list",
            "command.describe",
            "component.add",
            "component.remove",
            "component.types.list",
            "database.create",
            "database.describe",
            "database.list",
            "database.row.add",
            "database.row.remove",
            "database.row.set",
            "database.save",
            "files.createFile",
            "files.createFolder",
            "files.createScript",
            "files.import",
            "files.preview",
            "files.delete",
            "lifecycle.list",
            "lifecycle.addManager",
            "lifecycle.removeManager",
            "lifecycle.addSystem",
            "lifecycle.removeSystem",
            "scripts.reloadTypes",
            "assets.navigate",
            "assets.pendingNavigate",
            "project.openCode",
            "files.list",
            "files.open",
            "files.rename",
            "files.reveal",
            "log.replay",
            "map.list",
            "map.paint.mode.set",
            "map.select",
            "map.tile.custom-value.set",
            "map.tile.paint",
            "map.tile.select",
            "map.tile.size",
            "map.tile.type.set",
            "map.tile.value.set",
            "property.describe",
            "property.get",
            "property.set",
            "project.create",
            "project.delete",
            "project.open",
            "project.recent",
            "project.rendering.get",
            "project.rendering.set",
            "project.save",
            "assets.keys",
            "audio.preview",
            "audio.stopPreview",
            "curve.get",
            "curve.list",
            "curve.save",
            "timeline.get",
            "timeline.list",
            "timeline.save",
            "prefab.create",
            "prefab.instantiate",
            "prefab.list",
            "scene.save",
            "spritesheet.get",
            "spritesheet.keys",
            "spritesheet.list",
            "spritesheet.previewTexture",
            "spritesheet.save",
            "spritesheet.textures",
            "hierarchy.refresh",
            "input.action.set",
            "input.actions.list",
            "input.actions.save",
            "entity.add",
            "entity.delete",
            "entity.icon.get",
            "entity.icon.set",
            "entity.reorder",
            "entity.reparent",
            "entity.rename",
            "scene.activate",
            "scene.list",
            "selection.set",
            "settings.load",
            "settings.save",
            "theme.preview.clear",
            "theme.preview.set",
            "simulation.pause",
            "simulation.play",
            "simulation.stop",
            "tools.close",
            "tools.list",
            "tools.open",
            "tools.reload",
            "transform.scale",
            "transform.size",
            "transform.translate",
            "viewport.mode.set",
            "log.client.append",
        };

        Assert.Equal(102, host.RegisteredCommandIds.Count);
        Assert.Equal(expected.OrderBy(id => id, StringComparer.Ordinal), host.RegisteredCommandIds.OrderBy(id => id, StringComparer.Ordinal));

        var descriptions = await host.Catalog.DescribeAsync();
        Assert.Contains(descriptions, description => description.Id == "log.replay" && !description.Undoable && !description.MutatesScene);
        Assert.Contains(descriptions, description => description.Id == "property.describe" &&
            !description.Undoable && !description.MutatesScene &&
            description.Permissions.Contains("property:read"));
        Assert.Contains(descriptions, description => description.Id == "property.set" &&
            !description.Undoable && description.MutatesScene &&
            description.EmittedEvents.Contains(EditorEventTypes.PropertyChanged));
        Assert.Contains(descriptions, description => description.Id == "simulation.play" &&
            !description.Undoable && !description.MutatesScene &&
            description.EmittedEvents.Contains(EditorEventTypes.SimulationStateChanged));
        Assert.Contains(descriptions, description => description.Id == "theme.preview.set" &&
            !description.Undoable && !description.MutatesScene &&
            description.Permissions.Contains("settings:read") &&
            description.EmittedEvents.Contains("ThemePreviewChanged"));
        Assert.Contains(descriptions, description => description.Id == "theme.preview.clear" &&
            !description.Undoable && !description.MutatesScene &&
            description.Permissions.Contains("settings:read") &&
            description.EmittedEvents.Contains("ThemePreviewChanged"));

        Assert.Contains(descriptions, description => description.Id == "viewport.mode.set" &&
            !description.Undoable && !description.MutatesScene && description.RequiresEditorMode &&
            description.Permissions.Contains("viewport:write") &&
            description.EmittedEvents.Contains(EditorEventTypes.ViewportModeChanged));
        Assert.Contains(descriptions, description => description.Id.StartsWith("transform.", StringComparison.Ordinal) &&
            !description.Undoable && description.MutatesScene && !description.RequiresEditorMode &&
            description.Permissions.Contains("scene:write") &&
            description.EmittedEvents.Contains(EditorEventTypes.TransformChanged));
        Assert.Contains(descriptions, description => description.Id == "map.paint.mode.set" &&
            description.RequiresEditorMode && !description.MutatesScene);
        Assert.Contains(descriptions, description => description.Id == "selection.set" &&
            description.RequiresEditorMode && !description.MutatesScene);
        Assert.All(
            descriptions.Where(description => description.Id.StartsWith("tools.", StringComparison.Ordinal) &&
                                              description.Id != "tools.list"),
            description => Assert.True(description.RequiresEditorMode));
        Assert.False(descriptions.Single(description => description.Id == "tools.list").RequiresEditorMode);
        Assert.False(descriptions.Single(description => description.Id == "hierarchy.refresh").RequiresEditorMode);
        Assert.False(descriptions.Single(description => description.Id == "simulation.play").RequiresEditorMode);
    }

    [Fact]
    public async Task HostBlocksEditorCommandsWhilePlayingAndAllowsSimulationAndReadOnlyCommands()
    {
        var rootPath = CreateProject(out var scenePath);
        using var host = new EditorBackendHost(SettingsPath);
        host.EventBus.Publish(ProjectEvent(EditorEventTypes.ProjectOpened, ProjectInfo(rootPath, scenePath)));

        Assert.Equal(SimulationModes.Editor, host.SceneSession.SimulationMode);
        var play = await Dispatch(host, "simulation.play", new { });
        Assert.True(play.Success);
        Assert.Equal(SimulationModes.Playing, host.SceneSession.SimulationMode);

        var hierarchy = await Dispatch(host, "hierarchy.refresh", new { });
        Assert.True(hierarchy.Success);
        var entityId = hierarchy.Output.GetProperty("entities")[0].GetProperty("id").GetString();
        var transform = await Dispatch(host, "transform.translate", new { entityId, x = 10f, y = 20f });
        Assert.False(transform.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, transform.Error);
        var modeWhilePlaying = await Dispatch(host, "viewport.mode.set", new { mode = "Scale" });
        Assert.False(modeWhilePlaying.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, modeWhilePlaying.Error);

        var pause = await Dispatch(host, "simulation.pause", new { });
        Assert.True(pause.Success);
        Assert.Equal(SimulationModes.Paused, host.SceneSession.SimulationMode);
        var modeWhilePaused = await Dispatch(host, "viewport.mode.set", new { mode = "Scale" });
        Assert.True(modeWhilePaused.Success);
        Assert.Equal("Scale", host.ViewportModes.Mode);
    }

    private static Task<CommandResult> Dispatch(EditorBackendHost host, string id, object input)
        => host.Dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    [Fact]
    public async Task InitializeRestoresOpenToolWindowsFromSettings()
    {
        await File.WriteAllTextAsync(SettingsPath, """
        {
          "schemaVersion": 1,
          "openBuiltInToolIds": ["console"],
          "windowGeometryById": {
            "console": { "x": 140, "y": 260, "width": 900, "height": 480, "isMaximized": false }
          },
          "visibilityById": { "console": true, "inspector": false }
        }
        """);

        using var host = new EditorBackendHost(SettingsPath);
        await host.InitializeAsync();

        var window = Assert.Single(host.ToolSession.ListWindows());
        Assert.Equal(BuiltInToolIds.Console, window.Id);
        Assert.Equal("Console", window.Title);
        Assert.NotNull(window.Geometry);
        Assert.Equal(140, window.Geometry!.X);
        Assert.Equal(480, window.Geometry.Height);
        Assert.Contains(BuiltInToolIds.Console, host.Tools.Manifests.Select(manifest => manifest.Id));
    }

    [Fact]
    public async Task LogReplayReturnsBufferedEntriesWithoutEventsOrUndo()
    {
        using var host = new EditorBackendHost(SettingsPath);
        await host.InitializeAsync();

        Log.Info("host replay sentinel", source: "host-tests", category: "Replay");

        var result = await host.Dispatcher.DispatchAsync(
            new CommandRequest("log.replay", JsonSerializer.SerializeToElement(new { })));

        Assert.True(result.Success);
        Assert.Empty(result.Events);
        Assert.False(host.Dirty.IsDirty);
        Assert.False(host.Undo.CanUndo);

        var messages = result.Output.EnumerateArray()
            .Select(entry => entry.GetProperty("message").GetString())
            .ToList();
        Assert.Contains("host replay sentinel", messages);
    }

    [Fact]
    public void ProjectOpenedAndCreatedNotifyShellHookOncePerProjectRoot()
    {
        using var host = new EditorBackendHost(SettingsPath);
        var requested = new List<string>();
        host.EditorShellRequested = project => requested.Add(project.RootPath);

        host.EventBus.Publish(ProjectEvent(EditorEventTypes.ProjectOpened, @"C:\Projects\Alpha"));
        host.EventBus.Publish(ProjectEvent(EditorEventTypes.ProjectOpened, @"C:\Projects\Alpha"));
        host.EventBus.Publish(ProjectEvent(EditorEventTypes.ProjectCreated, @"C:\Projects\Alpha"));
        Assert.Equal(new[] { @"C:\Projects\Alpha" }, requested);

        host.EventBus.Publish(ProjectEvent(EditorEventTypes.ProjectCreated, @"C:\Projects\Beta"));
        Assert.Equal(new[] { @"C:\Projects\Alpha", @"C:\Projects\Beta" }, requested);
    }

    [Fact]
    public async Task ProjectOpenedLoadsSceneForHierarchyRefreshAndNotifiesShellOncePerRoot()
    {
        var rootPath = CreateProject(out var scenePath);
        using var host = new EditorBackendHost(SettingsPath);
        var requested = new List<string>();
        host.EditorShellRequested = project => requested.Add(project.RootPath);
        var hierarchyEvents = new List<EditorEvent>();
        using var subscription = host.EventBus.Subscribe(editorEvent =>
        {
            if (editorEvent.Type == EditorEventTypes.SceneHierarchyChanged)
            {
                hierarchyEvents.Add(editorEvent);
            }
        });

        var info = ProjectInfo(rootPath, scenePath);
        host.EventBus.Publish(ProjectEvent(EditorEventTypes.ProjectOpened, info));
        host.EventBus.Publish(ProjectEvent(EditorEventTypes.ProjectOpened, info));

        var result = await host.Dispatcher.DispatchAsync(
            new CommandRequest("hierarchy.refresh", JsonSerializer.SerializeToElement(new { })));

        Assert.True(result.Success);
        Assert.True(result.Output.GetProperty("isLoaded").GetBoolean());
        Assert.Equal(scenePath, result.Output.GetProperty("scenePath").GetString());
        Assert.Contains(
            result.Output.GetProperty("entities").EnumerateArray(),
            entity => entity.GetProperty("name").GetString() == "Level1Root");
        Assert.Equal(new[] { rootPath }, requested);
        // Two ProjectOpened events plus the one emitted by hierarchy.refresh.
        Assert.Equal(3, hierarchyEvents.Count);
        Assert.Equal(scenePath, hierarchyEvents[0].Payload.GetProperty("scenePath").GetString());
        Assert.False(host.Dirty.IsDirty);
        Assert.False(host.Undo.CanUndo);
    }

    [Fact]
    public async Task ProjectOpenedWithUnreadableSceneStillNotifiesShellAndKeepsCommandsUsable()
    {
        var rootPath = Path.Combine(_root, "empty-project");
        Directory.CreateDirectory(rootPath);
        using var host = new EditorBackendHost(SettingsPath);
        var requested = new List<string>();
        host.EditorShellRequested = project => requested.Add(project.RootPath);
        var hierarchyEvents = new List<EditorEvent>();
        using var subscription = host.EventBus.Subscribe(editorEvent =>
        {
            if (editorEvent.Type == EditorEventTypes.SceneHierarchyChanged)
            {
                hierarchyEvents.Add(editorEvent);
            }
        });

        host.EventBus.Publish(ProjectEvent(
            EditorEventTypes.ProjectOpened,
            ProjectInfo(rootPath, "Content/Assets/Scenes/Missing.scene")));

        var result = await host.Dispatcher.DispatchAsync(
            new CommandRequest("hierarchy.refresh", JsonSerializer.SerializeToElement(new { })));

        Assert.True(result.Success);
        Assert.False(result.Output.GetProperty("isLoaded").GetBoolean());
        Assert.Equal(new[] { rootPath }, requested);
        Assert.Equal(2, hierarchyEvents.Count);
    }

    [Fact]
    public async Task ProjectDeletedMatchingLoadedProjectClearsSessionAndPublishesHierarchyChanged()
    {
        var rootPath = CreateProject(out var scenePath);
        using var host = new EditorBackendHost(SettingsPath);
        var hierarchyEvents = new List<EditorEvent>();
        using var subscription = host.EventBus.Subscribe(editorEvent =>
        {
            if (editorEvent.Type == EditorEventTypes.SceneHierarchyChanged)
            {
                hierarchyEvents.Add(editorEvent);
            }
        });
        host.EventBus.Publish(ProjectEvent(EditorEventTypes.ProjectOpened, ProjectInfo(rootPath, scenePath)));

        host.EventBus.Publish(new EditorEvent(
            EditorEventTypes.ProjectDeleted,
            JsonSerializer.SerializeToElement(new { rootPath }),
            "project.delete"));

        var result = await host.Dispatcher.DispatchAsync(
            new CommandRequest("hierarchy.refresh", JsonSerializer.SerializeToElement(new { })));
        Assert.True(result.Success);
        Assert.False(result.Output.GetProperty("isLoaded").GetBoolean());
        Assert.Equal(3, hierarchyEvents.Count);
    }

    private string SettingsPath => Path.Combine(_root, "settings.json");

    private string CreateProject(out string scenePath)
    {
        var rootPath = Path.Combine(_root, $"project-{Guid.NewGuid():N}");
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

    private static EditorEvent ProjectEvent(string type, string rootPath)
        => ProjectEvent(
            type,
            new ProjectInfoDto(
                rootPath,
                "Demo",
                "1.0.0",
                "1",
                "Scenes/Main.scene",
                Array.Empty<string>(),
                new[] { "Desktop" }));

    private static EditorEvent ProjectEvent(string type, ProjectInfoDto info)
        => new(type, JsonSerializer.SerializeToElement(info, PayloadOptions), "project.open");
}
