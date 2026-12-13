using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Files;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Serialization;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for <c>scene.create</c>: new scene files are written with the
/// exact empty-scene serialization the save path guarantees, path safety is
/// inherited from the project file resolver (no traversal, correct extension),
/// and the editor-mode guard applies like <c>scene.save</c>.
/// </summary>
public sealed class SceneCreateCommandsTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Level1.scene";

    private readonly string _root;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly ProjectFileCommands _files;

    public SceneCreateCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-scene-create-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);

        // OpenProject loads the manifest's startup scene from disk.
        var startupScene = Path.Combine(_root, "Content", "Assets", "Scenes", "Level1.scene");
        Directory.CreateDirectory(Path.GetDirectoryName(startupScene)!);
        SceneSerializer.SaveEmptyScene("Level1", startupScene);

        var settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(settings);
        _session.OpenProject(ProjectInfo());
        _files = new ProjectFileCommands(_session, new FakeRecycleBinDeleter());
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
    public async Task SceneCreateWritesAValidEmptySceneFile()
    {
        var (result, dispatcher) = Build(Editor);

        var result1 = await Dispatch(dispatcher, "scene.create", new { path = "Scenes/Level02.scene" });

        Assert.True(result1.Success);
        Assert.Equal("Scenes/Level02.scene", result1.Output.GetProperty("scenePath").GetString());
        Assert.Equal("Level02", result1.Output.GetProperty("sceneName").GetString());

        var fullPath = Path.Combine(_root, "Scenes", "Level02.scene");
        Assert.True(File.Exists(fullPath));

        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();
        var dto = deserializer.Deserialize<SceneDataDto>(File.ReadAllText(fullPath));
        Assert.Equal(SceneSerializer.SceneFormatVersion, dto.Version);
        Assert.Equal("Level02", dto.SceneName);
        Assert.False(string.IsNullOrWhiteSpace(dto.Id));
        Assert.Empty(dto.TileMapFiles);
        Assert.Empty(dto.Entities);

        // Creation never auto-activates or dirty-marks the session.
        Assert.False(_dirtyState.IsDirty);
        Assert.False(result1.Events.Any(e => e.Type == EditorEventTypes.ActiveSceneChanged));
        Assert.True(result1.Events.Any(e => e.Type == EditorEventTypes.ProjectFilesChanged));
        Assert.False(_undoStack.CanUndo);
    }

    [Fact]
    public async Task SceneCreateRejectsTraversalPaths()
    {
        var (result, dispatcher) = Build(Editor);

        var outside = await Dispatch(dispatcher, "scene.create", new { path = "../Escape.scene" });

        Assert.False(outside.Success);
        Assert.Equal(CommandErrors.CommandFailed, outside.Error);
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "Escape.scene")));

        var dotSegment = await Dispatch(dispatcher, "scene.create", new { path = "Scenes/./Evil.scene" });

        Assert.False(dotSegment.Success);
        Assert.False(File.Exists(Path.Combine(_root, "Scenes", "Evil.scene")));
    }

    [Fact]
    public async Task SceneCreateRejectsWrongExtension()
    {
        var (result, dispatcher) = Build(Editor);

        var outcome = await Dispatch(dispatcher, "scene.create", new { path = "Scenes/Level02.txt" });

        Assert.False(outcome.Success);
        Assert.Equal(CommandErrors.CommandFailed, outcome.Error);
        Assert.False(File.Exists(Path.Combine(_root, "Scenes", "Level02.txt")));
    }

    [Fact]
    public async Task SceneCreateRequiresOverwriteForExistingFiles()
    {
        var (result, dispatcher) = Build(Editor);
        Directory.CreateDirectory(Path.Combine(_root, "Scenes"));
        var existing = Path.Combine(_root, "Scenes", "Level02.scene");
        File.WriteAllText(existing, "existing");

        var withoutOverwrite = await Dispatch(dispatcher, "scene.create", new { path = "Scenes/Level02.scene" });

        Assert.False(withoutOverwrite.Success);
        Assert.Equal("existing", File.ReadAllText(existing));

        var withOverwrite = await Dispatch(dispatcher, "scene.create", new { path = "Scenes/Level02.scene", overwrite = true });

        Assert.True(withOverwrite.Success);
        Assert.NotEqual("existing", File.ReadAllText(existing));
    }

    [Fact]
    public async Task SceneCreateFailsWithoutAnOpenProject()
    {
        var settings = new UserSettingsService(Path.Combine(_root, "settings-no-project.json"));
        var closedSession = new EditorSceneSession(settings);
        var catalog = new CommandCatalog();
        SceneCommands.Register(catalog, closedSession, new ProjectFileCommands(closedSession, new FakeRecycleBinDeleter()));
        var dispatcher = new CommandDispatcher(catalog, _eventBus, _dirtyState, _undoStack);

        var outcome = await Dispatch(dispatcher, "scene.create", new { path = "Scenes/Level02.scene" });

        Assert.False(outcome.Success);
        Assert.Equal(CommandErrors.CommandFailed, outcome.Error);
    }

    [Fact]
    public async Task SceneCreateIsBlockedWhilePlaying()
    {
        var (_, dispatcher) = Build(Playing);

        var outcome = await Dispatch(dispatcher, "scene.create", new { path = "Scenes/Level02.scene" });

        Assert.False(outcome.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, outcome.Error);
        Assert.False(File.Exists(Path.Combine(_root, "Scenes", "Level02.scene")));
    }

    private (EventBus, CommandDispatcher) Build(Func<string> mode)
    {
        var catalog = new CommandCatalog();
        SceneCommands.Register(catalog, _session, _files);
        var dispatcher = new CommandDispatcher(
            catalog,
            _eventBus,
            _dirtyState,
            _undoStack,
            modeGuard: new EditorModeGuard(mode));
        return (_eventBus, dispatcher);
    }

    private static string Editor() => SimulationModes.Editor;

    private static string Playing() => SimulationModes.Playing;

    private static Task<CommandResult> Dispatch(CommandDispatcher dispatcher, string id, object input)
        => dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private ProjectInfoDto ProjectInfo()
        => new(
            _root,
            "Demo",
            "1.0.0",
            "1",
            ScenePath,
            new[] { ScenePath },
            new[] { "Desktop" });

    private sealed class FakeRecycleBinDeleter : IRecycleBinDeleter
    {
        public void DeleteFile(string path)
        {
        }

        public void DeleteDirectory(string path)
        {
        }
    }
}
