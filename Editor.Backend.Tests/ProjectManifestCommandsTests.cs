using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class ProjectManifestCommandsTests : IDisposable
{
    private const string Level1Path = "Content/Assets/Scenes/Level1.scene";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;
    private readonly string _manifestPath;

    public ProjectManifestCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-project-manifest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Path.Combine(_root, "Content", "Assets", "Scenes"));
        SaveTestScene();
        _manifestPath = Path.Combine(_root, "Content", "ProjectManifest.db");
        File.WriteAllText(_manifestPath, MinimalManifestJson());

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        ProjectManifestCommands.Register(_catalog, _session);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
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

    [Fact]
    public async Task ManifestGetProjectsTheLoadedManifest()
    {
        var result = await Dispatch("project.manifest.get", new { });

        Assert.True(result.Success);
        Assert.Equal("Demo", result.Output.GetProperty("projectName").GetString());
        Assert.Equal("Level1", result.Output.GetProperty("startupScene").GetString());
        Assert.Equal(1280, result.Output.GetProperty("rendering").GetProperty("targetWidth").GetInt32());
        Assert.Equal(
            new[] { "Desktop" },
            result.Output.GetProperty("targetPlatforms").EnumerateArray()
                .Select(platform => platform.GetString()));
        Assert.False(result.Output.GetProperty("rendering").TryGetProperty("lightmapFullResolution", out _));
        Assert.False(result.Output.GetProperty("editor").TryGetProperty("panelState", out _));
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task ManifestSavePersistsAndAppliesToTheLiveHostContext()
    {
        var published = Subscribe();

        var result = await Dispatch("project.manifest.save", new
        {
            project = new
            {
                projectName = "Renamed",
                rendering = new { targetWidth = 1920, targetHeight = 1080 },
                editor = new { gridSizeX = 2, showGrid = false },
                audioSoftwareMixing = true,
            },
        });

        Assert.True(result.Success);
        Assert.Equal("Renamed", result.Output.GetProperty("projectName").GetString());
        Assert.Equal(1920, result.Output.GetProperty("rendering").GetProperty("targetWidth").GetInt32());
        Assert.Equal(2, result.Output.GetProperty("editor").GetProperty("gridSizeX").GetInt32());
        Assert.Equal(
            new[] { EditorEventTypes.ProjectSettingsChanged },
            result.Events.Select(e => e.Type));
        Assert.Equal(
            new[] { EditorEventTypes.ProjectSettingsChanged },
            published.Select(e => e.Type));

        var saved = ProjectManifestSerializer.Load(_manifestPath);
        Assert.Equal("Renamed", saved.ProjectName);
        Assert.Equal(1920, saved.Rendering.TargetWidth);
        Assert.Equal(1080, saved.Rendering.TargetHeight);
        Assert.Equal(2, saved.Editor.GridSizeX);
        Assert.False(saved.Editor.ShowGrid);
        Assert.True(saved.AudioSoftwareMixing);
        Assert.Equal(1920, _session.RequireProjectManifest().Rendering.TargetWidth);
        Assert.False(_dirtyState.IsDirty);
    }

    [Fact]
    public async Task ManifestSaveKeepsUnexposedAndBackendOwnedFields()
    {
        // Round-trip safety: the save path is a load-modify-save of the full
        // manifest, so fields the tool does not expose (AssetRegistry,
        // Editor.PanelState, EngineVersion) and backend-owned fields
        // (LastUsedScene, RegisteredScenes) survive even when the UI sends
        // bogus values for them or omits them entirely.
        var result = await Dispatch("project.manifest.save", new
        {
            project = new
            {
                projectName = "Renamed",
                lastUsedScene = "Sneaky.scene",
                registeredScenes = new[] { "Sneaky.scene" },
            },
        });

        Assert.True(result.Success);
        Assert.Equal("Renamed", result.Output.GetProperty("projectName").GetString());
        Assert.Equal("Level1", result.Output.GetProperty("startupScene").GetString());

        var saved = ProjectManifestSerializer.Load(_manifestPath);
        Assert.Equal("Sneaky-unregistered", saved.AssetRegistry["asset-1"]);
        Assert.Equal("Inspector", saved.Editor.PanelState["dock"]);
        Assert.Equal("0.9.9", saved.EngineVersion);
        Assert.Equal(Level1Path, saved.LastUsedScene);
        Assert.Equal(Level1Path, Assert.Single(saved.RegisteredScenes));
        Assert.Equal(1, saved.Version);
    }

    [Fact]
    public async Task ManifestSaveAcceptsBuildTargetIdsAsAliases()
    {
        var result = await Dispatch("project.manifest.save", new
        {
            project = new
            {
                targetPlatforms = new[] { "desktopgl", "android", "WEB", "Node" },
            },
        });

        Assert.True(result.Success);
        Assert.Equal(
            new[] { "Desktop", "Android", "Web" },
            result.Output.GetProperty("targetPlatforms").EnumerateArray()
                .Select(platform => platform.GetString()));
    }

    [Fact]
    public async Task ManifestSaveSanitizesTargetPlatforms()
    {
        var result = await Dispatch("project.manifest.save", new
        {
            project = new
            {
                targetPlatforms = new[] { "desktop", "WEB", "Node" },
            },
        });

        Assert.True(result.Success);
        Assert.Equal(
            new[] { "Desktop", "Web" },
            result.Output.GetProperty("targetPlatforms").EnumerateArray()
                .Select(platform => platform.GetString()));

        // Every platform unchecked falls back to the manifest default.
        var empty = await Dispatch("project.manifest.save", new
        {
            project = new { targetPlatforms = Array.Empty<string>() },
        });

        Assert.True(empty.Success);
        Assert.Equal(
            new[] { "Desktop" },
            ProjectManifestSerializer.Load(_manifestPath).TargetPlatforms);
    }

    [Fact]
    public async Task ManifestSaveRejectsInvalidDimensionsAndGridSizesWithoutWriting()
    {
        var before = File.ReadAllText(_manifestPath);

        foreach (var value in new[] { 0, -5, 99999 })
        {
            var width = await Dispatch("project.manifest.save", new
            {
                project = new { rendering = new { targetWidth = value, targetHeight = 720 } },
            });
            Assert.False(width.Success);
            Assert.Equal(CommandErrors.CommandFailed, width.Error);

            var grid = await Dispatch("project.manifest.save", new
            {
                project = new { editor = new { gridSizeX = value } },
            });
            Assert.False(grid.Success);
        }

        var height = await Dispatch("project.manifest.save", new
        {
            project = new { rendering = new { targetWidth = 1280, targetHeight = 0 } },
        });
        Assert.False(height.Success);

        Assert.Equal(before, File.ReadAllText(_manifestPath));
        Assert.False(_dirtyState.IsDirty);
    }

    private List<EditorEvent> Subscribe()
    {
        var published = new List<EditorEvent>();
        _eventBus.Subscribe(published.Add);
        return published;
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            Level1Path,
            new[] { Level1Path },
            new[] { "Desktop" });

    private void SaveTestScene()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new Engine.Core.ECS.GameScene(context, session: session) { SceneName = "Level1" };
        scene.Spawn("ARoot", 0f, 0f);

        var fullPath = Path.Combine(_root, Level1Path.Replace('/', Path.DirectorySeparatorChar));
        SceneSerializer.SaveScene(scene, fullPath);
    }

    private static string MinimalManifestJson()
        => """
        {
          "Version": 1,
          "EngineVersion": "0.9.9",
          "ProjectName": "Demo",
          "LastUsedScene": "Content/Assets/Scenes/Level1.scene",
          "RegisteredScenes": ["Content/Assets/Scenes/Level1.scene"],
          "StartupScene": "Level1",
          "AssetRegistry": { "asset-1": "Sneaky-unregistered" },
          "Editor": { "PanelState": { "dock": "Inspector" } }
        }
        """;
}
