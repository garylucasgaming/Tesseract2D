using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Xunit;

namespace Editor.Backend.Tests;

public class ToolRegistryTests
{
    private static readonly HashSet<string> SupportedViewKinds = new(StringComparer.Ordinal)
    {
        "button", "list", "form", "keyValueGrid", "status",
    };

    [Fact]
    public void BuiltInManifestsExposeExactlyFourIdsWithSupportedSurfacesDocksAndViews()
    {
        var manifests = BuiltInToolManifests.All;

        Assert.Equal(new[] { "hierarchy", "inspector", "files", "console" }, manifests.Select(m => m.Id).ToArray());
        Assert.All(manifests, m =>
        {
            Assert.Equal("declarative", m.Surface);
            Assert.Equal(1, m.ApiVersion);
            Assert.NotEmpty(m.Views);
            Assert.All(m.Views, view => Assert.Contains(view.Kind, SupportedViewKinds));
        });

        Assert.Equal("left", manifests.Single(m => m.Id == "hierarchy").Dock);
        Assert.Equal("right", manifests.Single(m => m.Id == "inspector").Dock);
        Assert.Equal("left", manifests.Single(m => m.Id == "files").Dock);
        Assert.Equal("bottom", manifests.Single(m => m.Id == "console").Dock);
        Assert.Contains(EditorEventTypes.LogEntryReceived, manifests.Single(m => m.Id == "console").Events);
    }

    [Fact]
    public void HierarchyManifestDeclaresSceneCommandsEventsAndPermissions()
    {
        var hierarchy = BuiltInToolManifests.All.Single(m => m.Id == BuiltInToolIds.Hierarchy);

        Assert.Equal(
            new[] { "hierarchy.refresh", "selection.set", "scene.list", "scene.activate" },
            hierarchy.Commands);
        Assert.Equal(
            new[] { "SceneHierarchyChanged", "SelectionChanged", "ActiveSceneChanged" },
            hierarchy.Events);
        Assert.Equal(
            new[] { "scene:read", "selection:read", "scene:write", "selection:write" },
            hierarchy.Permissions);
    }

    [Fact]
    public void ProjectLocalManifestOverridesBuiltInWithoutAddingDuplicateEntry()
    {
        using var root = new TempToolRoot();
        root.WriteTool("override", """
            {
              "id": "hierarchy",
              "title": "Project Hierarchy",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "left"
            }
            """);
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });

        Assert.Equal(4, registry.Manifests.Count);
        Assert.True(registry.TryGet("hierarchy", out var manifest));
        Assert.Equal("Project Hierarchy", manifest.Title);
        Assert.Equal("Inspector", registry.Manifests.Single(m => m.Id == "inspector").Title);
    }

    [Fact]
    public void ReloadWithDuplicateProjectIdsThrowsAndKeepsPreviousManifests()
    {
        using var root = new TempToolRoot();
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });
        var before = registry.Manifests.Select(m => m.Title).ToArray();
        const string toolJson = """
            {
              "id": "duplicate.tool",
              "title": "Duplicate",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "right"
            }
            """;
        root.WriteTool("first", toolJson);
        root.WriteTool("second", toolJson);

        var exception = Assert.Throws<InvalidOperationException>(() => registry.Reload());

        Assert.Contains("duplicate.tool", exception.Message);
        Assert.Equal(before, registry.Manifests.Select(m => m.Title).ToArray());
    }

    [Fact]
    public async Task ContributedCommandsArePreservedButNeverRegisteredAsBackendCommands()
    {
        using var root = new TempToolRoot();
        root.WriteTool("contrib", """
            {
              "id": "sample.contrib",
              "title": "Sample Contrib",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "right",
              "contributes": {
                "commands": [
                  {
                    "id": "sample.count-items",
                    "commandApiVersion": 1,
                    "handler": "./commands/count-items.dll",
                    "input": { "type": "object" },
                    "emits": [],
                    "permissions": []
                  }
                ]
              }
            }
            """);
        var registry = new ToolRegistry(BuiltInToolManifests.All, new[] { root.Root });
        var settings = new UserSettingsService(Path.Combine(root.Root, "settings.json"));
        var eventBus = new EventBus();
        var session = new ToolSession(registry, settings, eventBus);
        var catalog = new CommandCatalog();
        ToolCommands.Register(catalog, registry, session);

        Assert.True(registry.TryGet("sample.contrib", out var manifest));
        Assert.Single(manifest.ContributedCommands);

        var descriptions = await catalog.DescribeAsync();
        var ids = descriptions.Select(d => d.Id).ToArray();
        Assert.Equal(4, ids.Length);
        Assert.DoesNotContain("sample.count-items", ids);
        Assert.All(ids, id => Assert.StartsWith("tools.", id));
    }

    private sealed class TempToolRoot : IDisposable
    {
        public TempToolRoot()
        {
            Root = Path.Combine(Path.GetTempPath(), $"t2d-registry-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void WriteTool(string directoryName, string json)
        {
            var directory = Path.Combine(Root, directoryName);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tool.json"), json);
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
