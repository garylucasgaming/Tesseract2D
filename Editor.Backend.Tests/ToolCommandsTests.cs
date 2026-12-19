using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Xunit;

namespace Editor.Backend.Tests;

public class ToolCommandsTests
{
    [Fact]
    public async Task ToolsListIncludesRestoredOpenWindowsGeometryAndVisibility()
    {
        using var harness = new Harness();
        var geometry = new WindowGeometryDto(120, 340, 1024, 768);
        await harness.SaveSettingsAsync(new UserSettingsDto
        {
            OpenBuiltInToolIds = new List<string> { BuiltInToolIds.Hierarchy },
            WindowGeometryById = new Dictionary<string, WindowGeometryDto> { [BuiltInToolIds.Hierarchy] = geometry },
            VisibilityById = new Dictionary<string, bool>
            {
                [BuiltInToolIds.Hierarchy] = true,
                [BuiltInToolIds.Inspector] = false,
            },
        });
        await harness.Session.InitializeAsync();

        var result = await Dispatch(harness, "tools.list", new { });

        Assert.True(result.Success);
        Assert.Empty(result.Events);
        Assert.Equal(JsonValueKind.Array, result.Output.ValueKind);
        Assert.Equal(4, result.Output.GetArrayLength());
        var hierarchy = Find(result.Output, BuiltInToolIds.Hierarchy);
        Assert.True(hierarchy.GetProperty("isOpen").GetBoolean());
        Assert.True(hierarchy.GetProperty("isVisible").GetBoolean());
        var restoredGeometry = hierarchy.GetProperty("geometry");
        Assert.Equal(120, restoredGeometry.GetProperty("x").GetInt32());
        Assert.Equal(340, restoredGeometry.GetProperty("y").GetInt32());
        Assert.Equal(1024, restoredGeometry.GetProperty("width").GetInt32());
        Assert.Equal(768, restoredGeometry.GetProperty("height").GetInt32());
        var inspector = Find(result.Output, BuiltInToolIds.Inspector);
        Assert.False(inspector.GetProperty("isOpen").GetBoolean());
        Assert.False(inspector.GetProperty("isVisible").GetBoolean());
    }

    [Fact]
    public async Task ToolsOpenIsSingletonPersistsSettingsAndEmitsOnlyToolOpened()
    {
        using var harness = new Harness();
        await harness.Session.InitializeAsync();
        var result = await Dispatch(harness, "tools.open", new
        {
            id = BuiltInToolIds.Inspector,
            geometry = new { x = 10, y = 20, width = 800, height = 600, isMaximized = true },
        });

        Assert.True(result.Success);
        Assert.Equal(new[] { EditorEventTypes.ToolOpened }, result.Events.Select(e => e.Type).ToArray());
        Assert.Equal("tools.open", result.Events[0].Source);
        var window = result.Output;
        Assert.Equal(BuiltInToolIds.Inspector, window.GetProperty("id").GetString());
        Assert.Equal("Inspector", window.GetProperty("title").GetString());
        Assert.True(window.GetProperty("isVisible").GetBoolean());
        var geometry = window.GetProperty("geometry");
        Assert.Equal(10, geometry.GetProperty("x").GetInt32());
        Assert.Equal(20, geometry.GetProperty("y").GetInt32());
        Assert.Equal(800, geometry.GetProperty("width").GetInt32());
        Assert.Equal(600, geometry.GetProperty("height").GetInt32());
        Assert.True(geometry.GetProperty("isMaximized").GetBoolean());

        var settings = await harness.Settings.LoadAsync();
        Assert.Equal(new[] { BuiltInToolIds.Inspector }, settings.OpenBuiltInToolIds.ToArray());
        Assert.True(settings.VisibilityById[BuiltInToolIds.Inspector]);
        Assert.True(settings.WindowGeometryById.TryGetValue(BuiltInToolIds.Inspector, out var savedGeometry));
        Assert.Equal(800, savedGeometry.Width);

        var second = await Dispatch(harness, "tools.open", new { id = BuiltInToolIds.Inspector });
        Assert.True(second.Success);
        Assert.Single(harness.Session.ListWindows());
        Assert.Equal(800, second.Output.GetProperty("geometry").GetProperty("width").GetInt32());
        Assert.Equal(new[] { EditorEventTypes.ToolOpened }, second.Events.Select(e => e.Type).ToArray());
    }

    [Fact]
    public async Task ToolsCloseRemovesWindowPersistsAndEmitsOnlyToolClosed()
    {
        using var harness = new Harness();
        await harness.SaveSettingsAsync(new UserSettingsDto
        {
            OpenBuiltInToolIds = new List<string> { BuiltInToolIds.Hierarchy },
            VisibilityById = new Dictionary<string, bool> { [BuiltInToolIds.Hierarchy] = true },
        });
        await harness.Session.InitializeAsync();
        Assert.Single(harness.Session.ListWindows());

        var result = await Dispatch(harness, "tools.close", new { id = BuiltInToolIds.Hierarchy });

        Assert.True(result.Success);
        Assert.Equal(BuiltInToolIds.Hierarchy, result.Output.GetProperty("id").GetString());
        Assert.Equal(new[] { EditorEventTypes.ToolClosed }, result.Events.Select(e => e.Type).ToArray());
        Assert.Equal("tools.close", result.Events[0].Source);
        Assert.Empty(harness.Session.ListWindows());
        var settings = await harness.Settings.LoadAsync();
        Assert.Empty(settings.OpenBuiltInToolIds);
        Assert.False(settings.VisibilityById[BuiltInToolIds.Hierarchy]);
    }

    [Fact]
    public async Task ToolsCloseWhenNoWindowIsOpenDoesNotEmitToolClosed()
    {
        using var harness = new Harness();
        await harness.Session.InitializeAsync();
        harness.Session.Open(BuiltInToolIds.Hierarchy);
        var published = new List<EditorEvent>();
        using var subscription = harness.EventBus.Subscribe(published.Add);

        var first = await Dispatch(harness, "tools.close", new { id = BuiltInToolIds.Hierarchy });
        var second = await Dispatch(harness, "tools.close", new { id = BuiltInToolIds.Hierarchy });

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.Equal(new[] { EditorEventTypes.ToolClosed }, first.Events.Select(e => e.Type).ToArray());
        Assert.Empty(second.Events);
        Assert.Single(published);
    }

    [Fact]
    public async Task ToolsReloadReReadsDirectoriesDropsRemovedWindowsAndEmitsOnlyToolsReloaded()
    {
        using var harness = new Harness();
        harness.WriteTool("alpha", """
            {
              "id": "project.alpha",
              "title": "Alpha",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "right"
            }
            """);
        harness.Registry.Reload();
        await harness.SaveSettingsAsync(new UserSettingsDto
        {
            OpenBuiltInToolIds = new List<string> { BuiltInToolIds.Hierarchy },
            WindowGeometryById = new Dictionary<string, WindowGeometryDto>
            {
                [BuiltInToolIds.Hierarchy] = new WindowGeometryDto(5, 6, 700, 500),
            },
        });
        await harness.Session.InitializeAsync();
        var opened = await Dispatch(harness, "tools.open", new { id = "project.alpha" });
        Assert.True(opened.Success);
        Assert.Equal(2, harness.Session.ListWindows().Count);

        harness.RemoveTool("alpha");
        harness.WriteTool("beta", """
            {
              "id": "project.beta",
              "title": "Beta",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "right"
            }
            """);

        var result = await Dispatch(harness, "tools.reload", new { });

        Assert.True(result.Success);
        Assert.Equal(new[] { EditorEventTypes.ToolsReloaded }, result.Events.Select(e => e.Type).ToArray());
        Assert.False(harness.DirtyState.IsDirty);
        var ids = result.Output.EnumerateArray()
            .Select(manifest => manifest.GetProperty("id").GetString())
            .ToArray();
        Assert.DoesNotContain("project.alpha", ids);
        Assert.Contains("project.beta", ids);
        Assert.Contains(BuiltInToolIds.Hierarchy, ids);
        Assert.False(Find(result.Output, "project.beta").GetProperty("isOpen").GetBoolean());
        var windows = harness.Session.ListWindows();
        Assert.DoesNotContain(windows, window => window.Id == "project.alpha");
        var hierarchy = Assert.Single(windows);
        Assert.Equal(BuiltInToolIds.Hierarchy, hierarchy.Id);
        Assert.NotNull(hierarchy.Geometry);
        Assert.Equal(700, hierarchy.Geometry!.Width);
    }

    [Fact]
    public async Task ToolsHostSetSwitchesHostBumpsGenerationAndPersistsDockState()
    {
        using var harness = new Harness();
        await harness.Session.InitializeAsync();
        var opened = await Dispatch(harness, "tools.open", new { id = BuiltInToolIds.Inspector });
        Assert.True(opened.Success);
        // Docked DOM is the primary host by default for dockable tools.
        Assert.True(opened.Output.GetProperty("isDocked").GetBoolean());
        Assert.Equal("right", opened.Output.GetProperty("dock").GetString());
        var firstGeneration = opened.Output.GetProperty("generation").GetInt64();

        var docked = await Dispatch(harness, "tools.host.set", new { id = BuiltInToolIds.Inspector, docked = true, dock = "bottom" });
        Assert.True(docked.Success);
        Assert.Equal(new[] { EditorEventTypes.ToolOpened }, docked.Events.Select(e => e.Type).ToArray());
        Assert.True(docked.Output.GetProperty("isDocked").GetBoolean());
        Assert.Equal("bottom", docked.Output.GetProperty("dock").GetString());
        var dockedGeneration = docked.Output.GetProperty("generation").GetInt64();
        Assert.True(dockedGeneration > firstGeneration);

        var listed = await Dispatch(harness, "tools.list", new { });
        var inspector = Find(listed.Output, BuiltInToolIds.Inspector);
        Assert.True(inspector.GetProperty("isDocked").GetBoolean());
        Assert.Equal("bottom", inspector.GetProperty("dock").GetString());
        var settings = await harness.Settings.LoadAsync();
        Assert.Equal("docked:bottom", settings.DockStateById[BuiltInToolIds.Inspector]);

        // A late native close from the previous host still persists geometry.
        var lateGeometry = new WindowGeometryDto(44, 55, 640, 480);
        Assert.True(harness.Session.UpdateGeometry(BuiltInToolIds.Inspector, lateGeometry, firstGeneration));
        Assert.Equal(640, harness.Session.ListWindows().Single().Geometry!.Width);

        var native = await Dispatch(harness, "tools.host.set", new { id = BuiltInToolIds.Inspector, docked = false });
        Assert.True(native.Success);
        Assert.False(native.Output.GetProperty("isDocked").GetBoolean());
        Assert.Equal(640, native.Output.GetProperty("geometry").GetProperty("width").GetInt32());

        // Reopening (or restoring) the tool keeps the stored dock placement.
        var redocked = await Dispatch(harness, "tools.open", new { id = BuiltInToolIds.Inspector, docked = true });
        Assert.True(redocked.Success);
        Assert.Equal("bottom", redocked.Output.GetProperty("dock").GetString());

        // Closing and reopening a tool remembers its last dock placement.
        var closed = await Dispatch(harness, "tools.close", new { id = BuiltInToolIds.Inspector });
        Assert.True(closed.Success);
        var reopened = await Dispatch(harness, "tools.open", new { id = BuiltInToolIds.Inspector });
        Assert.True(reopened.Success);
        Assert.True(reopened.Output.GetProperty("isDocked").GetBoolean());
        Assert.Equal("bottom", reopened.Output.GetProperty("dock").GetString());
    }

    [Theory]
    [InlineData("tools.open")]
    [InlineData("tools.close")]
    public async Task UnknownToolIdsFailThroughDispatcher(string commandId)
    {
        using var harness = new Harness();
        await harness.Session.InitializeAsync();

        var result = await Dispatch(harness, commandId, new { id = "missing.tool" });

        Assert.False(result.Success);
        Assert.Equal("CommandFailed", result.Error);
        Assert.Equal(new[] { EditorEventTypes.CommandFailed }, result.Events.Select(e => e.Type).ToArray());
        Assert.Contains("missing.tool", result.Events[0].Payload.GetProperty("message").GetString());
        Assert.Empty(harness.Session.ListWindows());
    }

    [Theory]
    [InlineData("tools.list")]
    [InlineData("tools.open")]
    [InlineData("tools.close")]
    [InlineData("tools.reload")]
    [InlineData("tools.create")]
    public async Task ToolCommandsAreNonUndoableAndNeverMarkSceneDirty(string commandId)
    {
        using var harness = new Harness();
        await harness.Session.InitializeAsync();
        var descriptions = await harness.Catalog.DescribeAsync();
        var toolDescriptions = descriptions.Where(d => d.Id.StartsWith("tools.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(6, toolDescriptions.Length);
        Assert.All(toolDescriptions, description =>
        {
            Assert.False(description.Undoable);
            Assert.False(description.MutatesScene);
        });

        var result = await Dispatch(harness, commandId, InputFor(commandId));

        Assert.True(result.Success);
        Assert.DoesNotContain(result.Events, e => e.Type == EditorEventTypes.DirtyStateChanged);
        Assert.False(harness.DirtyState.IsDirty);
        Assert.False(harness.UndoStack.CanUndo);
    }

    private static object InputFor(string commandId)
        => commandId switch
        {
            "tools.open" => new { id = BuiltInToolIds.Hierarchy },
            "tools.close" => new { id = BuiltInToolIds.Hierarchy },
            "tools.create" => new { id = "project-wizard", title = "Wizard" },
            _ => new { },
        };

    private static Task<CommandResult> Dispatch(Harness harness, string id, object input)
        => harness.Dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static JsonElement Find(JsonElement manifests, string id)
        => manifests.EnumerateArray().Single(manifest =>
            string.Equals(manifest.GetProperty("id").GetString(), id, StringComparison.Ordinal));

    private sealed class Harness : IDisposable
    {
        public Harness()
        {
            Root = Path.Combine(Path.GetTempPath(), $"t2d-tools-commands-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
            Settings = new UserSettingsService(Path.Combine(Root, "settings.json"));
            EventBus = new EventBus();
            Registry = new ToolRegistry(BuiltInToolManifests.All, new[] { Root });
            Session = new ToolSession(Registry, Settings, EventBus);
            Catalog = new CommandCatalog();
            ToolCommands.Register(Catalog, Registry, Session);
            DirtyState = new DirtyState(EventBus);
            UndoStack = new UndoStack();
            Dispatcher = new CommandDispatcher(Catalog, EventBus, DirtyState, UndoStack);
        }

        public string Root { get; }

        public UserSettingsService Settings { get; }

        public EventBus EventBus { get; }

        public ToolRegistry Registry { get; }

        public ToolSession Session { get; }

        public CommandCatalog Catalog { get; }

        public DirtyState DirtyState { get; }

        public UndoStack UndoStack { get; }

        public CommandDispatcher Dispatcher { get; }

        public Task SaveSettingsAsync(UserSettingsDto settings) => Settings.SaveAsync(settings);

        public void WriteTool(string directoryName, string json)
        {
            var directory = Path.Combine(Root, directoryName);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tool.json"), json);
        }

        public void RemoveTool(string directoryName)
        {
            var directory = Path.Combine(Root, directoryName);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
