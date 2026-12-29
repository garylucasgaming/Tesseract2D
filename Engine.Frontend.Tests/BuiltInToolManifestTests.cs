using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Settings;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Tools;
using Engine.Frontend.Host;
using Xunit;

namespace Engine.Frontend.Tests;

public class BuiltInToolManifestTests
{
    private static readonly string[] BuiltInIds =
    {
        "hierarchy", "database", "tilemap", "inspector", "console", "input-actions", "assets",
        "preferences", "sprite-editor", "scripts", "managers-systems", "build", "ai-setup",
        "curve-editor",
        "timeline-editor", "noise-editor", "dialogue-editor", "animation-tree",
        "juicefx", "tool-wizard", "scene-graph", "profiler", "test-runner",
        "chiptune", "mixer", "project-settings", "pixel-art", "particles",
        "multiplayer-test", "multiplayer-settings",
    };

    [Fact]
    public void InputActionsIdIsStableBuiltIn()
    {
        Assert.Equal("input-actions", BuiltInToolIds.InputActions);
        Assert.Contains(BuiltInToolIds.InputActions, BuiltInToolIds.All);
        Assert.Contains(BuiltInToolIds.InputActions, BuiltInIds);
    }

    [Fact]
    public void ToolWizardIsANonVisibleReactBuiltInWithoutViews()
    {
        // The Create Tool wizard is a built-in tool window (opened from the
        // shell's New Tool button), not a modal; it must never be part of the
        // default workspace and has no declarative views.
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, "tool-wizard", "tool.json"));

        Assert.Equal(BuiltInToolIds.ToolWizard, manifest.Id);
        Assert.Equal("react", manifest.Surface);
        Assert.Empty(manifest.Views);
        Assert.False(manifest.DefaultVisible);
        Assert.Contains(manifest.Dock, new[] { "left", "right", "top", "bottom", "center" });
    }

    [Theory]
    [InlineData("hierarchy")]
    [InlineData("database")]
    [InlineData("tilemap")]
    [InlineData("inspector")]
    [InlineData("console")]
    [InlineData("input-actions")]
    [InlineData("assets")]
    [InlineData("preferences")]
    [InlineData("scripts")]
    [InlineData("managers-systems")]
    [InlineData("build")]
    [InlineData("ai-setup")]
    [InlineData("curve-editor")]
    [InlineData("timeline-editor")]
    [InlineData("tool-wizard")]
    [InlineData("project-settings")]
    [InlineData("pixel-art")]
    public void BuiltInManifestLoadsWithValidApiVersion(string id)
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, id, "tool.json"));

        Assert.Equal(id, manifest.Id);
        Assert.Equal(1, manifest.ApiVersion);
        Assert.False(string.IsNullOrWhiteSpace(manifest.Title));
        Assert.Contains(manifest.Surface, new[] { "declarative", "react" });
        Assert.Contains(manifest.Dock, new[] { "left", "right", "top", "bottom", "center" });
    }

    [Theory]
    [InlineData("hierarchy", 320, 720)]
    [InlineData("inspector", 320, 720)]
    [InlineData("tilemap", 320, 720)]
    [InlineData("console", 720, 360)]
    [InlineData("assets", 900, 520)]
    [InlineData("database", 900, 520)]
    [InlineData("sprite-editor", 900, 520)]
    [InlineData("scripts", 680, 440)]
    [InlineData("managers-systems", 720, 560)]
    [InlineData("build", 560, 420)]
    [InlineData("input-actions", 720, 520)]
    [InlineData("curve-editor", 860, 520)]
    [InlineData("timeline-editor", 900, 560)]
    [InlineData("noise-editor", 960, 600)]
    [InlineData("juicefx", 1100, 640)]
    [InlineData("chiptune", 960, 600)]
    [InlineData("mixer", 860, 560)]
    [InlineData("project-settings", 760, 640)]
    [InlineData("pixel-art", 1000, 640)]
    [InlineData("particles", 900, 560)]
    public void SizedBuiltInsDeclareTheirPracticalDefaultGeometry(string id, int width, int height)
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, id, "tool.json"));

        Assert.Equal(new WindowGeometryDto(0, 0, width, height), manifest.DefaultGeometry);
    }

    [Fact]
    public void InputActionsHasUsableGeometryAndMinimumSize()
    {
        // input-actions used to ship with no default geometry, so its window
        // opened at OS-default size (1440x759 in practice) and gave the shell
        // no minimum-size floor. It now declares the same practical footprint
        // as the other center-docked tools.
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, "input-actions", "tool.json"));

        Assert.Equal(480, manifest.MinWidth);
        Assert.Equal(320, manifest.MinHeight);
        Assert.True(manifest.DefaultGeometry!.Width >= manifest.MinWidth);
        Assert.True(manifest.DefaultGeometry.Height >= manifest.MinHeight);
    }

    [Fact]
    public void DatabaseHasUsableGeometry()
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, "database", "tool.json"));

        Assert.Equal(new WindowGeometryDto(0, 0, 900, 520), manifest.DefaultGeometry);
        Assert.Equal(720, manifest.MinWidth);
        Assert.Equal(420, manifest.MinHeight);
        Assert.True(manifest.DefaultGeometry!.Width >= manifest.MinWidth);
        Assert.True(manifest.DefaultGeometry.Height >= manifest.MinHeight);
    }

    [Fact]
    public async Task DatabaseManifestPermissionsMatchItsDeclaredCommands()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, "database", "tool.json"));
        var described = await host.Catalog.DescribeAsync();
        var expected = described
            .Where(item => manifest.Commands.Contains(item.Id, StringComparer.Ordinal))
            .SelectMany(item => item.Permissions)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(expected);
        Assert.Equal(
            expected.OrderBy(permission => permission, StringComparer.Ordinal),
            manifest.Permissions.OrderBy(permission => permission, StringComparer.Ordinal));
    }

    [Fact]
    public async Task HierarchyManifestPermissionsMatchItsDeclaredCommands()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, "hierarchy", "tool.json"));
        var described = await host.Catalog.DescribeAsync();
        var expected = described
            .Where(item => manifest.Commands.Contains(item.Id, StringComparer.Ordinal))
            .SelectMany(item => item.Permissions)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(expected);
        Assert.Equal(
            expected.OrderBy(permission => permission, StringComparer.Ordinal),
            manifest.Permissions.OrderBy(permission => permission, StringComparer.Ordinal));
    }

    [Fact]
    public async Task SceneGraphManifestPermissionsMatchItsDeclaredCommands()
    {
        // Same gate as database/hierarchy: the manifest's permission set must be
        // exactly the union of the declared commands' backend permissions. Note
        // this tool declares scene.list (scene:read) but NOT hierarchy.refresh,
        // so selection:read must not appear here.
        using var host = new EditorBackendHost(SettingsPath());
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, "scene-graph", "tool.json"));
        var described = await host.Catalog.DescribeAsync();
        var expected = described
            .Where(item => manifest.Commands.Contains(item.Id, StringComparer.Ordinal))
            .SelectMany(item => item.Permissions)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(expected);
        Assert.Equal(
            expected.OrderBy(permission => permission, StringComparer.Ordinal),
            manifest.Permissions.OrderBy(permission => permission, StringComparer.Ordinal));
    }

    [Fact]
    public void BuiltInsDeclareOnlyCommandsPresentInCommandDescribe()
    {
        using var host = new EditorBackendHost(SettingsPath());
        var available = host.RegisteredCommandIds.ToHashSet(StringComparer.Ordinal);

        foreach (var manifest in LoadBuiltIns())
        {
            foreach (var command in manifest.Commands)
            {
                Assert.Contains(command, available);
            }

            foreach (var command in manifest.Views.Select(view => view.Command)
                         .Where(command => !string.IsNullOrWhiteSpace(command)))
            {
                Assert.Contains(command!, manifest.Commands);
            }
        }
    }

    [Theory]
    [InlineData("hierarchy")]
    public void DeclarativeBuiltInsDeclareViewsInToolJson(string id)
    {
        var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, id, "tool.json"));

        Assert.Equal("declarative", manifest.Surface);
        var kinds = manifest.Views.Select(view => view.Kind).ToArray();
        Assert.Contains("list", kinds);
        Assert.Contains("button", kinds);
        Assert.Contains("status", kinds);
        Assert.All(manifest.Views, view => Assert.False(string.IsNullOrWhiteSpace(view.Kind)));
    }

    [Fact]
    public void ProjectLocalManifestOverridesBuiltInById()
    {
        using var temp = new TempToolDirectory();
        var overrideDirectory = Path.Combine(temp.Root, "hierarchy");
        Directory.CreateDirectory(overrideDirectory);
        File.WriteAllText(Path.Combine(overrideDirectory, "tool.json"), """
            {
              "id": "hierarchy",
              "title": "Project Hierarchy",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "left",
              "commands": ["scene.list"],
              "events": ["ActiveSceneChanged"]
            }
            """);

        var registry = new ToolRegistry(LoadBuiltIns(), new[] { temp.Root });

        var hierarchy = Assert.Single(registry.Manifests, manifest => manifest.Id == "hierarchy");
        Assert.Equal("Project Hierarchy", hierarchy.Title);
        Assert.Equal(new[] { "scene.list" }, hierarchy.Commands.ToArray());
        Assert.Equal(BuiltInIds.Length, registry.Manifests.Count);
    }

    [Fact]
    public void BuiltInReadmesListTheirCommandsAndEvents()
    {
        foreach (var id in BuiltInIds)
        {
            var manifest = ToolManifestLoader.LoadFile(Path.Combine(BuiltInDirectory, id, "tool.json"));
            var readme = File.ReadAllText(Path.Combine(BuiltInDirectory, id, "README.md"));

            foreach (var command in manifest.Commands)
            {
                Assert.Contains(command, readme, StringComparison.Ordinal);
            }

            foreach (var editorEvent in manifest.Events)
            {
                Assert.Contains(editorEvent, readme, StringComparison.Ordinal);
            }

            Assert.Contains("tool.json", readme, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("copy", readme, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Tier3ContributionIsListedUnavailableAndLoadsNoHandlerAssembly()
    {
        using var temp = new TempToolDirectory();
        var toolDirectory = Path.Combine(temp.Root, "sample.tier3");
        Directory.CreateDirectory(Path.Combine(toolDirectory, "commands"));

        // Copy a real managed assembly to the declared handler path. A loader that tried
        // to honor the declaration would put this assembly name in the loaded set.
        var candidate = Directory.GetFiles(AppContext.BaseDirectory, "*.dll")
            .First(path => !AppDomain.CurrentDomain.GetAssemblies()
                .Any(assembly => string.Equals(
                    assembly.GetName().Name,
                    Path.GetFileNameWithoutExtension(path),
                    StringComparison.OrdinalIgnoreCase)));
        var fileName = Path.GetFileName(candidate);
        var handlerName = Path.GetFileNameWithoutExtension(fileName);
        File.Copy(candidate, Path.Combine(toolDirectory, "commands", fileName));
        File.WriteAllText(Path.Combine(toolDirectory, "tool.json"), $$"""
            {
              "id": "sample.tier3",
              "title": "Tier 3 Sample",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "right",
              "commands": [],
              "events": ["CommandFailed"],
              "contributes": {
                "commands": [
                  {
                    "id": "sample.tier3.count",
                    "commandApiVersion": 1,
                    "handler": "./commands/{{fileName}}",
                    "input": { "type": "object" },
                    "emits": ["SampleDataChanged"],
                    "permissions": ["tools:read"]
                  }
                ]
              }
            }
            """);

        var registry = new ToolRegistry(Array.Empty<ToolManifestDto>(), new[] { temp.Root });
        var manifest = Assert.Single(registry.Manifests);
        var contributed = Assert.Single(manifest.ContributedCommands);
        Assert.Equal("sample.tier3.count", contributed.Id);
        Assert.Equal(1, contributed.CommandApiVersion);
        Assert.Equal($"./commands/{fileName}", contributed.Handler);

        var catalog = new CommandCatalog();
        var eventBus = new EventBus();
        var dispatcher = new CommandDispatcher(
            catalog, eventBus, new DirtyState(eventBus), new UndoStack(), registry);
        var result = await dispatcher.DispatchAsync(
            new CommandRequest("command.describe", JsonSerializer.SerializeToElement(new { })));

        Assert.True(result.Success);
        var entry = Assert.Single(result.Output.EnumerateArray(),
            description => description.GetProperty("id").GetString() == "sample.tier3.count");
        Assert.False(entry.GetProperty("available").GetBoolean());
        Assert.Equal("Tier3HandlerUnavailable", entry.GetProperty("unavailableReason").GetString());
        Assert.Equal($"./commands/{fileName}", entry.GetProperty("handler").GetString());
        Assert.DoesNotContain(handlerName,
            AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetName().Name));
    }

    [Fact]
    public void EveryBuiltInDeclaresAPaletteCategory()
    {
        foreach (var manifest in LoadBuiltIns())
        {
            Assert.False(
                string.IsNullOrWhiteSpace(manifest.Category),
                $"'{manifest.Id}' must declare a category in tool.json.");
        }
    }

    [Fact]
    public void ExactlySixBuiltInsCarryPinOrderOneThroughSix()
    {
        var manifests = LoadBuiltIns();
        var pinned = manifests
            .Where(manifest => manifest.PinOrder is not null)
            .OrderBy(manifest => manifest.PinOrder)
            .ToArray();

        Assert.Equal(6, pinned.Length);
        Assert.Equal(
            new[] { "assets", "console", "hierarchy", "inspector", "scripts", "database" },
            pinned.Select(manifest => manifest.Id).ToArray());
        Assert.Equal(Enumerable.Range(1, 6), pinned.Select(manifest => manifest.PinOrder!.Value));
    }

    [Fact]
    public void PinnedToolsUsePlannedCategories()
    {
        var expected = new Dictionary<string, string>
        {
            ["assets"] = "Content",
            ["sprite-editor"] = "Content",
            ["tilemap"] = "Content",
            ["database"] = "Content",
            ["input-actions"] = "Content",
            ["curve-editor"] = "Graph",
            ["noise-editor"] = "Graph",
            ["timeline-editor"] = "Graph",
            ["animation-tree"] = "Graph",
            ["dialogue-editor"] = "Graph",
            ["hierarchy"] = "Systems",
            ["inspector"] = "Systems",
            ["managers-systems"] = "Systems",
            ["scripts"] = "Systems",
            ["console"] = "Systems",
            ["profiler"] = "Debugging",
            ["test-runner"] = "Debugging",
            ["preferences"] = "Utilities",
            ["build"] = "Utilities",
            ["ai-setup"] = "Utilities",
            ["project-settings"] = "Utilities",
            ["tool-wizard"] = "Utilities",
            ["juicefx"] = "Graph",
            ["scene-graph"] = "Graph",
            ["chiptune"] = "Content",
            ["mixer"] = "Content",
            ["pixel-art"] = "Content",
            ["particles"] = "Content",
            ["multiplayer-test"] = "Utilities",
            ["multiplayer-settings"] = "Utilities",
        };

        foreach (var manifest in LoadBuiltIns())
        {
            Assert.True(expected.TryGetValue(manifest.Id, out var category), $"Unknown built-in '{manifest.Id}'.");
            Assert.Equal(category, manifest.Category);
        }
    }

    private static string BuiltInDirectory
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            return Path.Combine(root!.FullName, "Engine.Frontend", "tools", "builtins");
        }
    }

    private static IReadOnlyList<ToolManifestDto> LoadBuiltIns()
    {
        var directory = BuiltInDirectory;
        Assert.True(Directory.Exists(directory), $"Missing built-in tool directory: {directory}");
        return ToolManifestLoader.LoadDirectory(directory);
    }

    private static string SettingsPath()
        => Path.Combine(Path.GetTempPath(), $"t2d-builtin-manifests-{Guid.NewGuid():N}", "settings.json");

    private sealed class TempToolDirectory : IDisposable
    {
        public TempToolDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), $"t2d-builtin-override-{Guid.NewGuid():N}");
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
}
