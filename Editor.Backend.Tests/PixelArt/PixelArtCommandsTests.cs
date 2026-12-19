using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.PixelArt;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class PixelArtCommandsTests : IDisposable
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

    public PixelArtCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-pixelart-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        SaveTestScene();

        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _eventBus = new EventBus();
        _dirtyState = new DirtyState(_eventBus);
        _undoStack = new UndoStack();
        _session = new EditorSceneSession(_settings);
        _session.OpenProject(ProjectInfo());

        _catalog = new CommandCatalog();
        PixelArtCommands.Register(_catalog, new PixelArtToolService(_session));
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
    public async Task ListStartsEmptyAndListsCreatedDocumentsWithValidationSummary()
    {
        var empty = await Dispatch("pixelart.list", new { });
        Assert.True(empty.Success);
        Assert.Empty(empty.Output.GetProperty("documents").EnumerateArray());

        var created = await Dispatch("pixelart.create", new { name = "Slime", cellWidth = 8, cellHeight = 8, cols = 2, rows = 1 });
        Assert.True(created.Success);

        var result = await Dispatch("pixelart.list", new { });
        Assert.True(result.Success);
        var entry = Assert.Single(result.Output.GetProperty("documents").EnumerateArray());
        Assert.Equal("Content/Assets/PixelArt/Slime.pxgrid.yaml", entry.GetProperty("path").GetString());
        Assert.Equal("Slime", entry.GetProperty("name").GetString());
        Assert.Equal(8, entry.GetProperty("cellWidth").GetInt32());
        Assert.Equal(2, entry.GetProperty("cellCount").GetInt32());
        Assert.True(entry.GetProperty("ok").GetBoolean());
        Assert.Equal(0, entry.GetProperty("errorCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("error").ValueKind);
    }

    [Fact]
    public async Task CreateWritesAnAllTransparentGrid()
    {
        var result = await Dispatch("pixelart.create", new { name = "Slime", cellWidth = 4, cellHeight = 3, cols = 2, rows = 1 });

        Assert.True(result.Success);
        var path = result.Output.GetProperty("path").GetString();
        Assert.Equal("Content/Assets/PixelArt/Slime.pxgrid.yaml", path);
        Assert.True(File.Exists(Path.Combine(_root, "Content", "Assets", "PixelArt", "Slime.pxgrid.yaml")));

        var errors = result.Output.GetProperty("errors");
        Assert.Equal(JsonValueKind.Array, errors.ValueKind);
        Assert.Empty(errors.EnumerateArray());

        var document = result.Output.GetProperty("document");
        Assert.Equal("Slime", document.GetProperty("name").GetString());
        Assert.Equal(4, document.GetProperty("cellSize")[0].GetInt32());
        Assert.Equal(3, document.GetProperty("cellSize")[1].GetInt32());
        Assert.Equal(2, document.GetProperty("cells").GetArrayLength());
        var rows = document.GetProperty("cells")[0].GetProperty("rows");
        Assert.Equal("....", rows[0].GetString());
        // The palette reserves "." for transparency.
        Assert.Equal(JsonValueKind.Null, document.GetProperty("palette").GetProperty(".").ValueKind);
        // CamelCase bridge keys: snake_case never crosses the bridge.
        Assert.True(document.TryGetProperty("cellSize", out var cellSize) && cellSize.ValueKind == JsonValueKind.Array);
        Assert.False(document.TryGetProperty("cell_size", out _));
    }

    [Fact]
    public async Task CreateSuffixesNameCollisions()
    {
        var first = await Dispatch("pixelart.create", new { name = "Slime", cellWidth = 4, cellHeight = 4, cols = 1, rows = 1 });
        var second = await Dispatch("pixelart.create", new { name = "Slime", cellWidth = 4, cellHeight = 4, cols = 1, rows = 1 });

        Assert.Equal("Content/Assets/PixelArt/Slime.pxgrid.yaml", first!.Output.GetProperty("path").GetString());
        Assert.Equal("Content/Assets/PixelArt/Slime (2).pxgrid.yaml", second!.Output.GetProperty("path").GetString());
    }

    [Fact]
    public async Task GetReturnsTheDocumentWithNoErrors()
    {
        await Dispatch("pixelart.create", new { name = "Slime", cellWidth = 4, cellHeight = 4, cols = 1, rows = 1 });

        var result = await Dispatch("pixelart.get", new { relativePath = "Content/Assets/PixelArt/Slime.pxgrid.yaml" });

        Assert.True(result.Success);
        Assert.Equal("Content/Assets/PixelArt/Slime.pxgrid.yaml", result.Output.GetProperty("path").GetString());
        Assert.Equal("Slime", result.Output.GetProperty("document").GetProperty("name").GetString());
        Assert.Empty(result.Output.GetProperty("errors").EnumerateArray());
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task GetRejectsMissingAndEscapingPathsWithoutWriting()
    {
        var missing = await Dispatch("pixelart.get", new { relativePath = "Content/Assets/PixelArt/Missing.pxgrid.yaml" });
        Assert.False(missing.Success);
        Assert.Equal(CommandErrors.CommandFailed, missing.Error);

        var escaping = await Dispatch("pixelart.get", new { relativePath = "../../../Program" });
        Assert.False(escaping.Success);
        Assert.Equal(CommandErrors.CommandFailed, escaping.Error);
    }

    [Fact]
    public async Task SaveWritesValidDocumentsAndEmitsProjectFilesChanged()
    {
        var created = await CreateSlime();
        var document = PaintFirstCell(ParseDocument(created), "k", "#181425");
        var published = Subscribe();

        var result = await Dispatch("pixelart.save", new
        {
            relativePath = "Content/Assets/PixelArt/Slime.pxgrid.yaml",
            document,
        });

        Assert.True(result.Success);
        Assert.True(result.Output.GetProperty("ok").GetBoolean());
        Assert.Equal("Content/Assets/PixelArt/Slime.pxgrid.yaml", result.Output.GetProperty("path").GetString());
        Assert.Equal(new[] { EditorEventTypes.ProjectFilesChanged }, result.Events.Select(e => e.Type));
        Assert.All(result.Events, e => Assert.Equal("pixelart.save", e.Source));
        Assert.Equal(new[] { EditorEventTypes.ProjectFilesChanged }, published.Select(e => e.Type));

        var savedText = File.ReadAllText(Path.Combine(_root, "Content", "Assets", "PixelArt", "Slime.pxgrid.yaml"));
        Assert.Contains("k: \"#181425\"", savedText);
        AssertStateClean();
    }

    [Fact]
    public async Task SaveRejectsInvalidDocumentsWithoutWritingOrInventingColors()
    {
        var created = await CreateSlime();
        var document = PaintFirstCell(ParseDocument(created), "z", null); // 'z' has no palette entry
        var published = Subscribe();

        var result = await Dispatch("pixelart.save", new
        {
            relativePath = "Content/Assets/PixelArt/Slime.pxgrid.yaml",
            document,
        });

        // The rejected save throws (like spritesheet.save) so no
        // ProjectFilesChanged fires and the response carries the reason.
        Assert.False(result.Success);
        Assert.Contains("unknown palette token 'z'", result.Message);

        Assert.Empty(published.Where(e => e.Type == EditorEventTypes.ProjectFilesChanged));
        // The create step wrote a blank file; the rejected save must not have painted 'z' into it.
        Assert.DoesNotContain("zzzzzzzz", File.ReadAllText(Path.Combine(_root, "Content", "Assets", "PixelArt", "Slime.pxgrid.yaml")));
    }

    [Fact]
    public async Task ValidateReturnsStructuredErrorsForUnsavedDocuments()
    {
        var created = await CreateSlime();
        var document = PaintFirstCell(ParseDocument(created), "z", null);

        var result = await Dispatch("pixelart.validate", new { document });

        Assert.True(result.Success);
        Assert.False(result.Output.GetProperty("ok").GetBoolean());
        Assert.NotEmpty(result.Output.GetProperty("errors").EnumerateArray());
        Assert.Empty(result.Events);
        AssertStateClean();
    }

    [Fact]
    public async Task ValidateAcceptsCleanDocuments()
    {
        var created = await CreateSlime();
        var document = ParseDocument(created);

        var result = await Dispatch("pixelart.validate", new { document });

        Assert.True(result.Output.GetProperty("ok").GetBoolean());
        Assert.Empty(result.Output.GetProperty("errors").EnumerateArray());
    }

    [Fact]
    public async Task ExportPngWritesCellTilemapAndSheetPngs()
    {
        var created = await CreateSlime();
        var document = PaintFirstCell(ParseDocument(created), "r", "#FF0000");
        await Dispatch("pixelart.save", new { relativePath = "Content/Assets/PixelArt/Slime.pxgrid.yaml", document });

        var cell = await Dispatch("pixelart.exportPng", new
        {
            sourceRelativePath = "Content/Assets/PixelArt/Slime.pxgrid.yaml",
            kind = "cell",
            cellId = 0,
            targetRelativePath = "slime_cell0",
        });
        Assert.True(cell.Success);
        Assert.True(cell.Output.GetProperty("ok").GetBoolean());
        Assert.Equal("Content/Assets/Textures/slime_cell0.png", cell.Output.GetProperty("path").GetString());
        Assert.Equal(8, cell.Output.GetProperty("width").GetInt32());
        Assert.Equal(8, cell.Output.GetProperty("height").GetInt32());

        var sheet = await Dispatch("pixelart.exportPng", new
        {
            sourceRelativePath = "Content/Assets/PixelArt/Slime.pxgrid.yaml",
            kind = "sheet",
            strip = "horizontal",
            targetRelativePath = "slime_sheet",
        });
        Assert.Equal(16, sheet.Output.GetProperty("width").GetInt32());

        var cellBytes = File.ReadAllBytes(Path.Combine(_root, "Content", "Assets", "Textures", "slime_cell0.png"));
        AssertPng(cellBytes, 8, 8);
        var sheetBytes = File.ReadAllBytes(Path.Combine(_root, "Content", "Assets", "Textures", "slime_sheet.png"));
        AssertPng(sheetBytes, 16, 8);
    }

    [Fact]
    public async Task ExportPngEmitsProjectFilesChanged()
    {
        var created = await CreateSlime();
        var document = ParseDocument(created);
        await Dispatch("pixelart.save", new { relativePath = "Content/Assets/PixelArt/Slime.pxgrid.yaml", document });
        var published = Subscribe();

        var result = await Dispatch("pixelart.exportPng", new
        {
            sourceRelativePath = "Content/Assets/PixelArt/Slime.pxgrid.yaml",
            kind = "cell",
            cellId = 0,
            targetRelativePath = "slime_cell0",
        });

        Assert.True(result.Success);
        Assert.Equal(new[] { EditorEventTypes.ProjectFilesChanged }, result.Events.Select(e => e.Type));
        Assert.Equal(new[] { EditorEventTypes.ProjectFilesChanged }, published.Select(e => e.Type));
        AssertStateClean();
    }

    [Fact]
    public async Task ExportPngRejectsInvalidSourcesAndUnknownKinds()
    {
        var created = await CreateSlime();
        var document = PaintFirstCell(ParseDocument(created), "z", null);
        await Dispatch("pixelart.save", new { relativePath = "Content/Assets/PixelArt/Slime.pxgrid.yaml", document });

        // The invalid save was rejected, so a fresh export source does not exist on disk.
        var noFile = await Dispatch("pixelart.exportPng", new
        {
            sourceRelativePath = "Content/Assets/PixelArt/NeverCreated.pxgrid.yaml",
            kind = "cell",
            cellId = 0,
            targetRelativePath = "nope",
        });
        Assert.False(noFile.Success);

        // A clean document but unknown export kind.
        await Dispatch("pixelart.create", new { name = "Clean", cellWidth = 4, cellHeight = 4, cols = 1, rows = 1 });
        var badKind = await Dispatch("pixelart.exportPng", new
        {
            sourceRelativePath = "Content/Assets/PixelArt/Clean.pxgrid.yaml",
            kind = "collage",
            targetRelativePath = "nope",
        });
        Assert.False(badKind.Success);
    }

    [Fact]
    public async Task TilemapDocumentsRoundTripThroughGet()
    {
        await Dispatch("pixelart.create", new { name = "Moss", cellWidth = 4, cellHeight = 4, cols = 1, rows = 1 });

        // Patch the JSON document with a tile bank + tilemap.
        var patched = """
            {
              "name": "Moss",
              "cellSize": [4, 4],
              "gridSize": [1, 1],
              "palette": { ".": null, "k": "#181425" },
              "tiles": [ { "id": "moss_top", "rows": ["kkkk", "k..k", "k..k", "kkkk"] } ],
              "tilemap": { "cols": 2, "rows": 1, "cells": [ { "x": 0, "y": 0, "tile": "moss_top", "flipX": false, "flipY": false, "rot90": 0 }, { "x": 1, "y": 0, "tile": "moss_top", "flipX": true, "flipY": false, "rot90": 1 } ] },
              "cells": [ { "id": 0, "rows": ["....", "....", "....", "...."] } ]
            }
            """;
        await Dispatch("pixelart.save", new
        {
            relativePath = "Content/Assets/PixelArt/Moss.pxgrid.yaml",
            document = JsonSerializer.Deserialize<JsonElement>(patched),
        });

        var result = await Dispatch("pixelart.get", new { relativePath = "Content/Assets/PixelArt/Moss.pxgrid.yaml" });
        Assert.True(result.Success);
        var reloaded = result.Output.GetProperty("document");
        Assert.Equal("moss_top", reloaded.GetProperty("tiles")[0].GetProperty("id").GetString());
        Assert.Equal(2, reloaded.GetProperty("tilemap").GetProperty("cells").GetArrayLength());
        Assert.Equal(1, reloaded.GetProperty("tilemap").GetProperty("cells")[1].GetProperty("rot90").GetInt32());
        Assert.True(reloaded.GetProperty("tilemap").GetProperty("cells")[1].GetProperty("flipX").GetBoolean());
        Assert.Empty(result.Output.GetProperty("errors").EnumerateArray());
    }

    [Fact]
    public async Task TilemapExportsComposeFlipsAndRotation()
    {
        var patched = """
            {
              "name": "Moss",
              "cellSize": [2, 2],
              "palette": { ".": null, "a": "#010203", "b": "#040506" },
              "tiles": [ { "id": "t", "rows": ["ab", ".."] } ],
              "tilemap": { "cols": 2, "rows": 1, "cells": [ { "x": 0, "y": 0, "tile": "t", "flipX": false, "flipY": false, "rot90": 0 }, { "x": 1, "y": 0, "tile": "t", "flipX": false, "flipY": false, "rot90": 1 } ] },
              "cells": [ { "id": 0, "rows": ["..", ".."] } ]
            }
            """;
        var saved = await Dispatch("pixelart.save", new
        {
            relativePath = "Content/Assets/PixelArt/Moss.pxgrid.yaml",
            document = JsonSerializer.Deserialize<JsonElement>(patched),
        });
        Assert.True(saved.Output.GetProperty("ok").GetBoolean(), JsonSerializer.Serialize(saved.Output.GetProperty("errors")));

        var result = await Dispatch("pixelart.exportPng", new
        {
            sourceRelativePath = "Content/Assets/PixelArt/Moss.pxgrid.yaml",
            kind = "tilemap",
            targetRelativePath = "moss_map",
        });

        Assert.True(result.Success);
        Assert.Equal(4, result.Output.GetProperty("width").GetInt32());
        Assert.Equal(2, result.Output.GetProperty("height").GetInt32());
        var bytes = File.ReadAllBytes(Path.Combine(_root, "Content", "Assets", "Textures", "moss_map.png"));
        AssertPng(bytes, 4, 2);
    }

    private async Task<CommandResult?> CreateSlime()
        => await Dispatch("pixelart.create", new { name = "Slime", cellWidth = 8, cellHeight = 8, cols = 2, rows = 1 });

    private JsonElement ParseDocument(CommandResult? result)
        => result!.Output.GetProperty("document").Clone();

    /// <summary>
    /// Replaces the first cell's top row with <paramref name="token"/> repeated,
    /// the way the editor paints through the bridge DTO. With
    /// <paramref name="hex"/> the token joins the palette; with null the token
    /// stays unknown (used to exercise rejection paths).
    /// </summary>
    private static JsonElement PaintFirstCell(JsonElement document, string token, string? hex)
    {
        var width = document.GetProperty("cellSize")[0].GetInt32();
        var height = document.GetProperty("cellSize")[1].GetInt32();

        var palette = new Dictionary<string, object?> { ["."] = null };
        if (hex is not null)
        {
            palette[token] = hex;
        }

        var cells = new List<object>();
        foreach (var cell in document.GetProperty("cells").EnumerateArray())
        {
            var id = cell.GetProperty("id").GetInt32();
            var rows = cell.GetProperty("rows").EnumerateArray()
                .Select(row => row.GetString()!)
                .ToList();
            if (id == 0)
            {
                rows[0] = new string(token[0], width);
            }

            cells.Add(new { id, rows });
        }

        int[]? gridSize = null;
        if (document.TryGetProperty("gridSize", out var gridSizeElement) && gridSizeElement.ValueKind == JsonValueKind.Array)
        {
            gridSize = new[] { gridSizeElement[0].GetInt32(), gridSizeElement[1].GetInt32() };
        }

        var patched = new
        {
            name = document.GetProperty("name").GetString(),
            cellSize = new[] { width, height },
            gridSize,
            palette,
            cells,
        };
        return JsonSerializer.SerializeToElement(patched);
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

    private static void AssertPng(byte[] bytes, int width, int height)
    {
        Assert.True(bytes.Length >= 24);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, bytes[..8]);
        Assert.Equal((bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19], width);
        Assert.Equal((bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23], height);
        Assert.Equal(8, bytes[24]);  // bit depth
        Assert.Equal(6, bytes[25]);  // color type: RGBA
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
