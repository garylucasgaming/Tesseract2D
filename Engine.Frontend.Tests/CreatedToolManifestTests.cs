using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// A tool the wizard creates must satisfy the same manifest-load contract the
/// built-ins follow: the service writes tool.json with the same serializer
/// surface the loader reads, so every created manifest round-trips cleanly
/// through <see cref="ToolManifestLoader"/>.
/// </summary>
public class CreatedToolManifestTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), $"t2d-created-manifests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void CreatedDeclarativeManifestLoadsCleanlyThroughTheNormalLoadPath()
    {
        var (registry, service) = CreateService();
        var created = service.Create(new CreateToolRequest
        {
            Id = "wizard-contract",
            Title = "Wizard Contract",
            Icon = "wizard-contract",
            Menu = "Wizards",
            Dock = "left",
            Surface = "declarative",
            Views = new List<ToolViewDto>
            {
                new() { Kind = "button", Label = "Run", Command = "wizard.run" },
                new() { Kind = "list", Source = "wizard.items" },
                new() { Kind = "keyValueGrid", Source = "wizard.properties" },
                new() { Kind = "form" },
                new() { Kind = "status", Label = "Ready" },
            },
            DefaultVisible = true,
            DefaultGeometry = new WindowGeometryDto(24, 48, 800, 600),
        });

        var toolJsonPath = Path.Combine(_root, "wizard-contract", "tool.json");
        Assert.True(File.Exists(toolJsonPath));
        var loaded = ToolManifestLoader.LoadFile(toolJsonPath);

        Assert.Equal(created.Id, loaded.Id);
        Assert.Equal(created.Title, loaded.Title);
        Assert.Equal(created.ApiVersion, loaded.ApiVersion);
        Assert.Equal(created.Surface, loaded.Surface);
        Assert.Equal(created.Dock, loaded.Dock);
        Assert.Equal(created.Icon, loaded.Icon);
        Assert.Equal(created.Menu, loaded.Menu);
        Assert.True(loaded.DefaultVisible);
        Assert.Equal(new WindowGeometryDto(24, 48, 800, 600), loaded.DefaultGeometry);
        Assert.Equal(
            new[] { "button", "list", "keyValueGrid", "form", "status" },
            loaded.Views.Select(view => view.Kind).ToArray());
        Assert.Equal("Run", loaded.Views.Single(view => view.Kind == "button").Label);
        Assert.Equal("wizard.run", loaded.Views.Single(view => view.Kind == "button").Command);
        Assert.Equal("General", loaded.Category);
        Assert.Empty(loaded.Commands);
        Assert.Empty(loaded.Events);
        Assert.Empty(loaded.Permissions);
        Assert.Null(loaded.PinOrder);
        Assert.Empty(loaded.ContributedCommands);

        // The reload published by the service exposes the same manifest the
        // loader returns for the file on disk.
        Assert.True(registry.TryGet("wizard-contract", out var published));
        Assert.Equal(loaded.Title, published.Title);
        Assert.Equal(loaded.Dock, published.Dock);
    }

    [Fact]
    public void CreatedReactManifestLoadsCleanlyWithoutViews()
    {
        var (_, service) = CreateService();

        service.Create(new CreateToolRequest
        {
            Id = "wizard-react",
            Title = "Wizard React",
            Surface = "react",
            Dock = "right",
            DefaultGeometry = new WindowGeometryDto(0, 0, 480, 320, true),
        });

        var loaded = ToolManifestLoader.LoadFile(Path.Combine(_root, "wizard-react", "tool.json"));

        Assert.Equal("react", loaded.Surface);
        Assert.Equal("right", loaded.Dock);
        Assert.Empty(loaded.Views);
        Assert.Equal("Wizard React", loaded.Title);
        Assert.False(loaded.DefaultVisible);
        Assert.Equal(new WindowGeometryDto(0, 0, 480, 320, true), loaded.DefaultGeometry);
    }

    private (ToolRegistry Registry, ToolCreationService Service) CreateService()
    {
        Directory.CreateDirectory(_root);
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { _root });
        return (registry, new ToolCreationService(registry));
    }
}
