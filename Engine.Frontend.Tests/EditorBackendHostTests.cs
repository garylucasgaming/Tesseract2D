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
            // One-click AI setup (mutating, project-level).
            "ai.setup",
            "build.jobs.cancel",
            "build.jobs.start",
            "build.jobs.status",
            "build.reveal",
            "build.run",
            "build.targets.list",
            // Dispatcher-owned core commands (CommandDispatcher ctor): the
            // batch loop, global undo/redo, the dirty-state query, and the
            // AI bridge's zero-side-effect status ping.
            "command.batch",
            "command.describe",
            "editor.status",
            "project.dirty.get",
            "redo.execute",
            "undo.execute",
            "component.add",
            "component.remove",
            "component.types.list",
            // Runtime Console tool (debug tools plan, Tool 5): polled status +
            // toggle, exec routed to the live runtime GameHost.
            "console.exec",
            "console.setEnabled",
            "console.status",
            "database.create",
            "database.describe",
            "database.list",
            "database.row.add",
            "database.row.remove",
            "database.row.set",
            "database.save",
            "dialogue.databases",
            "dialogue.list",
            "dialogue.nodeTypes",
            "dialogue.open",
            "dialogue.rows",
            "dialogue.rowSchema",
            "dialogue.row.set",
            "dialogue.sampleDatabase",
            "dialogue.save",
            "dialogue.validate",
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
            "map.collision.setEnabled",
            "map.create",
            "map.database.set",
            "map.delete",
            "map.duplicate",
            "map.gridType.set",
            "map.list",
            "map.paint.mode.set",
            "map.raycastGeometry.setEnabled",
            "map.rename",
            "map.reorder",
            "map.resize",
            "map.ruleset.animation.remove",
            "map.ruleset.animation.set",
            "map.ruleset.create",
            "map.ruleset.family.add",
            "map.ruleset.family.override.remove",
            "map.ruleset.family.override.set",
            "map.ruleset.family.remove",
            "map.ruleset.family.update",
            "map.ruleset.family.variant.remove",
            "map.ruleset.family.variant.set",
            "map.ruleset.get",
            "map.ruleset.load",
            "map.ruleset.save",
            "map.ruleset.set",
            "map.sector.set",
            "map.select",
            "map.setActive",
            "map.setEnabled",
            "map.tile.custom-value.set",
            "map.tile.data.get",
            "map.tile.data.set",
            "map.tile.rect.fill",
            "map.tile.row-data.set",
            "map.tile.select",
            "map.tile.size",
            "map.tile.type.set",
            "map.tile.value.set",
            "map.tile.values.set",
            "map.tileset.clear",
            "map.tileset.set",
            "map.tool.brush",
            "map.tool.set",
            "map.undo",
            "map.redo",
            // Tilemap paint-mode toggle registered by the Maps work; the tool
            // mode lives on the tilemap, not the scene, hence the odd prefix.
            "tilemap.enablepaintmode",
            "property.describe",
            "property.get",
            "property.set",
            "project.close",
            "project.create",
            "project.delete",
            "project.manifest.get",
            "project.manifest.save",
            "project.open",
            "project.pickFolder",
            "project.recent",
            "project.rendering.get",
            "project.rendering.set",
            "project.save",
            "assets.keys",
            "audio.preview",
            "audio.stopPreview",
            "audio.buses",
            // Chiptune tool (Phase 4b): song asset lifecycle, preview, export.
            "song.list",
            "song.create",
            "song.open",
            "song.save",
            "song.preview",
            "song.stopPreview",
            "song.export",
            // Mixer editor (Phase 4b): project .mixer asset load/save.
            "mixer.load",
            "mixer.save",
            "curve.get",
            "curve.list",
            "curve.save",
            "timeline.get",
            "timeline.list",
            "timeline.save",
            "graph.get",
            "graph.list",
            "graph.nodeTypes",
            "graph.open",
            "graph.save",
            "graph.validate",
            "animtree.get",
            "animtree.list",
            "animtree.open",
            "animtree.save",
            "animtree.validate",
            "noise.get",
            "noise.list",
            "noise.open",
            "noise.preview",
            "noise.save",
            "noise.validate",
            "prefab.create",
            "prefab.instantiate",
            "prefab.list",
            "scene.create",
            "scene.save",
            "spritesheet.get",
            "spritesheet.keys",
            "spritesheet.list",
            "spritesheet.previewTexture",
            "spritesheet.save",
            "spritesheet.textures",
            // Pixel art editor (Phase 1): pixelgrid.v1 documents + PNG export.
            "pixelart.list",
            "pixelart.get",
            "pixelart.create",
            "pixelart.save",
            "pixelart.validate",
            "pixelart.exportPng",
            // Pixel art Phase 5: agent-facing summary/patch/preview helpers.
            "pixelart.info",
            "pixelart.patchCell",
            "pixelart.patchTile",
            "pixelart.patchAnimation",
            "pixelart.patchPalette",
            "pixelart.renderPreview",
            "pixelart.validateFile",
            // Pixel art palette import/export (Lospec-style).
            "pixelart.importPalette",
            "pixelart.listPalettes",
            "pixelart.savePalette",
            "shader.reloadEffects",
            // JuiceFX tool (P2): graph CRUD + in-memory preview compile.
            "juicefx.list",
            "juicefx.get",
            "juicefx.open",
            "juicefx.save",
            "juicefx.validate",
            "juicefx.delete",
            "juicefx.preview",
            // Inspector Shader Parameters (P3): annotation describe + typed get/set.
            "shader.params.describe",
            "shader.params.get",
            "shader.params.set",
            // Particles tool (T2): typed burst list get/set (collections are
            // not editable through the token-based property.set).
            "particles.bursts.get",
            "particles.bursts.set",
            // Particles tool (T3): preview playback controls + scrub seek
            // (editor-mode-only runtime flags, never serialized scene state).
            "particles.playback",
            "particles.scrub",
            // Particles tool (T5): starter preset library (bundle-folder JSON,
            // applied to the selected GameObject; creates the emitter when absent).
            "particles.preset.list",
            "particles.applyPreset",
            "hierarchy.refresh",
            "input.action.add",
            "input.action.remove",
            "input.action.rename",
            "input.action.setType",
            "input.action.setProperties",
            "input.binding.add",
            "input.binding.remove",
            "input.actions.list",
            "input.monitor.poll",
            "input.overrides.clear",
            "input.overrides.get",
            "entity.add",
            "entity.delete",
            "entity.icon.get",
            "entity.icon.set",
            "entity.reorder",
            "entity.reparent",
            "entity.rename",
            "scene.activate",
            "scene.list",
            "scene.reload",
            // Scene Graph tool (read-only projection + layout sidecar; the tool
            // mutates through the shared commands above, never its own).
            "scenegraph.get",
            "scenegraph.layout.get",
            "scenegraph.layout.set",
            "scenegraph.list",
            "scenegraph.validate",
            "selection.set",
            "settings.load",
            "settings.save",
            "theme.preview.clear",
            "theme.preview.set",
            "simulation.pause",
            "simulation.play",
            "simulation.state",
            "simulation.stop",
            // Profiler tool (debug tools plan, Tool 1): polled readout + toggle.
            "profiler.stats",
            "profiler.setEnabled",
            "profiler.reset",
            // Test Runner tool (debug tools plan, Tool 3): spawn-and-poll runs
            // of the three per-project dotnet test invocations.
            "testrunner.list",
            "testrunner.setEnabled",
            "testrunner.run",
            "testrunner.status",
            "tools.close",
            "tools.create",
            "tools.host.set",
            "tools.list",
            "tools.open",
            "tools.reload",
            "transform.scale",
            "transform.size",
            "transform.translate",
            "viewport.mode.set",
            // AI-bridge scene-view screenshot (shared ShaderPreviewService path).
            "viewport.screenshot",
            "log.client.append",
            // Registered by the parallel theme work already present in this tree
            // (ThemeCssCommands); kept here so the catalog contract stays true.
            "theme.cssinfo.get",
            "theme.preset.apply",
            "theme.preset.import",
            "theme.preset.list",
            "theme.usercss.clear",
            "theme.usercss.get",
            "theme.usercss.set",
            // Theme ColorPicker EyeDropper fallback (screenshot modal; the
            // native WebView EyeDropper stays preferred when present).
            "eyedropper.capture",
            "eyedropper.sampleAt",
            // Multiplayer networking tools (beta 3): settings read/write, the
            // in-editor host/connect test sandbox, and the NetworkComponent
            // inspector bridge.
            "multiplayer.settings.get",
            "multiplayer.settings.set",
            "multiplayer.test.listSpawned",
            "multiplayer.test.spawnClients",
            "multiplayer.test.stopAll",
            "network.component.get",
            "network.component.update",
        };

        // SG1: derived from the expected-ID array so a registered command
        // missing from (or extra to) the array fails the set comparison
        // below without a second hardcoded total to maintain.
        var orderedExpected = expected.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var orderedActual = host.RegisteredCommandIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var missing = orderedActual.Except(orderedExpected, StringComparer.Ordinal).ToArray();
        var extra = orderedExpected.Except(orderedActual, StringComparer.Ordinal).ToArray();
        Assert.True(missing.Length == 0, $"Commands registered but not expected: {string.Join(", ", missing)}");
        Assert.True(extra.Length == 0, $"Commands expected but not registered: {string.Join(", ", extra)}");
        Assert.Equal(orderedExpected.Length, orderedActual.Length);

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

    [Fact]
    public async Task InputActionCommandsRoundTripTheRuntimeMapInAnOpenProject()
    {
        var rootPath = CreateProject(out var scenePath);
        Directory.CreateDirectory(Path.Combine(rootPath, "Content"));
        File.WriteAllText(Path.Combine(rootPath, "Content", "ProjectManifest.db"), "{}\n");
        using var host = new EditorBackendHost(SettingsPath);
        host.EventBus.Publish(ProjectEvent(EditorEventTypes.ProjectOpened, ProjectInfo(rootPath, scenePath)));

        var add = await Dispatch(host, "input.action.add", new { name = "MoveX", type = "Axis" });
        Assert.True(add.Success, add.Error);
        var binding = await Dispatch(host, "input.binding.add", new
        {
            actionName = "MoveX",
            binding = new { device = "Gamepad", code = "Axis0", sign = -1f, modifiers = Array.Empty<string>() },
        });
        Assert.True(binding.Success, binding.Error);

        var mapPath = Path.Combine(rootPath, "Content", "GameplayInput.inputactions");
        Assert.True(File.Exists(mapPath));
        var action = GameplayInputActionMapSerializer.Load(mapPath).Actions.Single();
        Assert.Equal("MoveX", action.Name);
        Assert.Equal(InputActionType.Axis, action.Type);
        Assert.Equal("Left Stick Left", action.Bindings.Single().GetDisplayName());

        var poll = await Dispatch(host, "input.monitor.poll", new { });
        Assert.True(poll.Success, poll.Error);
        Assert.True(poll.Output.TryGetProperty("gamepad", out _));
        Assert.True(poll.Output.TryGetProperty("pressedActions", out _));

        var remove = await Dispatch(host, "input.action.remove", new { name = "MoveX" });
        Assert.True(remove.Success, remove.Error);
        Assert.Empty(GameplayInputActionMapSerializer.Load(mapPath).Actions);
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
    public async Task ManifestBuiltInToolGeometryPersistsAndRestoresOnNextOpen()
    {
        // project-settings is a built-in manifest tool outside the twelve
        // workspace ids: it must not auto-reopen at startup, but its last
        // placement survives settings normalization and is applied when the
        // user opens it again. Project-local ids stay unpersisted.
        await File.WriteAllTextAsync(SettingsPath, """
        {
          "schemaVersion": 1,
          "windowGeometryById": {
            "project-settings": { "x": 30, "y": 40, "width": 760, "height": 640 },
            "project.bespoke": { "x": 1, "y": 2, "width": 3, "height": 4 }
          }
        }
        """);

        using var host = new EditorBackendHost(SettingsPath);
        await host.InitializeAsync();

        Assert.DoesNotContain(
            host.ToolSession.ListWindows(),
            window => window.Id == "project-settings");

        var opened = await Dispatch(host, "tools.open", new { id = "project-settings" });
        Assert.True(opened.Success, opened.Error);
        Assert.Equal(30, opened.Output.GetProperty("geometry").GetProperty("x").GetInt32());
        Assert.Equal(640, opened.Output.GetProperty("geometry").GetProperty("height").GetInt32());

        var settings = await host.Settings.LoadAsync();
        Assert.DoesNotContain("project.bespoke", settings.WindowGeometryById.Keys, StringComparer.Ordinal);
        Assert.True(settings.WindowGeometryById.ContainsKey("project-settings"));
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

    [Fact]
    public async Task ProjectDeletedResetsToolDirectoriesAndDropsCreatedProjectTools()
    {
        var rootPath = CreateProject(out var scenePath);
        using var host = new EditorBackendHost(SettingsPath);
        host.EventBus.Publish(ProjectEvent(EditorEventTypes.ProjectOpened, ProjectInfo(rootPath, scenePath)));
        Assert.Equal(new[] { Path.Combine(rootPath, "Tools") }, host.Tools.ProjectDirectories);

        var create = await Dispatch(host, "tools.create", new { id = "wizard-host", title = "Host Wizard" });
        Assert.True(create.Success, create.Error);
        Assert.True(host.Tools.TryGet("wizard-host", out _));

        host.EventBus.Publish(new EditorEvent(
            EditorEventTypes.ProjectDeleted,
            JsonSerializer.SerializeToElement(new { rootPath }),
            "project.delete"));

        Assert.Empty(host.Tools.ProjectDirectories);
        Assert.False(host.Tools.TryGet("wizard-host", out _));
        // Built-ins remain published after the reset; the deleted project's
        // Tools directory no longer leaks its manifests into the registry.
        Assert.True(host.Tools.TryGet(BuiltInToolIds.Hierarchy, out _));
        Assert.DoesNotContain(
            host.Tools.Manifests,
            manifest => manifest.Id == "wizard-host");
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
