using System.Text.Json;
using Editor.Backend.Events;
using Editor.Backend.Logging;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Settings;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class SceneHierarchySessionTests
{
    private const string Level1Path = "Content/Assets/Scenes/Level1.scene";
    private const string Level2Path = "Content/Assets/Scenes/Level2.scene";
    private const string MissingPath = "Content/Assets/Scenes/Missing.scene";

    [Fact]
    public void SceneEventConstantsExposeRequiredNames()
    {
        Assert.Equal("ActiveSceneChanged", EditorEventTypes.ActiveSceneChanged);
        Assert.Equal("SceneHierarchyChanged", EditorEventTypes.SceneHierarchyChanged);
        Assert.Equal("SelectionChanged", EditorEventTypes.SelectionChanged);
    }

    [Fact]
    public void CatalogNormalizesPathsAndMatchesCaseInsensitively()
    {
        var catalog = NewCatalog();

        Assert.True(catalog.TryGet("/CONTENT/ASSETS/SCENES/LEVEL1.SCENE", out var found));
        Assert.Equal("Level1", found.Name);
        Assert.Equal(Level1Path, found.Path);
        Assert.False(catalog.TryGet(MissingPath, out _));
    }

    [Fact]
    public void CatalogResolveInitialPrefersValidLastUsedSceneThenStartup()
    {
        var catalog = NewCatalog();

        Assert.Equal(Level2Path, catalog.ResolveInitial(Level2Path)?.Path);
        Assert.Equal(Level1Path, catalog.ResolveInitial(MissingPath)?.Path);
        Assert.Equal(Level1Path, catalog.ResolveInitial(null)?.Path);
    }

    [Fact]
    public void OpenProjectWithoutSavedSceneActivatesStartupScene()
    {
        using var fixture = ProjectFixture.Create();
        var session = NewSession(fixture);

        session.OpenProject(fixture.ProjectInfo);

        var hierarchy = session.GetHierarchy();
        Assert.True(hierarchy.IsLoaded);
        Assert.Null(hierarchy.Status);
        Assert.Equal("Level1", hierarchy.SceneName);
        Assert.Equal(Level1Path, hierarchy.ScenePath);
    }

    [Fact]
    public void OpenProjectWithAbsoluteStartupSceneFromProjectServiceActivatesStartup()
    {
        using var fixture = ProjectFixture.Create();
        var projectInfo = fixture.ProjectInfo with
        {
            StartupScenePath = Path.Combine(
                fixture.RootPath,
                Level1Path.Replace('/', Path.DirectorySeparatorChar)),
        };
        var session = NewSession(fixture);

        session.OpenProject(projectInfo);

        var hierarchy = session.GetHierarchy();
        Assert.Equal("Level1", hierarchy.SceneName);
        Assert.Equal(Level1Path, hierarchy.ScenePath);
    }

    [Fact]
    public async Task OpenProjectWithAbsoluteStartupAndStaleLastUsedActivatesStartup()
    {
        using var fixture = ProjectFixture.Create();
        var settings = new UserSettingsService(fixture.SettingsPath);
        await settings.SetLastUsedSceneAsync(fixture.RootPath, MissingPath);
        var projectInfo = fixture.ProjectInfo with
        {
            StartupScenePath = Path.Combine(
                fixture.RootPath,
                Level1Path.Replace('/', Path.DirectorySeparatorChar)),
        };
        var session = NewSession(fixture);

        session.OpenProject(projectInfo);

        Assert.Equal("Level1", session.GetHierarchy().SceneName);
    }

    [Fact]
    public async Task OpenProjectWithSavedValidSceneActivatesLastUsedScene()
    {
        using var fixture = ProjectFixture.Create();
        var settings = new UserSettingsService(fixture.SettingsPath);
        await settings.SetLastUsedSceneAsync(fixture.RootPath, Level2Path);
        var session = NewSession(fixture);

        session.OpenProject(fixture.ProjectInfo);

        Assert.Equal("Level2", session.GetHierarchy().SceneName);
    }

    [Fact]
    public async Task OpenProjectWithStaleSavedSceneFallsBackToStartupScene()
    {
        using var fixture = ProjectFixture.Create();
        var settings = new UserSettingsService(fixture.SettingsPath);
        await settings.SetLastUsedSceneAsync(fixture.RootPath, MissingPath);
        var session = NewSession(fixture);

        session.OpenProject(fixture.ProjectInfo);

        Assert.Equal("Level1", session.GetHierarchy().SceneName);
    }

    [Fact]
    public void ListScenesReturnsBothRegisteredSceneSummaries()
    {
        using var fixture = ProjectFixture.Create();
        var session = NewSession(fixture);
        session.OpenProject(fixture.ProjectInfo);

        var list = session.ListScenes();

        Assert.Equal(fixture.RootPath, list.RootPath);
        Assert.Equal(Level1Path, list.ActiveScenePath);
        Assert.Equal(
            new[] { new SceneSummaryDto("Level1", Level1Path), new SceneSummaryDto("Level2", Level2Path) },
            list.Scenes);
    }

    [Fact]
    public void GetHierarchyReturnsFlatDepthFirstEntitiesWithParentsOrderAndDepth()
    {
        using var fixture = ProjectFixture.Create();
        var session = NewSession(fixture);
        session.OpenProject(fixture.ProjectInfo);

        var entities = session.GetHierarchy().Entities;

        Assert.Equal(3, entities.Count);
        var firstRoot = entities[0];
        Assert.Equal("ARoot", firstRoot.Name);
        Assert.Null(firstRoot.ParentId);
        Assert.Equal(0, firstRoot.Order);
        Assert.Equal(0, firstRoot.Depth);
        Assert.True(firstRoot.IsActive);
        Assert.Contains("TransformComponent", firstRoot.ComponentTypeNames);

        var child = entities[1];
        Assert.Equal("AChild", child.Name);
        Assert.Equal(firstRoot.Id, child.ParentId);
        Assert.Equal(1, child.Order);
        Assert.Equal(1, child.Depth);
        Assert.True(child.IsActive);
        Assert.Contains("TransformComponent", child.ComponentTypeNames);

        var secondRoot = entities[2];
        Assert.Equal("BRoot", secondRoot.Name);
        Assert.Null(secondRoot.ParentId);
        Assert.Equal(2, secondRoot.Order);
        Assert.Equal(0, secondRoot.Depth);
        Assert.True(secondRoot.IsActive);
        Assert.Contains("TransformComponent", secondRoot.ComponentTypeNames);
    }

    [Fact]
    public async Task GetHierarchyUsesEditorOrderWhenPresent()
    {
        using var fixture = ProjectFixture.Create();
        var settings = new UserSettingsService(fixture.SettingsPath);
        var session = new EditorSceneSession(settings);
        session.OpenProject(fixture.ProjectInfo);
        var ids = session.GetHierarchy().Entities.ToDictionary(entity => entity.Name, entity => entity.Id);

        await settings.SaveAsync(new UserSettingsDto
        {
            HierarchyOrderByScene = new Dictionary<string, List<string>>
            {
                [Level1Path] = new() { ids["BRoot"], ids["ARoot"], ids["AChild"] },
            },
        });

        var entities = session.GetHierarchy().Entities;

        Assert.Equal(
            new[] { "BRoot", "ARoot", "AChild" },
            entities.Select(entity => entity.Name));
        Assert.Equal(new[] { 0, 1, 2 }, entities.Select(entity => entity.Order));
    }

    [Fact]
    public async Task GetHierarchyKeepsNameSortWithoutSavedOrder()
    {
        using var fixture = ProjectFixture.Create();
        var settings = new UserSettingsService(fixture.SettingsPath);
        await settings.SaveAsync(new UserSettingsDto
        {
            HierarchyOrderByScene = new Dictionary<string, List<string>>(),
        });
        var session = new EditorSceneSession(settings);
        session.OpenProject(fixture.ProjectInfo);

        var entities = session.GetHierarchy().Entities;

        Assert.Equal(
            new[] { "ARoot", "AChild", "BRoot" },
            entities.Select(entity => entity.Name));
    }

    [Fact]
    public void SetSelectionAndClearSelectionReturnSelectionDtos()
    {
        using var fixture = ProjectFixture.Create();
        var session = NewSession(fixture);
        session.OpenProject(fixture.ProjectInfo);
        var childId = session.GetHierarchy().Entities.Single(entity => entity.Name == "AChild").Id;

        var selected = session.SetSelection(childId);

        Assert.Equal(childId, selected.Id);
        Assert.Equal(childId, session.GetHierarchy().SelectedId);
        var cleared = session.SetSelection(null);
        Assert.Null(cleared.Id);
        Assert.Null(session.GetSelection().Id);
    }

    [Fact]
    public async Task ActivateSwitchesSceneClearsSelectionAndPersistsLastUsedScene()
    {
        using var fixture = ProjectFixture.Create();
        var session = NewSession(fixture);
        session.OpenProject(fixture.ProjectInfo);
        var childId = session.GetHierarchy().Entities.Single(entity => entity.Name == "AChild").Id;
        session.SetSelection(childId);

        var activated = session.Activate(Level2Path);

        Assert.Equal(fixture.RootPath, activated.RootPath);
        Assert.Equal(Level2Path, activated.ScenePath);
        Assert.Equal("Level2", activated.SceneName);
        var hierarchy = session.GetHierarchy();
        Assert.Equal(Level2Path, hierarchy.ScenePath);
        Assert.Null(hierarchy.SelectedId);
        Assert.Null(session.GetSelection().Id);
        var settings = new UserSettingsService(fixture.SettingsPath);
        Assert.Equal(Level2Path, await settings.GetLastUsedSceneAsync(fixture.RootPath));
    }

    [Fact]
    public void OpenProjectWithMissingStartupSceneLogsError()
    {
        using var fixture = ProjectFixture.Create();
        var projectInfo = fixture.ProjectInfo with
        {
            StartupScenePath = MissingPath,
            RegisteredScenes = new[] { MissingPath },
        };
        var session = NewSession(fixture);
        using var bridge = new LogBridge(new EventBus());

        Assert.ThrowsAny<Exception>(() => session.OpenProject(projectInfo));

        AssertErrorLogged(bridge, MissingPath);
        Assert.False(session.GetHierarchy().IsLoaded);
    }

    [Fact]
    public async Task ActivateUnknownSceneFailsWithoutChangingStateAndLogsError()
    {
        using var fixture = ProjectFixture.Create();
        var session = NewSession(fixture);
        session.OpenProject(fixture.ProjectInfo);
        var childId = session.GetHierarchy().Entities.Single(entity => entity.Name == "AChild").Id;
        session.SetSelection(childId);
        using var bridge = new LogBridge(new EventBus());

        Assert.Throws<InvalidOperationException>(() => session.Activate(MissingPath));

        var hierarchy = session.GetHierarchy();
        Assert.Equal(Level1Path, hierarchy.ScenePath);
        Assert.Equal(childId, hierarchy.SelectedId);
        var settings = new UserSettingsService(fixture.SettingsPath);
        Assert.Null(await settings.GetLastUsedSceneAsync(fixture.RootPath));
        AssertErrorLogged(bridge, MissingPath);
    }

    [Fact]
    public async Task ActivateMissingSceneFileFailsWithoutChangingStateAndLogsError()
    {
        using var fixture = ProjectFixture.Create();
        var session = NewSession(fixture);
        session.OpenProject(fixture.ProjectInfo);
        var childId = session.GetHierarchy().Entities.Single(entity => entity.Name == "AChild").Id;
        session.SetSelection(childId);
        File.Delete(Path.Combine(fixture.RootPath, Level2Path.Replace('/', Path.DirectorySeparatorChar)));
        using var bridge = new LogBridge(new EventBus());

        Assert.Throws<InvalidOperationException>(() => session.Activate(Level2Path));

        var hierarchy = session.GetHierarchy();
        Assert.Equal(Level1Path, hierarchy.ScenePath);
        Assert.Equal(childId, hierarchy.SelectedId);
        var settings = new UserSettingsService(fixture.SettingsPath);
        Assert.Null(await settings.GetLastUsedSceneAsync(fixture.RootPath));
        AssertErrorLogged(bridge, Level2Path);
    }

    [Fact]
    public void GetHierarchyWithoutProjectReportsNoSceneOpen()
    {
        using var fixture = ProjectFixture.Create();
        var session = NewSession(fixture);

        var hierarchy = session.GetHierarchy();

        Assert.False(hierarchy.IsLoaded);
        Assert.Equal("No scene open", hierarchy.Status);
        Assert.Null(hierarchy.SceneName);
        Assert.Null(hierarchy.ScenePath);
        Assert.Empty(hierarchy.Entities);
    }

    [Fact]
    public void ClearClosesProjectSelectionAndSceneCatalog()
    {
        using var fixture = ProjectFixture.Create();
        var session = NewSession(fixture);
        session.OpenProject(fixture.ProjectInfo);
        session.SetSelection("transient");

        session.Clear();

        var hierarchy = session.GetHierarchy();
        Assert.False(hierarchy.IsLoaded);
        Assert.Equal("No scene open", hierarchy.Status);
        Assert.Null(session.GetSelection().Id);
        var list = session.ListScenes();
        Assert.Equal(string.Empty, list.RootPath);
        Assert.Null(list.ActiveScenePath);
        Assert.Empty(list.Scenes);
    }

    private static SceneCatalog NewCatalog()
        => new(
            new[] { new SceneCatalogEntry("Level1", Level1Path), new SceneCatalogEntry("Level2", Level2Path) },
            @"C:\Projects\Demo",
            Level1Path);

    private static EditorSceneSession NewSession(ProjectFixture fixture)
        => new(new UserSettingsService(fixture.SettingsPath));

    private static void AssertErrorLogged(LogBridge bridge, string scenePath)
    {
        foreach (var editorEvent in bridge.Snapshot())
        {
            using var document = JsonDocument.Parse(editorEvent.Payload.GetRawText());
            var severity = document.RootElement.GetProperty("severity").GetString();
            var message = document.RootElement.GetProperty("message").GetString();
            if (severity == "Error" &&
                message?.Contains(scenePath, StringComparison.OrdinalIgnoreCase) == true)
            {
                return;
            }
        }

        Assert.Fail($"Expected an Error log entry containing '{scenePath}'.");
    }

    private sealed class ProjectFixture : IDisposable
    {
        private ProjectFixture(string rootPath, string settingsPath, ProjectInfoDto projectInfo)
        {
            RootPath = rootPath;
            SettingsPath = settingsPath;
            ProjectInfo = projectInfo;
        }

        public string RootPath { get; }
        public string SettingsPath { get; }
        public ProjectInfoDto ProjectInfo { get; }

        public static ProjectFixture Create()
        {
            var rootPath = Path.Combine(Path.GetTempPath(), $"t2d-scene-session-{Guid.NewGuid():N}");
            var settingsPath = Path.Combine(rootPath, "settings.json");
            SaveTestScene(rootPath, Level1Path, "Level1");
            SaveTestScene(rootPath, Level2Path, "Level2");

            var projectInfo = new ProjectInfoDto(
                rootPath,
                "Demo",
                "1.0.0",
                "1",
                Level1Path,
                new[] { Level1Path, Level2Path },
                new[] { "Desktop" });

            return new ProjectFixture(rootPath, settingsPath, projectInfo);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootPath))
                {
                    Directory.Delete(RootPath, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static void SaveTestScene(string rootPath, string relativePath, string sceneName)
        {
            var context = new EngineContext
            {
                CurrentProjectRoot = rootPath,
                CurrentProjectName = "Demo",
            };
            var session = new SessionGlobals(context, new NullInputSource());
            var scene = new GameScene(context, session: session) { SceneName = sceneName };

            var firstRoot = scene.Spawn("ARoot", 0f, 0f);
            var child = scene.Spawn("AChild", 1f, 1f);
            child.SetParent(firstRoot);
            scene.Spawn("BRoot", 2f, 2f);

            var fullPath = Path.Combine(rootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
            SceneSerializer.SaveScene(scene, fullPath);
        }
    }
}
