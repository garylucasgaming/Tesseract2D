using System.Reflection;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the Alpha decision that Assets is the only file/browser tool: the
/// legacy project tool must disappear from ids, routing, bundle, styles, and
/// persisted user settings.
/// </summary>
public class ProjectToolRemovalTests : IDisposable
{
    private readonly string _root;

    public ProjectToolRemovalTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-project-removal-{Guid.NewGuid():N}");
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
    public void BuiltInToolIdsHaveTwelveIdsAndNoProjectId()
    {
        Assert.Equal(12, BuiltInToolIds.All.Count);
        Assert.DoesNotContain("project", BuiltInToolIds.All, StringComparer.Ordinal);
        Assert.Null(typeof(BuiltInToolIds).GetField("Project", BindingFlags.Public | BindingFlags.Static));
    }

    [Fact]
    public void HostAndShippedBundleDoNotRouteTheProjectBrowserTool()
    {
        var hostSource = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ToolHost.jsx"));
        Assert.DoesNotContain("ProjectBrowserTool", hostSource, StringComparison.Ordinal);
        Assert.DoesNotContain("project: ProjectBrowserTool", hostSource, StringComparison.Ordinal);
        foreach (var route in new[]
                 {
                     "assets: AssetsBrowserTool", "console: ConsoleTool", "database: DatabaseTool",
                     "hierarchy: HierarchyTool", "'input-actions': InputActionsTool",
                     "inspector: InspectorTool", "tilemap: TilemapTool",
                 })
        {
            Assert.Contains(route, hostSource, StringComparison.Ordinal);
        }

        var bundle = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));
        Assert.DoesNotContain("project-browser-tool", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectBrowserComponentManifestTestsAndStylesAreRemoved()
    {
        Assert.False(File.Exists(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ProjectBrowserTool.jsx")));
        Assert.False(Directory.Exists(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "project")));
        Assert.False(File.Exists(Path.Combine(
            RepositoryRoot, "Engine.Frontend.Tests", "ProjectBrowserBundleTests.cs")));

        var styles = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "styles.css"));
        Assert.DoesNotContain("project-browser-tool", styles, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StaleProjectIdIsPrunedFromPersistedToolState()
    {
        var settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        await settings.SaveAsync(new UserSettingsDto
        {
            OpenBuiltInToolIds = new List<string> { "project", "assets", "hierarchy", "project" },
            WindowGeometryById = new Dictionary<string, WindowGeometryDto>
            {
                ["project"] = new(10, 10, 720, 360),
                ["assets"] = new(20, 20, 720, 360),
            },
            VisibilityById = new Dictionary<string, bool>
            {
                ["project"] = true,
                ["assets"] = true,
            },
        });

        var loaded = await settings.LoadAsync();
        Assert.DoesNotContain("project", loaded.OpenBuiltInToolIds, StringComparer.Ordinal);
        Assert.DoesNotContain("project", loaded.WindowGeometryById.Keys, StringComparer.Ordinal);
        Assert.DoesNotContain("project", loaded.VisibilityById.Keys, StringComparer.Ordinal);
        Assert.Contains("assets", loaded.OpenBuiltInToolIds, StringComparer.Ordinal);
        Assert.True(loaded.WindowGeometryById.ContainsKey("assets"));
        Assert.True(loaded.VisibilityById.ContainsKey("assets"));
        Assert.Equal(new[] { "assets", "hierarchy" }, loaded.OpenBuiltInToolIds.ToArray());
    }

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
