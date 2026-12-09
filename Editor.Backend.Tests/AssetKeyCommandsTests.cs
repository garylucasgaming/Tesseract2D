using System.Text.Json;
using Editor.Backend.Assets;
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

public sealed class AssetKeyCommandsTests : IDisposable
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

    public AssetKeyCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-asset-keys-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();
        Directory.CreateDirectory(Path.Combine(_root, "Content", "Assets", "Audio"));
        Directory.CreateDirectory(Path.Combine(_root, "Content", "Assets", "Audio", "music"));
        Directory.CreateDirectory(Path.Combine(_root, "Content", "Assets", "Textures", "enemies"));
        Directory.CreateDirectory(Path.Combine(_root, "Content", "Assets", "Effects", "post"));
        File.WriteAllText(Path.Combine(_root, "Content", "Assets", "Audio", "music", "theme.wav"), "audio");
        File.WriteAllText(Path.Combine(_root, "Content", "Assets", "Audio", "notes.txt"), "ignored");
        File.WriteAllBytes(Path.Combine(_root, "Content", "Assets", "Textures", "enemies", "goblin.png"), [1, 2]);
        File.WriteAllText(Path.Combine(_root, "Content", "Assets", "Effects", "duotone.fx"), "effect");
        File.WriteAllText(Path.Combine(_root, "Content", "Assets", "Effects", "post", "vignette.fx"), "effect");
        File.WriteAllText(Path.Combine(_root, "Content", "Assets", "Effects", "notes.txt"), "ignored");

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        AssetKeyCommands.Register(_catalog, _session);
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
    public async Task AudioKeysAreExtensionlessAndRecursive()
    {
        var result = await Dispatch("assets.keys", new { assetType = "audio" });

        Assert.True(result.Success);
        Assert.Equal(new[] { "music/theme" }, result.Output.GetProperty("keys").EnumerateArray()
            .Select(key => key.GetString()).ToArray());
        Assert.Equal("audio", result.Output.GetProperty("assetType").GetString());
        Assert.Empty(result.Events);
        AssertStateClean();
    }

    [Fact]
    public async Task TextureKeysIncludeNestedFoldersAndSkipForeignExtensions()
    {
        var result = await Dispatch("assets.keys", new { assetType = "texture" });

        Assert.True(result.Success);
        Assert.Equal(new[] { "enemies/goblin" }, result.Output.GetProperty("keys").EnumerateArray()
            .Select(key => key.GetString()).ToArray());
    }

    [Fact]
    public async Task EffectKeysAreExtensionlessAndRecursive()
    {
        var result = await Dispatch("assets.keys", new { assetType = "effect" });

        Assert.True(result.Success);
        Assert.Equal(new[] { "duotone", "post/vignette" }, result.Output.GetProperty("keys").EnumerateArray()
            .Select(key => key.GetString()).ToArray());
        Assert.Equal("effect", result.Output.GetProperty("assetType").GetString());
        AssertStateClean();
    }

    [Fact]
    public async Task UnknownAssetTypeFailsWithTheSupportedList()
    {
        var result = await Dispatch("assets.keys", new { assetType = "model" });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        AssertStateClean();
    }

    private void AssertStateClean()
    {
        Assert.False(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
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
}
