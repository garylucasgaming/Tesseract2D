using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Spritesheets;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class SpritesheetCommandsTests : IDisposable
{
    private const string Level1Path = "Content/Assets/Scenes/Level1.scene";
    private const string SheetsRelativeRoot = "Content/Assets/Spritesheets";

    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly EditorSceneSession _session;
    private readonly CommandCatalog _catalog;
    private readonly CommandDispatcher _dispatcher;

    public SpritesheetCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-spritesheet-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        SpritesheetCommands.Register(_catalog, new SpritesheetToolService(_session));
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
    public async Task ListStartsEmptyAndReturnsSavedSheetsWithParsedFields()
    {
        var empty = await Dispatch("spritesheet.list", new { });
        Assert.True(empty.Success);
        Assert.Empty(empty.Output.GetProperty("sheets").EnumerateArray());

        await SaveSheet(new { name = "TestSheet", texturePath = "enemies/goblin", cellWidth = 32, cellHeight = 32, spacing = 0, margin = 0 });

        var result = await Dispatch("spritesheet.list", new { });
        Assert.True(result.Success);
        var sheet = Assert.Single(result.Output.GetProperty("sheets").EnumerateArray());
        Assert.Equal($"{SheetsRelativeRoot}/TestSheet.sprsheet", sheet.GetProperty("path").GetString());
        Assert.Equal("TestSheet", sheet.GetProperty("name").GetString());
        Assert.Equal("enemies/goblin", sheet.GetProperty("texturePath").GetString());
        Assert.Equal(32, sheet.GetProperty("cellWidth").GetInt32());
        Assert.Equal(JsonValueKind.Null, sheet.GetProperty("error").ValueKind);
    }

    [Fact]
    public async Task SaveDerivesPathFromNameAndSuffixesCollisions()
    {
        var first = await SaveSheet(new { name = "TestSheet", texturePath = "enemies/goblin", cellWidth = 32, cellHeight = 32, spacing = 0, margin = 0 });
        var second = await SaveSheet(new { name = "TestSheet", texturePath = "enemies/goblin", cellWidth = 32, cellHeight = 32, spacing = 0, margin = 0 });

        Assert.Equal($"{SheetsRelativeRoot}/TestSheet.sprsheet", first!.Output.GetProperty("path").GetString());
        Assert.Equal($"{SheetsRelativeRoot}/TestSheet (2).sprsheet", second!.Output.GetProperty("path").GetString());
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "Spritesheets", "TestSheet.sprsheet")));
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "Spritesheets", "TestSheet (2).sprsheet")));
    }

    [Fact]
    public async Task SaveEmitsProjectFilesChangedAndNeverMarksSceneDirty()
    {
        var published = Subscribe();

        var result = await SaveSheet(new { name = "TestSheet", texturePath = "enemies/goblin", cellWidth = 32, cellHeight = 32, spacing = 0, margin = 0 });

        Assert.True(result!.Success);
        Assert.Equal(new[] { EditorEventTypes.ProjectFilesChanged }, result.Events.Select(e => e.Type));
        Assert.All(result.Events, e => Assert.Equal("spritesheet.save", e.Source));
        Assert.Equal(new[] { EditorEventTypes.ProjectFilesChanged }, published.Select(e => e.Type));
        AssertStateClean();
    }

    [Fact]
    public async Task SaveOverwritesAnExistingPathAndRoundTripsThroughGet()
    {
        WriteFakePng(_root, "Content/Assets/Textures/enemies/goblin.png", 64, 64);
        await SaveSheet(new { name = "TestSheet", texturePath = "enemies/goblin", cellWidth = 32, cellHeight = 32, spacing = 0, margin = 0 });
        var savedPath = $"{SheetsRelativeRoot}/TestSheet.sprsheet";

        var saved = await SaveSheet(new
        {
            relativePath = savedPath,
            name = "TestSheet",
            texturePath = "enemies/goblin",
            cellWidth = 16,
            cellHeight = 16,
            spacing = 2,
            margin = 1,
            slices = new[] { new { name = "walk_0", index = 0 }, new { name = "walk_1", index = 3 } },
        });
        Assert.Equal(savedPath, saved!.Output.GetProperty("path").GetString());

        var result = await Dispatch("spritesheet.get", new { path = savedPath });
        Assert.True(result.Success);
        Assert.Equal("TestSheet", result.Output.GetProperty("name").GetString());
        Assert.Equal("enemies/goblin", result.Output.GetProperty("texturePath").GetString());
        Assert.Equal(16, result.Output.GetProperty("cellWidth").GetInt32());
        Assert.Equal(2, result.Output.GetProperty("spacing").GetInt32());
        Assert.Equal(1, result.Output.GetProperty("margin").GetInt32());

        // The saved texture is a 64x64 PNG: a 16px grid with 2 spacing and 1
        // margin yields 3 columns x 3 rows = 9 cells.
        Assert.Equal(64, result.Output.GetProperty("textureWidth").GetInt32());
        Assert.Equal(64, result.Output.GetProperty("textureHeight").GetInt32());
        Assert.Equal(3, result.Output.GetProperty("columns").GetInt32());
        Assert.Equal(3, result.Output.GetProperty("rows").GetInt32());
        Assert.Equal(9, result.Output.GetProperty("cellCount").GetInt32());

        var slices = result.Output.GetProperty("slices").EnumerateArray().ToArray();
        Assert.Equal(2, slices.Length);
        Assert.Contains(slices, slice => slice.GetProperty("name").GetString() == "walk_0" && slice.GetProperty("index").GetInt32() == 0);
        Assert.Contains(slices, slice => slice.GetProperty("name").GetString() == "walk_1" && slice.GetProperty("index").GetInt32() == 3);
        Assert.Null(result.Output.GetProperty("textureIssue").GetString());
        Assert.StartsWith("data:image/png;base64,", result.Output.GetProperty("textureDataUrl").GetString());
    }

    [Fact]
    public async Task PreviewTextureReturnsPngDimensionsAndDataUrl()
    {
        WriteFakePng(_root, "Content/Assets/Textures/enemies/goblin.png", 64, 64);

        var result = await Dispatch("spritesheet.previewTexture", new { texturePath = "enemies/goblin" });

        Assert.True(result.Success);
        Assert.Equal(64, result.Output.GetProperty("textureWidth").GetInt32());
        Assert.Equal(64, result.Output.GetProperty("textureHeight").GetInt32());
        Assert.StartsWith("data:image/png;base64,", result.Output.GetProperty("textureDataUrl").GetString());
        Assert.Equal(JsonValueKind.Null, result.Output.GetProperty("textureIssue").ValueKind);
    }

    [Fact]
    public async Task PreviewTextureReportsMissingAndNotPngIssues()
    {
        var missing = await Dispatch("spritesheet.previewTexture", new { texturePath = "enemies/nobody" });
        Assert.True(missing.Success);
        Assert.Equal("missing", missing.Output.GetProperty("textureIssue").GetString());
        Assert.Equal(0, missing.Output.GetProperty("textureWidth").GetInt32());
        Assert.Equal(string.Empty, missing.Output.GetProperty("textureDataUrl").GetString());

        var texturesRoot = Path.Combine(_root, "Content", "Assets", "Textures");
        Directory.CreateDirectory(texturesRoot);
        await File.WriteAllTextAsync(Path.Combine(texturesRoot, "notapng.png"), "plain text");
        var notPng = await Dispatch("spritesheet.previewTexture", new { texturePath = "notapng" });
        Assert.True(notPng.Success);
        Assert.Equal("not-png", notPng.Output.GetProperty("textureIssue").GetString());
    }

    [Fact]
    public async Task ListTexturesReturnsExtensionlessKeysUnderTextures()
    {
        WriteFakePng(_root, "Content/Assets/Textures/enemies/goblin.png", 64, 64);

        var result = await Dispatch("spritesheet.textures", new { });

        Assert.True(result.Success);
        Assert.Contains("enemies/goblin", result.Output.GetProperty("keys").EnumerateArray()
            .Select(key => key.GetString()).ToArray());
    }

    [Fact]
    public async Task ListSheetKeysReturnsExtensionlessKeysUnderSpritesheets()
    {
        await SaveSheet(new { name = "TestSheet", texturePath = "enemies/goblin", cellWidth = 32, cellHeight = 32, spacing = 0, margin = 0 });

        var result = await Dispatch("spritesheet.keys", new { });

        Assert.True(result.Success);
        Assert.Equal(new[] { "TestSheet" }, result.Output.GetProperty("keys").EnumerateArray()
            .Select(key => key.GetString()).ToArray());
        Assert.Empty(result.Events);
        AssertStateClean();
    }

    [Fact]
    public async Task SaveRejectsInvalidGridAndMissingRequiredFields()
    {
        var published = Subscribe();

        var zeroCell = await SaveSheet(new { name = "Bad", texturePath = "enemies/goblin", cellWidth = 0, cellHeight = 32, spacing = 0, margin = 0 });
        Assert.False(zeroCell!.Success);

        var negativeSpacing = await SaveSheet(new { name = "Bad", texturePath = "enemies/goblin", cellWidth = 32, cellHeight = 32, spacing = -1, margin = 0 });
        Assert.False(negativeSpacing!.Success);

        var missingTexture = await SaveSheet(new { name = "Bad", texturePath = "", cellWidth = 32, cellHeight = 32, spacing = 0, margin = 0 });
        Assert.False(missingTexture!.Success);

        Assert.Empty(published.Where(e => e.Type == EditorEventTypes.ProjectFilesChanged));
        Assert.False(Directory.Exists(Path.Combine(_root, "Content", "Assets", "Spritesheets")));
        AssertStateClean();
    }

    [Fact]
    public async Task GetRejectsMissingAndEscapingPathsWithoutWriting()
    {
        var missing = await Dispatch("spritesheet.get", new { path = $"{SheetsRelativeRoot}/Missing.sprsheet" });
        Assert.False(missing.Success);
        Assert.Equal(CommandErrors.CommandFailed, missing.Error);

        var escaping = await Dispatch("spritesheet.get", new { path = "../../Outside.sprsheet" });
        Assert.False(escaping.Success);
        Assert.Equal(CommandErrors.CommandFailed, escaping.Error);
        AssertStateClean();
    }

    private List<EditorEvent> Subscribe()
    {
        var published = new List<EditorEvent>();
        _eventBus.Subscribe(published.Add);
        return published;
    }

    private void AssertStateClean()
    {
        Assert.False(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private Task<CommandResult> SaveSheet(object request)
        => Dispatch("spritesheet.save", request);

    private static void WriteFakePng(string root, string relativePath, int width, int height)
    {
        var bytes = new byte[24];
        bytes[0] = 0x89;
        bytes[1] = (byte)'P';
        bytes[2] = (byte)'N';
        bytes[3] = (byte)'G';
        bytes[4] = 0x0D;
        bytes[5] = 0x0A;
        bytes[6] = 0x1A;
        bytes[7] = 0x0A;
        // IHDR chunk length + tag.
        bytes[12] = (byte)'I';
        bytes[13] = (byte)'H';
        bytes[14] = (byte)'D';
        bytes[15] = (byte)'R';
        // Width/height big-endian (the reader only needs these bytes).
        bytes[16] = (byte)((width >> 24) & 0xFF);
        bytes[17] = (byte)((width >> 16) & 0xFF);
        bytes[18] = (byte)((width >> 8) & 0xFF);
        bytes[19] = (byte)(width & 0xFF);
        bytes[20] = (byte)((height >> 24) & 0xFF);
        bytes[21] = (byte)((height >> 16) & 0xFF);
        bytes[22] = (byte)((height >> 8) & 0xFF);
        bytes[23] = (byte)(height & 0xFF);

        var fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, bytes);
    }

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
