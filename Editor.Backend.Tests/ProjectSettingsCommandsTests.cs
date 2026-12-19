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

public sealed class ProjectSettingsCommandsTests : IDisposable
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

    public ProjectSettingsCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-project-settings-{Guid.NewGuid():N}");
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
        ProjectSettingsCommands.Register(_catalog, _session);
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
    public async Task RenderingGetReturnsAuthoredTargetResolutionWithDefaults()
    {
        var result = await Dispatch("project.rendering.get", new { });

        Assert.True(result.Success);
        Assert.Equal(1280, result.Output.GetProperty("targetWidth").GetInt32());
        Assert.Equal(720, result.Output.GetProperty("targetHeight").GetInt32());
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task RenderingSetPersistsToDiskAndAppliesToTheLiveHostContext()
    {
        var published = Subscribe();

        var result = await Dispatch("project.rendering.set", new { targetWidth = 1920, targetHeight = 1080 });

        Assert.True(result.Success);
        Assert.Equal(1920, result.Output.GetProperty("targetWidth").GetInt32());
        Assert.Equal(
            new[] { EditorEventTypes.ProjectSettingsChanged },
            result.Events.Select(e => e.Type));
        Assert.Equal(
            new[] { EditorEventTypes.ProjectSettingsChanged },
            published.Select(e => e.Type));

        var saved = ProjectManifestSerializer.Load(_manifestPath);
        Assert.Equal(1920, saved.Rendering.TargetWidth);
        Assert.Equal(1080, saved.Rendering.TargetHeight);
        Assert.Equal(1920, _session.RequireProjectManifest().Rendering.TargetWidth);
        Assert.False(_dirtyState.IsDirty);
    }

    [Fact]
    public async Task RenderingSetPersistsLightmapFullResolutionAndOmitKeepsAuthoredValue()
    {
        var setTrue = await Dispatch("project.rendering.set", new { targetWidth = 1280, targetHeight = 720, lightmapFullResolution = true });
        Assert.True(setTrue.Success);
        Assert.True(setTrue.Output.GetProperty("lightmapFullResolution").GetBoolean());
        Assert.True(ProjectManifestSerializer.Load(_manifestPath).Rendering.LightmapFullResolution);
        Assert.True(_session.RequireProjectManifest().Rendering.LightmapFullResolution);

        // Omitted field: resolution updates, the lightmap setting is untouched.
        var omit = await Dispatch("project.rendering.set", new { targetWidth = 800, targetHeight = 600 });
        Assert.True(omit.Success);
        Assert.True(omit.Output.GetProperty("lightmapFullResolution").GetBoolean());
        var saved = ProjectManifestSerializer.Load(_manifestPath);
        Assert.Equal(800, saved.Rendering.TargetWidth);
        Assert.True(saved.Rendering.LightmapFullResolution);

        var get = await Dispatch("project.rendering.get", new { });
        Assert.True(get.Output.GetProperty("lightmapFullResolution").GetBoolean());
    }

    [Fact]
    public async Task RenderingSetPersistsShowCursorInPlayAndOmitKeepsAuthoredValue()
    {
        var setFalse = await Dispatch("project.rendering.set", new { targetWidth = 1280, targetHeight = 720, showCursorInPlay = false });
        Assert.True(setFalse.Success);
        Assert.False(setFalse.Output.GetProperty("showCursorInPlay").GetBoolean());
        Assert.False(ProjectManifestSerializer.Load(_manifestPath).Rendering.ShowCursorInPlay);
        Assert.False(_session.RequireProjectManifest().Rendering.ShowCursorInPlay);

        // Omitted field: resolution updates, the play cursor setting is untouched.
        var omit = await Dispatch("project.rendering.set", new { targetWidth = 800, targetHeight = 600 });
        Assert.True(omit.Success);
        Assert.False(omit.Output.GetProperty("showCursorInPlay").GetBoolean());
        var saved = ProjectManifestSerializer.Load(_manifestPath);
        Assert.Equal(800, saved.Rendering.TargetWidth);
        Assert.False(saved.Rendering.ShowCursorInPlay);

        var get = await Dispatch("project.rendering.get", new { });
        Assert.False(get.Output.GetProperty("showCursorInPlay").GetBoolean());
    }

    [Fact]
    public async Task RenderingSetRejectsInvalidDimensionsWithoutWriting()
    {
        var before = File.ReadAllText(_manifestPath);

        var zero = await Dispatch("project.rendering.set", new { targetWidth = 0, targetHeight = 720 });
        Assert.False(zero.Success);
        Assert.Equal(CommandErrors.CommandFailed, zero.Error);

        var huge = await Dispatch("project.rendering.set", new { targetWidth = 99999, targetHeight = 720 });
        Assert.False(huge.Success);

        Assert.Equal(before, File.ReadAllText(_manifestPath));
        Assert.False(_dirtyState.IsDirty);
    }

    [Fact]
    public async Task SaveProjectPersistsTheManifestToItsCanonicalPath()
    {
        var result = await Dispatch("project.save", new { });

        Assert.True(result.Success);
        Assert.Equal(_root, result.Output.GetProperty("rootPath").GetString());
        Assert.Equal(
            Path.Combine(_root, "Content", "ProjectManifest.db"),
            Path.GetFullPath(result.Output.GetProperty("manifestPath").GetString()!));
        Assert.True(File.Exists(_manifestPath));
        Assert.Empty(result.Events);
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
          "ProjectName": "Demo",
          "RegisteredScenes": ["Content/Assets/Scenes/Level1.scene"],
          "StartupScene": "Level1"
        }
        """;
}
