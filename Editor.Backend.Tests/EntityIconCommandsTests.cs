using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for editor-only icon metadata. These commands must never
/// mutate the scene, create undo entries, or expose arbitrary file content.
/// </summary>
public sealed class EntityIconCommandsTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";

    private static readonly JsonSerializerOptions PayloadOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly EntityIconService _icons;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;
    private readonly string _entityId;

    public EntityIconCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-entity-icon-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Path.Combine(_root, "Editor", "Icons"));
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());
        _entityId = _session.GetHierarchy().Entities[0].Id;

        _icons = new EntityIconService(_settings);
        _catalog = new CommandCatalog();
        EntityIconCommands.Register(_catalog, _icons, _session);
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    public void Dispose()
    {
        _session.Clear();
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
    public async Task EntityIconGetReturnsSceneWideMap()
    {
        var result = await Dispatch("entity.icon.get", new { });

        Assert.True(result.Success, result.Error);
        var dto = result.Output.Deserialize<EntityIconCatalogDto>(PayloadOptions)!;
        Assert.Equal(ScenePath, dto.ScenePath);
        Assert.True(dto.Icons.ContainsKey(_entityId));
        Assert.Equal("default", dto.Icons[_entityId].Shape);
        Assert.Empty(result.Events);
        AssertStateClean();
    }

    [Fact]
    public async Task EntityIconSetWritesSettingsWithoutSceneMutation()
    {
        var result = await Dispatch("entity.icon.set", new
        {
            entityId = _entityId,
            shape = "square",
            color = "#58e6a0",
        });

        Assert.True(result.Success, result.Error);
        var icon = result.Output.Deserialize<EntityIconViewDto>(PayloadOptions)!;
        Assert.Equal("square", icon.Shape);
        Assert.Equal("#58e6a0", icon.Color);
        Assert.False(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
        Assert.Contains(result.Events, e => e.Type == EditorEventTypes.SettingsChanged);
    }

    [Fact]
    public async Task EntityIconGetCanonicalizesGuidEntityIdBeforeLookup()
    {
        var written = await Dispatch("entity.icon.set", new
        {
            entityId = _entityId,
            shape = "circle",
        });
        Assert.True(written.Success, written.Error);

        var result = await Dispatch("entity.icon.get", new { entityId = _entityId.ToUpperInvariant() });
        Assert.True(result.Success, result.Error);
        var dto = result.Output.Deserialize<EntityIconCatalogDto>(PayloadOptions)!;

        Assert.Equal("circle", dto.Icons[_entityId].Shape);
    }

    [Fact]
    public async Task EntityIconSetCanonicalizesGuidEntityIdBeforeStorage()
    {
        var result = await Dispatch("entity.icon.set", new
        {
            entityId = _entityId.ToUpperInvariant(),
            shape = "triangle",
        });

        Assert.True(result.Success, result.Error);
        var after = await Dispatch("entity.icon.get", new { });
        var dto = after.Output.Deserialize<EntityIconCatalogDto>(PayloadOptions)!;
        Assert.Equal("triangle", dto.Icons[_entityId].Shape);
        AssertStateClean();
    }

    [Fact]
    public async Task EntityIconSetRejectsUnknownEntity()
    {
        var result = await Dispatch("entity.icon.set", new
        {
            entityId = "not-a-registered-entity",
            shape = "circle",
        });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        var after = await Dispatch("entity.icon.get", new { });
        var dto = after.Output.Deserialize<EntityIconCatalogDto>(PayloadOptions)!;
        Assert.Equal("default", dto.Icons[_entityId].Shape);
        AssertStateClean();
    }

    [Fact]
    public async Task EntityIconSetRejectsEscapingImagePath()
    {
        File.WriteAllBytes(Path.Combine(_root, "outside.png"), PngBytes());

        var result = await Dispatch("entity.icon.set", new
        {
            entityId = _entityId,
            imageRelativePath = "../outside.png",
        });

        Assert.False(result.Success);
        var after = await Dispatch("entity.icon.get", new { });
        var dto = after.Output.Deserialize<EntityIconCatalogDto>(PayloadOptions)!;
        Assert.Null(dto.Icons[_entityId].ImageRelativePath);
        AssertStateClean();
    }

    [Fact]
    public async Task EntityIconSetRejectsNonImageAndOversizeFiles()
    {
        File.WriteAllText(Path.Combine(_root, "Editor", "Icons", "bad.png"), "not an image");
        var oversize = new byte[(256 * 1024) + 1];
        PngBytes().CopyTo(oversize, 0);
        File.WriteAllBytes(Path.Combine(_root, "Editor", "Icons", "big.png"), oversize);

        var nonImage = await Dispatch("entity.icon.set", new
        {
            entityId = _entityId,
            imageRelativePath = "bad.png",
        });
        var oversized = await Dispatch("entity.icon.set", new
        {
            entityId = _entityId,
            imageRelativePath = "big.png",
        });

        Assert.False(nonImage.Success);
        Assert.False(oversized.Success);
        var after = await Dispatch("entity.icon.get", new { });
        var dto = after.Output.Deserialize<EntityIconCatalogDto>(PayloadOptions)!;
        Assert.Null(dto.Icons[_entityId].ImageRelativePath);
        AssertStateClean();
    }

    [Fact]
    public async Task EntityIconSetAcceptsValidImageAsCSPsafeDataUrl()
    {
        File.WriteAllBytes(Path.Combine(_root, "Editor", "Icons", "hero.png"), PngBytes());

        var result = await Dispatch("entity.icon.set", new
        {
            entityId = _entityId,
            imageRelativePath = "hero.png",
        });

        Assert.True(result.Success, result.Error);
        var icon = result.Output.Deserialize<EntityIconViewDto>(PayloadOptions)!;
        Assert.Equal("hero.png", icon.ImageRelativePath);
        Assert.StartsWith("data:image/png;base64,", icon.ImageDataUrl, StringComparison.Ordinal);
        Assert.Null(icon.ImageIssue);
        AssertStateClean();
    }

    [Fact]
    public async Task EntityIconCommandsDeclareSettingsOnlyMetadata()
    {
        var result = await Dispatch("command.describe", new { });
        Assert.True(result.Success, result.Error);
        var descriptions = result.Output.EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("id").GetString()!, StringComparer.Ordinal);

        var get = descriptions["entity.icon.get"];
        Assert.False(get.GetProperty("undoable").GetBoolean());
        Assert.False(get.GetProperty("mutatesScene").GetBoolean());
        Assert.Empty(get.GetProperty("emits").EnumerateArray());

        var set = descriptions["entity.icon.set"];
        Assert.False(set.GetProperty("undoable").GetBoolean());
        Assert.False(set.GetProperty("mutatesScene").GetBoolean());
        Assert.Equal(
            new[] { EditorEventTypes.SettingsChanged },
            set.GetProperty("emits").EnumerateArray().Select(e => e.GetString()).ToArray());
        using var schema = JsonDocument.Parse(set.GetProperty("inputSchema").GetString()!);
        Assert.Equal(
            new[] { "entityId" },
            schema.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray());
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
            ScenePath,
            new[] { ScenePath },
            new[] { "Desktop" });

    private static byte[] PngBytes()
        => new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };

    private void SaveTestScene()
    {
        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Main" };
        scene.Spawn("ARoot", 0f, 0f);

        var fullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
    }
}
