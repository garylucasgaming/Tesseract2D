using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Xunit;

namespace Editor.Backend.Tests;

public class ToolCreationServiceTests
{
    [Fact]
    public void CreateWritesManifestReadmeAndReloadsRegistry()
    {
        using var root = new TempToolsRoot();
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });
        var service = new ToolCreationService(registry);

        var manifest = service.Create(new CreateToolRequest
        {
            Id = "wizard-sample",
            Title = "  Wizard Sample  ",
            Icon = "wizard-sample",
            Menu = "Wizards",
            Dock = "left",
            Surface = "declarative",
            Views = new List<ToolViewDto>
            {
                new() { Kind = "button", Label = "Run", Command = "wizard.run" },
                new() { Kind = "status", Label = "Ready" },
            },
            DefaultVisible = true,
            DefaultGeometry = new WindowGeometryDto(10, 20, 640, 480),
        });

        var directory = Path.Combine(root.Root, "wizard-sample");
        Assert.True(File.Exists(Path.Combine(directory, "tool.json")));
        Assert.True(File.Exists(Path.Combine(directory, "README.md")));
        Assert.Contains("REAL_TOOL_BODIES", File.ReadAllText(Path.Combine(directory, "README.md")));

        Assert.Equal("wizard-sample", manifest.Id);
        Assert.Equal("Wizard Sample", manifest.Title);
        Assert.Equal("declarative", manifest.Surface);
        Assert.Equal("left", manifest.Dock);
        Assert.Equal(1, manifest.ApiVersion);
        Assert.Equal(new[] { "button", "status" }, manifest.Views.Select(view => view.Kind).ToArray());
        Assert.True(manifest.DefaultVisible);
        Assert.Equal(640, manifest.DefaultGeometry!.Width);

        // The registry reloaded as part of the create; no tools.reload needed.
        Assert.True(registry.TryGet("wizard-sample", out var published));
        Assert.Equal("Wizard Sample", published.Title);
        Assert.Equal(5, registry.Manifests.Count);
    }

    [Fact]
    public void CreateRejectsDuplicateProjectIdAndWritesNothing()
    {
        using var root = new TempToolsRoot();
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });
        var service = new ToolCreationService(registry);
        service.Create(new CreateToolRequest { Id = "wizard-dupe", Title = "First" });
        var before = registry.Manifests.Select(m => m.Id).ToArray();

        var exception = Assert.Throws<InvalidOperationException>(
            () => service.Create(new CreateToolRequest { Id = "wizard-dupe", Title = "Second" }));

        Assert.Contains("already exists", exception.Message);
        Assert.Equal(before, registry.Manifests.Select(m => m.Id).ToArray());
        Assert.Single(Directory.GetDirectories(root.Root));
    }

    [Theory]
    [InlineData("Bad Id")]
    [InlineData("under_score")]
    [InlineData("Mixed-Case")]
    [InlineData("dot.separated")]
    public void CreateRejectsIdsOutsideTheSlugCharacterSet(string id)
    {
        using var root = new TempToolsRoot();
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });
        var service = new ToolCreationService(registry);

        var exception = Assert.Throws<InvalidOperationException>(
            () => service.Create(new CreateToolRequest { Id = id, Title = "Any" }));

        Assert.Contains("[a-z0-9-]", exception.Message);
        Assert.False(registry.TryGet(id, out _));
        Assert.Empty(Directory.GetDirectories(root.Root));
    }

    [Fact]
    public void CreateRejectsUnsupportedViewKind()
    {
        using var root = new TempToolsRoot();
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });
        var service = new ToolCreationService(registry);

        var exception = Assert.Throws<InvalidOperationException>(
            () => service.Create(new CreateToolRequest
            {
                Id = "wizard-views",
                Title = "Views",
                Views = new List<ToolViewDto> { new() { Kind = "grid" } },
            }));

        Assert.Contains("views[0].kind 'grid' is not supported", exception.Message);
        Assert.Empty(Directory.GetDirectories(root.Root));
    }

    [Fact]
    public void CreateRejectsBuiltInIdReuse()
    {
        using var root = new TempToolsRoot();
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });
        var service = new ToolCreationService(registry);

        var exception = Assert.Throws<InvalidOperationException>(
            () => service.Create(new CreateToolRequest { Id = BuiltInToolIds.Hierarchy, Title = "Hijack" }));

        Assert.Contains("Built-in tool id 'hierarchy' cannot be reused", exception.Message);
        Assert.True(registry.TryGet(BuiltInToolIds.Hierarchy, out var hierarchy));
        Assert.Equal("Hierarchy", hierarchy.Title);
        Assert.Empty(Directory.GetDirectories(root.Root));
    }

    [Fact]
    public void CreateWithUnwritableToolsRootThrowsAndLeavesRegistryUntouched()
    {
        using var root = new TempToolsRoot();
        // A file occupying the tools root path makes every directory creation fail.
        var blockedRoot = Path.Combine(root.Root, "blocked");
        File.WriteAllText(blockedRoot, "not a directory");
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { blockedRoot });
        var service = new ToolCreationService(registry);
        var before = registry.Manifests.Select(m => m.Id).ToArray();

        Assert.ThrowsAny<Exception>(
            () => service.Create(new CreateToolRequest { Id = "wizard-blocked", Title = "Blocked" }));

        Assert.Equal(before, registry.Manifests.Select(m => m.Id).ToArray());
        Assert.False(registry.TryGet("wizard-blocked", out _));
        Assert.True(File.Exists(blockedRoot));
    }

    [Fact]
    public void CreateRejectsReactSurfaceWithInlineViews()
    {
        using var root = new TempToolsRoot();
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });
        var service = new ToolCreationService(registry);

        var exception = Assert.Throws<InvalidOperationException>(
            () => service.Create(new CreateToolRequest
            {
                Id = "wizard-react",
                Title = "React",
                Surface = "react",
                Views = new List<ToolViewDto> { new() { Kind = "list" } },
            }));

        Assert.Contains("views are only supported for the declarative surface", exception.Message);
        Assert.Empty(Directory.GetDirectories(root.Root));
    }

    [Fact]
    public void CreateRejectsBlankTitle()
    {
        using var root = new TempToolsRoot();
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });
        var service = new ToolCreationService(registry);

        var exception = Assert.Throws<InvalidOperationException>(
            () => service.Create(new CreateToolRequest { Id = "wizard-blank", Title = "   " }));

        Assert.Contains("title must be a non-blank string", exception.Message);
        Assert.Empty(Directory.GetDirectories(root.Root));
    }

    [Fact]
    public void CreateWithoutProjectToolsDirectoryFailsBeforeWriting()
    {
        var registry = new ToolRegistry(BuiltInToolManifests.All, Array.Empty<string>());
        var service = new ToolCreationService(registry);

        var exception = Assert.Throws<InvalidOperationException>(
            () => service.Create(new CreateToolRequest { Id = "wizard-orphan", Title = "Orphan" }));

        Assert.Contains("No project tools directory is configured", exception.Message);
        Assert.Empty(registry.ProjectDirectories);
    }

    [Fact]
    public async Task ToolsCreateDispatchEmitsToolManifestsChangedAndReloadsRegistry()
    {
        using var harness = new Harness();
        await harness.Session.InitializeAsync();
        var published = new List<EditorEvent>();
        using var subscription = harness.EventBus.Subscribe(published.Add);

        var result = await Dispatch(harness, "tools.create", new
        {
            id = "wizard-dispatch",
            title = "Dispatched Wizard",
            surface = "declarative",
            dock = "bottom",
            views = new[] { new { kind = "button", label = "Go", command = "wizard.go" } },
        });

        Assert.True(result.Success);
        Assert.Equal(new[] { EditorEventTypes.ToolManifestsChanged }, result.Events.Select(e => e.Type).ToArray());
        Assert.Contains(published, e => e.Type == EditorEventTypes.ToolManifestsChanged);
        Assert.True(harness.Registry.TryGet("wizard-dispatch", out var manifest));
        Assert.Equal("Dispatched Wizard", manifest.Title);
        Assert.Equal("bottom", manifest.Dock);

        // The created tool is immediately openable and lists in tools.list.
        var open = await Dispatch(harness, "tools.open", new { id = "wizard-dispatch" });
        Assert.True(open.Success, open.Error);
        var list = await Dispatch(harness, "tools.list", new { });
        Assert.Contains(
            list.Output.EnumerateArray(),
            entry => entry.GetProperty("id").GetString() == "wizard-dispatch");
    }

    [Fact]
    public void SetProjectDirectoriesEmptyResetsRegistryToBuiltInsOnly()
    {
        using var root = new TempToolsRoot();
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });
        new ToolCreationService(registry).Create(
            new CreateToolRequest { Id = "wizard-reset", Title = "Reset Me" });
        Assert.True(registry.TryGet("wizard-reset", out _));

        registry.SetProjectDirectories(Array.Empty<string>());

        Assert.Empty(registry.ProjectDirectories);
        Assert.False(registry.TryGet("wizard-reset", out _));
        Assert.Equal(BuiltInToolManifests.All.Select(m => m.Id), registry.Manifests.Select(m => m.Id));
        Assert.Equal(
            BuiltInToolManifests.All.Select(m => m.Id),
            registry.BuiltInIds);
    }

    private static Task<CommandResult> Dispatch(Harness harness, string id, object input)
        => harness.Dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private sealed class TempToolsRoot : IDisposable
    {
        public TempToolsRoot()
        {
            Root = Path.Combine(Path.GetTempPath(), $"t2d-tool-create-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    private sealed class Harness : IDisposable
    {
        public Harness()
        {
            Root = Path.Combine(Path.GetTempPath(), $"t2d-tool-create-cmd-{Guid.NewGuid():N}");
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

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
