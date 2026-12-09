using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Properties;
using Editor.Backend.Scenes;
using Editor.Backend.SceneGraph;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Phase 6 verification for the Scene Graph tool: the graph's mutation surface
/// must be <em>the</em> command surface — <c>scenegraph.*</c> stays read-only,
/// every graph edit goes through the same <c>property.set</c> /
/// <c>component.add</c> / <c>entity.*</c> / <c>lifecycle.*</c> commands the
/// hierarchy and inspector use, and the serialized results are byte-for-byte
/// identical to the equivalent direct session/object writes.
///
/// No normalization is applied anywhere in this file: both sides of every
/// comparison are written by <c>SceneSerializer</c> from live scenes that were
/// loaded from the same base scene bytes, so GUIDs match by construction and
/// the YAML text is compared exactly.
/// </summary>
public sealed class SceneGraphCommandSurfaceTests : IDisposable
{
    private const string BaseScenePath = "Content/Assets/Scenes/SurfaceBase.scene";
    private const string CommandScenePath = "Content/Assets/Scenes/SurfaceA.scene";
    private const string DirectScenePath = "Content/Assets/Scenes/SurfaceB.scene";
    private const string WireCommandScenePath = "Content/Assets/Scenes/WireA.scene";
    private const string WireDirectScenePath = "Content/Assets/Scenes/WireB.scene";
    private const string RoundTripScenePath = "Content/Assets/Scenes/RoundTrip.scene";
    private const string SidecarScenePath = "Content/Assets/Scenes/Sidecar.scene";

    /// <summary>Entity ids are GUID-keyed, so the freshly added entity is pinned
    /// to the same id on both sides of the equivalence comparison.</summary>
    private const string PinnedNewEntityId = "33333333-3333-3333-3333-333333333333";

    private const string TestManagerFullName = "Editor.Backend.Tests.LifecycleTestManager";

    private readonly string _root;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public SceneGraphCommandSurfaceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-scenegraph-surface-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveBaseScene();
        foreach (var variant in new[]
                 {
                     CommandScenePath, DirectScenePath, WireCommandScenePath,
                     WireDirectScenePath, RoundTripScenePath, SidecarScenePath,
                 })
        {
            File.Copy(FullScenePath(BaseScenePath), FullScenePath(variant));
        }

        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _session = new EditorSceneSession(new UserSettingsService(Path.Combine(_root, "settings.json")));
        _session.OpenProject(ProjectInfo());

        var entityResolver = (string entityId) =>
            _session.TryGetEntity(entityId, out var entity) ? entity : null;
        var graphService = new SceneGraphToolService(_session);
        _catalog = new CommandCatalog();
        SceneGraphCommands.Register(_catalog, graphService);
        SceneGraphLayoutCommands.Register(_catalog, new SceneGraphLayoutService(_session, graphService));
        SceneCommands.Register(_catalog, _session);
        EntityCommands.Register(_catalog, _session);
        ComponentCommands.Register(_catalog, _session);
        LifecycleCommands.Register(_catalog, _session);
        PropertyCommands.Register(
            _catalog,
            new PropertySchemaService(entityResolver),
            (entityId, componentTypeName) =>
                _session.TryGetComponent(entityId, componentTypeName, out var component) ? component : null,
            entityResolver);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, new UndoStack());
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ------------------------------------------------------------------
    // Read-only contract
    // ------------------------------------------------------------------

    [Fact]
    public async Task ScenegraphCommandsAreReadOnlyAndNeverDirtyTheSceneViaFullDispatcher()
    {
        _session.Activate(CommandScenePath);
        var published = new List<EditorEvent>();
        _eventBus.Subscribe(published.Add);
        Assert.False(_dirtyState.IsDirty);

        var list = await Dispatch("scenegraph.list", new { });
        Assert.True(list.GetProperty("isLoaded").GetBoolean());

        var gameObjectNode = list.GetProperty("nodes").EnumerateArray()
            .First(node => node.GetProperty("kind").GetString() == "gameObject");
        await Dispatch("scenegraph.get", new { id = gameObjectNode.GetProperty("id").GetString() });
        await Dispatch("scenegraph.validate", new { });
        await Dispatch("scenegraph.layout.get", new { });

        // The sidecar write is a file write next to the scene, not scene data:
        // it must not dirty the scene either.
        await Dispatch("scenegraph.layout.set", new
        {
            scenePath = CommandScenePath,
            nodes = new Dictionary<string, object> { [gameObjectNode.GetProperty("id").GetString()!] = new { x = 1.0, y = 2.0 } },
            modes = new Dictionary<string, string>(),
            groups = Array.Empty<object>(),
        });

        Assert.False(_dirtyState.IsDirty, "scenegraph.* commands must never mark the scene dirty.");
        Assert.Empty(published);

        // And the registration itself is read-only: no undo entries, no emitted
        // events, no mutation flag on any scenegraph.* command.
        var described = await _catalog.DescribeAsync();
        foreach (var metadata in described.Where(item => item.Id.StartsWith("scenegraph.", StringComparison.Ordinal)))
        {
            Assert.False(metadata.MutatesScene, $"{metadata.Id} must not be a mutating command.");
            Assert.False(metadata.Undoable, $"{metadata.Id} must not create undo entries.");
            Assert.Empty(metadata.EmittedEvents);
        }
    }

    // ------------------------------------------------------------------
    // Command-surface equivalence
    // ------------------------------------------------------------------

    [Fact]
    public async Task GraphCommandSequenceAndDirectSessionWritesSerializeIdentically()
    {
        // ---- Path A: exactly what SceneGraphTool.jsx issues (command surface).
        _session.Activate(CommandScenePath);
        var sourceId = EntityGuidByName("Source");
        var targetId = EntityGuidByName("Target");
        var scratchId = EntityGuidByName("Scratch");

        // Field edit.
        await Dispatch("property.set", new
        {
            entityId = targetId,
            componentTypeName = "AudioComponent",
            propertyName = "SoundPath",
            rawValue = "clip-mastered",
        });

        // Re-hook sequence (Phase 3): attach to the new owner first, replay the
        // swept value, then detach from the old owner.
        await Dispatch("component.add", new { entityId = sourceId, componentType = "Engine.Core.ECS.Components.DataLinkComponent" });
        await Dispatch("property.set", new
        {
            entityId = sourceId,
            componentTypeName = "DataLinkComponent",
            propertyName = "DatabaseName",
            rawValue = "cells",
        });
        await Dispatch("component.add", new { entityId = targetId, componentType = "Engine.Core.ECS.Components.DataLinkComponent" });
        await Dispatch("property.set", new
        {
            entityId = targetId,
            componentTypeName = "DataLinkComponent",
            propertyName = "DatabaseName",
            rawValue = "cells",
        });
        await Dispatch("component.remove", new { entityId = sourceId, componentType = "DataLinkComponent" });

        // GameEvent wiring: the staged cascade the canvas drag-to-wire issues.
        await Dispatch("property.set", new
        {
            entityId = sourceId,
            componentTypeName = "InputActionComponent",
            propertyName = "OnPressed",
            rawValue = $"{targetId}||",
        });
        await Dispatch("property.set", new
        {
            entityId = sourceId,
            componentTypeName = "InputActionComponent",
            propertyName = "OnPressed",
            rawValue = $"{targetId}|AudioComponent|",
        });
        await Dispatch("property.set", new
        {
            entityId = sourceId,
            componentTypeName = "InputActionComponent",
            propertyName = "OnPressed",
            rawValue = $"{targetId}|AudioComponent|Play",
        });

        // Entity lifecycle through the graph's context menu commands.
        await Dispatch("entity.add", new { name = "New GameObject" });
        PinAddedEntityId("New GameObject", PinnedNewEntityId);
        await Dispatch("entity.rename", new { id = scratchId, name = "ScratchRenamed" });
        await Dispatch("entity.delete", new { id = scratchId });

        // Lifecycle tab commands.
        await Dispatch("lifecycle.addManager", new { typeName = TestManagerFullName });

        await Dispatch("scene.save", new { });
        var commandYaml = await File.ReadAllTextAsync(FullScenePath(CommandScenePath));

        // ---- Path B: the direct session/object writes the WinForms hierarchy
        // and pre-command inspector paths perform.
        _session.Activate(DirectScenePath);
        Assert.True(_session.TryGetComponent(targetId, "AudioComponent", out var audio));
        ((AudioComponent)audio!).SoundPath = "clip-mastered";

        _session.AddComponent(sourceId, "Engine.Core.ECS.Components.DataLinkComponent");
        Assert.True(_session.TryGetComponent(sourceId, "DataLinkComponent", out var sourceLink));
        ((DataLinkComponent)sourceLink!).DatabaseName = "cells";
        _session.AddComponent(targetId, "Engine.Core.ECS.Components.DataLinkComponent");
        Assert.True(_session.TryGetComponent(targetId, "DataLinkComponent", out var targetLink));
        ((DataLinkComponent)targetLink!).DatabaseName = "cells";
        _session.RemoveComponent(sourceId, "DataLinkComponent");

        Assert.True(_session.TryGetComponent(sourceId, "InputActionComponent", out var input));
        var wired = ((InputActionComponent)input!).OnPressed;
        Assert.True(_session.TryGetEntity(targetId, out var target));
        wired.TargetGameObject = target;
        wired.TargetComponentTypeName = "AudioComponent";
        wired.MethodName = "Play";
        wired.ClearCache();

        _session.AddEntity("New GameObject", null);
        PinAddedEntityId("New GameObject", PinnedNewEntityId);
        _session.RenameEntity(scratchId, "ScratchRenamed");
        _session.DeleteEntity(scratchId);
        _session.AddManager(TestManagerFullName);

        _session.SaveScene("direct-path-save");
        var directYaml = await File.ReadAllTextAsync(FullScenePath(DirectScenePath));

        // The gate: one scene state, two surfaces, one serialized result.
        Assert.Equal(commandYaml, directYaml);
    }

    [Fact]
    public async Task GameEventCanvasCascadeMatchesInspectorAuthoredTripleByteForByteAndClearRestoresPristine()
    {
        // Pristine reference: the untouched copy, saved through the same path.
        _session.Activate(WireDirectScenePath);
        _session.SaveScene("pristine-save");
        var pristineYaml = await File.ReadAllTextAsync(FullScenePath(WireDirectScenePath));

        // Canvas path: wire OnReleased through the staged property.set cascade.
        _session.Activate(WireCommandScenePath);
        var sourceId = EntityGuidByName("Source");
        var targetId = EntityGuidByName("Target");
        await Dispatch("property.set", new
        {
            entityId = sourceId,
            componentTypeName = "InputActionComponent",
            propertyName = "OnReleased",
            rawValue = $"{targetId}||",
        });
        await Dispatch("property.set", new
        {
            entityId = sourceId,
            componentTypeName = "InputActionComponent",
            propertyName = "OnReleased",
            rawValue = $"{targetId}|AudioComponent|",
        });
        await Dispatch("property.set", new
        {
            entityId = sourceId,
            componentTypeName = "InputActionComponent",
            propertyName = "OnReleased",
            rawValue = $"{targetId}|AudioComponent|Stop",
        });
        await Dispatch("scene.save", new { });
        var cascadeYaml = await File.ReadAllTextAsync(FullScenePath(WireCommandScenePath));

        // Inspector path: the same triple authored as one direct live write
        // (the InspectorTool onChange commits the full triple in one step; the
        // serialized result must be identical).
        _session.Activate(WireDirectScenePath);
        Assert.True(_session.TryGetComponent(sourceId, "InputActionComponent", out var input));
        var wired = ((InputActionComponent)input!).OnReleased;
        Assert.True(_session.TryGetEntity(targetId, out var target));
        wired.TargetGameObject = target;
        wired.TargetComponentTypeName = "AudioComponent";
        wired.MethodName = "Stop";
        wired.ClearCache();
        _session.SaveScene("inspector-save");
        var inspectorYaml = await File.ReadAllTextAsync(FullScenePath(WireDirectScenePath));

        Assert.Equal(inspectorYaml, cascadeYaml);

        // Delete the wire (the edge context menu clears with rawValue '') and
        // the serialized triple must vanish: the YAML is byte-identical to the
        // pristine scene again.
        _session.Activate(WireCommandScenePath);
        await Dispatch("property.set", new
        {
            entityId = sourceId,
            componentTypeName = "InputActionComponent",
            propertyName = "OnReleased",
            rawValue = string.Empty,
        });
        await Dispatch("scene.save", new { });
        var clearedYaml = await File.ReadAllTextAsync(FullScenePath(WireCommandScenePath));
        Assert.Equal(pristineYaml, clearedYaml);

        // And the projection agrees: no wired pin, no gameEvent edge.
        var list = await Dispatch("scenegraph.list", new { });
        Assert.DoesNotContain(list.GetProperty("edges").EnumerateArray(), edge => edge.GetProperty("kind").GetString() == "gameEvent");
    }

    // ------------------------------------------------------------------
    // Round-trip
    // ------------------------------------------------------------------

    [Fact]
    public async Task MutationsSaveReloadAndRepopulateTheGraphIdentically()
    {
        _session.Activate(RoundTripScenePath);
        var before = await GraphSnapshot();

        var sourceId = EntityGuidByName("Source");
        var targetId = EntityGuidByName("Target");
        var scratchId = EntityGuidByName("Scratch");

        await Dispatch("property.set", new
        {
            entityId = targetId,
            componentTypeName = "AudioComponent",
            propertyName = "SoundPath",
            rawValue = "clip-rt",
        });
        await Dispatch("component.add", new { entityId = sourceId, componentType = "Engine.Core.ECS.Components.DataLinkComponent" });
        await Dispatch("property.set", new
        {
            entityId = sourceId,
            componentTypeName = "InputActionComponent",
            propertyName = "OnPressed",
            rawValue = $"{targetId}|AudioComponent|Play",
        });
        await Dispatch("entity.rename", new { id = scratchId, name = "ScratchRenamed" });
        await Dispatch("entity.add", new { name = "Extra" });

        var mutated = await GraphSnapshot();
        await Dispatch("scene.save", new { });
        var yamlAfterSave = await File.ReadAllTextAsync(FullScenePath(RoundTripScenePath));

        // Reload from disk — the same activation path the tool's scene
        // switcher uses — and the graph must repopulate identically: node ids
        // (GUID-keyed) stable, edges identical.
        _session.Activate(RoundTripScenePath);
        var reloaded = await GraphSnapshot();

        Assert.Equal(mutated.NodeIds, reloaded.NodeIds);
        Assert.Equal(mutated.Edges, reloaded.Edges);
        // Everything that existed before the mutations survives the reload
        // (the rename keeps its GUID key; the extra entity and component add).
        Assert.All(before.NodeIds, nodeId => Assert.Contains(nodeId, reloaded.NodeIds));
        Assert.Contains($"go:{scratchId}", reloaded.NodeIds, StringComparer.Ordinal); // rename keeps the GUID key

        // Serialization is deterministic across the save/reload boundary.
        await Dispatch("scene.save", new { });
        var yamlAfterReload = await File.ReadAllTextAsync(FullScenePath(RoundTripScenePath));
        Assert.Equal(yamlAfterSave, yamlAfterReload);
    }

    // ------------------------------------------------------------------
    // Sidecar round-trip
    // ------------------------------------------------------------------

    [Fact]
    public async Task SidecarLayoutSurvivesSceneEditsAndSceneYamlNeverReferencesIt()
    {
        _session.Activate(SidecarScenePath);
        var gameObjectIds = (await Dispatch("scenegraph.list", new { }))
            .GetProperty("nodes").EnumerateArray()
            .Where(node => node.GetProperty("kind").GetString() == "gameObject")
            .Select(node => node.GetProperty("id").GetString()!)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        var scratchNodeId = gameObjectIds.Single(id => id == $"go:{EntityGuidByName("Scratch")}");
        var targetNodeId = gameObjectIds.Single(id => id == $"go:{EntityGuidByName("Target")}");

        await Dispatch("scenegraph.layout.set", new
        {
            scenePath = SidecarScenePath,
            nodes = new Dictionary<string, object>
            {
                [targetNodeId] = new { x = 42.5, y = -7.0 },
                [scratchNodeId] = new { x = 300.0, y = 10.0 },
            },
            modes = new Dictionary<string, string> { [targetNodeId] = "expanded" },
            groups = new[] { new { id = "box:1", title = "Wired stuff", x = 0.0, y = 0.0, width = 320.0, height = 180.0 } },
        });

        // Scene edits between save and reload: delete a laid-out entity (stale
        // entry), add one (no saved position), rename one (GUID key survives).
        await Dispatch("entity.delete", new { id = EntityGuidByName("Scratch") });
        await Dispatch("entity.add", new { name = "Extra" });
        await Dispatch("entity.rename", new { id = EntityGuidByName("Target"), name = "RenamedTarget" });

        var layout = await Dispatch("scenegraph.layout.get", new { });
        var nodes = layout.GetProperty("nodes");
        Assert.False(nodes.TryGetProperty(scratchNodeId, out _), "deleted entity's layout entry must be dropped silently.");
        Assert.True(nodes.TryGetProperty(targetNodeId, out var targetEntry));
        Assert.Equal(42.5, targetEntry.GetProperty("x").GetDouble());
        Assert.Equal("expanded", layout.GetProperty("modes").GetProperty(targetNodeId).GetString());
        var group = Assert.Single(layout.GetProperty("groups").EnumerateArray());
        Assert.Equal("Wired stuff", group.GetProperty("title").GetString());
        Assert.DoesNotContain(layout.GetProperty("nodes").EnumerateObject(), entry => entry.Name.StartsWith("go:", StringComparison.Ordinal) && !gameObjectIds.Contains(entry.Name));

        // The sidecar is tool metadata: the .scene file never references it.
        await Dispatch("scene.save", new { });
        var sceneYaml = await File.ReadAllTextAsync(FullScenePath(SidecarScenePath));
        Assert.DoesNotContain("scenegraph", sceneYaml, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(FullSidecarPath(SidecarScenePath)));

        // The tool's next layout save writes only what it currently sees, so
        // the deleted GUID is purged from disk at that point and never comes
        // back; surviving keys and the group box round-trip intact.
        await Dispatch("scenegraph.layout.set", new
        {
            scenePath = SidecarScenePath,
            nodes = new Dictionary<string, object>
            {
                [targetNodeId] = new { x = 42.5, y = -7.0 },
            },
            modes = new Dictionary<string, string> { [targetNodeId] = "expanded" },
            groups = new[] { new { id = "box:1", title = "Wired stuff", x = 0.0, y = 0.0, width = 320.0, height = 180.0 } },
        });

        var sidecarRaw = await File.ReadAllTextAsync(FullSidecarPath(SidecarScenePath));
        Assert.DoesNotContain(scratchNodeId, sidecarRaw, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(targetNodeId, sidecarRaw, StringComparison.Ordinal);
        Assert.Contains("Wired stuff", sidecarRaw, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private async Task<JsonElement> Dispatch(string id, object input)
    {
        var result = await _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));
        Assert.True(result.Success, $"{id} failed: {result.Message}");
        return result.Output;
    }

    private string EntityGuidByName(string name)
        => _session.RequireActiveScene().Entities
            .GetSerializableEntities()
            .First(entity => entity is not null && entity.Name == name)
            .Id.ToString("D");

    /// <summary>The freshly created entity gets a random GUID on each side of
    /// the equivalence comparison; pin it so the YAML can be compared exactly.</summary>
    private void PinAddedEntityId(string name, string pinnedId)
        => _session.RequireActiveScene().Entities
            .GetSerializableEntities()
            .First(entity => entity is not null && entity.Name == name)
            .Id = Guid.Parse(pinnedId);

    private async Task<(List<string> NodeIds, List<string> Edges)> GraphSnapshot()
    {
        var list = await Dispatch("scenegraph.list", new { });
        var nodeIds = list.GetProperty("nodes").EnumerateArray()
            .Select(node => node.GetProperty("id").GetString()!)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        var edges = list.GetProperty("edges").EnumerateArray()
            .Select(edge => string.Join(
                "|",
                edge.GetProperty("from").GetString(),
                edge.GetProperty("to").GetString(),
                edge.GetProperty("kind").GetString(),
                edge.TryGetProperty("sourceProperty", out var property) ? property.GetString() : string.Empty))
            .OrderBy(edge => edge, StringComparer.Ordinal)
            .ToList();
        return (nodeIds, edges);
    }

    private string FullScenePath(string scenePath)
        => Path.Combine(_root, scenePath.Replace('/', Path.DirectorySeparatorChar));

    private string FullSidecarPath(string scenePath)
        => Path.ChangeExtension(FullScenePath(scenePath), ".scenegraph");

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            CommandScenePath,
            new[]
            {
                BaseScenePath, CommandScenePath, DirectScenePath,
                WireCommandScenePath, WireDirectScenePath,
                RoundTripScenePath, SidecarScenePath,
            },
            new[] { "Desktop" });

    /// <summary>Shared base scene: Source (InputActionComponent — two GameEvent
    /// pins), Target (AudioComponent — Play/Stop), Scratch (plain entity to
    /// rename/delete). Saved once; every test scene is a byte-identical copy so
    /// reactivation yields identical GUIDs.</summary>
    private void SaveBaseScene()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new Engine.Core.ECS.GameScene(context, session: session) { SceneName = "Surface" };
        var source = scene.Spawn("Source", 0f, 0f);
        source.AddComponent(new InputActionComponent());
        var target = scene.Spawn("Target", 1f, 0f);
        target.AddComponent(new AudioComponent { SoundPath = "clip" });
        scene.Spawn("Scratch", 2f, 0f);

        var fullPath = FullScenePath(BaseScenePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
