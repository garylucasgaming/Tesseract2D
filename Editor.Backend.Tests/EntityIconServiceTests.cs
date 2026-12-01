using Editor.Backend.Settings;
using Xunit;

namespace Editor.Backend.Tests;

public class EntityIconServiceTests
{
    [Fact]
    public async Task GetAsyncReturnsDefaultIconCatalogAndListsTopLevelImages()
    {
        var service = CreateService(out var projectRoot, out var scenePath);
        Directory.CreateDirectory(Path.Combine(projectRoot, "Editor", "Icons"));
        File.WriteAllBytes(Path.Combine(projectRoot, "Editor", "Icons", "hero.png"), PngBytes());
        Directory.CreateDirectory(Path.Combine(projectRoot, "Editor", "Icons", "nested"));
        File.WriteAllBytes(Path.Combine(projectRoot, "Editor", "Icons", "nested", "ignored.png"), PngBytes());

        var result = await service.GetAsync(projectRoot, scenePath, new[] { "e1" });

        Assert.Equal(scenePath, result.ScenePath);
        Assert.Equal("default", result.Icons["e1"].Shape);
        Assert.Null(result.Icons["e1"].ImageDataUrl);
        Assert.Equal(new[] { "hero.png" }, result.Images);
    }

    [Fact]
    public async Task SetAsyncFullReplacementClearsImage()
    {
        var service = CreateService(out var projectRoot, out var scenePath);
        File.WriteAllBytes(Path.Combine(projectRoot, "Editor", "Icons", "hero.png"), PngBytes());
        await service.SetAsync(
            projectRoot,
            scenePath,
            "e1",
            new EntityIconSetRequest("default", null, "hero.png"));

        var result = await service.SetAsync(
            projectRoot,
            scenePath,
            "e1",
            new EntityIconSetRequest("circle", "#24e6ff", null));

        Assert.Equal("circle", result.Shape);
        Assert.Equal("#24e6ff", result.Color);
        Assert.Null(result.ImageRelativePath);
        Assert.Null(result.ImageDataUrl);
    }

    [Fact]
    public async Task GetAsyncKeepsStaleAssignmentAndReturnsIssue()
    {
        var service = CreateService(out var projectRoot, out var scenePath);
        var iconPath = Path.Combine(projectRoot, "Editor", "Icons", "hero.png");
        File.WriteAllBytes(iconPath, PngBytes());
        await service.SetAsync(
            projectRoot,
            scenePath,
            "e1",
            new EntityIconSetRequest("default", null, "hero.png"));
        File.Delete(iconPath);

        var result = await service.GetAsync(projectRoot, scenePath, new[] { "e1" });

        Assert.Equal("hero.png", result.Icons["e1"].ImageRelativePath);
        Assert.Equal("missing", result.Icons["e1"].ImageIssue);
        Assert.Equal("default", result.Icons["e1"].Shape);
    }

    [Fact]
    public async Task GetAsyncNarrowsCatalogToRequestedEntityId()
    {
        var service = CreateService(out var projectRoot, out var scenePath);
        await service.SetAsync(projectRoot, scenePath, "e1", new EntityIconSetRequest("circle", null, null));
        await service.SetAsync(projectRoot, scenePath, "e2", new EntityIconSetRequest("square", null, null));

        var result = await service.GetAsync(projectRoot, scenePath, new[] { "e1", "e2" }, "e2");

        var icon = Assert.Single(result.Icons);
        Assert.Equal("e2", icon.Key);
        Assert.Equal("square", icon.Value.Shape);
    }

    private static EntityIconService CreateService(out string projectRoot, out string scenePath)
    {
        var root = Directory.CreateTempSubdirectory("t2d-entity-icons-").FullName;
        projectRoot = Path.Combine(root, "project");
        Directory.CreateDirectory(projectRoot);
        Directory.CreateDirectory(Path.Combine(projectRoot, "Editor", "Icons"));
        scenePath = "Content/Assets/Scenes/Main.scene";
        return new EntityIconService(new UserSettingsService(Path.Combine(root, "settings.json")));
    }

    private static byte[] PngBytes()
        => new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
}
