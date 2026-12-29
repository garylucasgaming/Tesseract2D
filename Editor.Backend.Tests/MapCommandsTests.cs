using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Maps;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the React tilemap tool. All tile identity/value state must stay
/// inside the live Map; command results carry DTOs, never a Map or DataComponent.
/// </summary>
public sealed class MapCommandsTests
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";
    private const string DatabaseName = "Tiles";
    private const string TexturePath = "Assets/Textures/tiles.png";
    private const string FirstRowId = "11111111-1111-4111-8111-111111111111";
    private const string SecondRowId = "22222222-2222-4222-8222-222222222222";
    private const string UnknownRowId = "99999999-9999-4999-8999-999999999999";
    private const string TextureDataUrlPrefix = "data:image/png;base64,";

    private static readonly byte[] MinimalPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00,
    ];

    /// <summary>Header-only 5×4 PNG for the guttered spritesheet binding tests.</summary>
    private static readonly byte[] GutteredSheetPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x05, 0x00, 0x00, 0x00, 0x04,
        0x08, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00,
    ];

    private static readonly string[] MapCommandIds =
    {
        "map.list",
        "map.select",
        "map.setActive",
        "map.create",
        "map.delete",
        "map.duplicate",
        "map.rename",
        "map.resize",
        "map.reorder",
        "map.setEnabled",
        "map.gridType.set",
        // M2: write the map's spritesheet/tile-database references.
        "map.tileset.set",
        "map.tileset.clear",
        "map.database.set",
        // Phase 6b tilemap runtime systems: per-map collision gate.
        "map.collision.setEnabled",
        // R1 raycast sector data model: geometry opt-in + sector fields write.
        "map.raycastGeometry.setEnabled",
        "map.sector.set",
        "map.paint.mode.set",
        "map.tool.set",
        "map.tool.brush",
        "map.undo",
        "map.redo",
        "map.tile.custom-value.set",
        "map.tile.data.get",
        "map.tile.data.set",
        "map.tile.row-data.set",
        "map.tile.select",
        "map.tile.size",
        "map.tile.type.set",
        "map.tile.value.set",
        // Bulk tile painting: 2D raw-grid writes and uniform rect fills.
        "map.tile.values.set",
        "map.tile.rect.fill",
        // One-shot satisfaction of the whole tile paint gate.
        "tilemap.enablepaintmode",
        // Phase 4b smart tiling: the ruleset lifecycle registers through the
        // map command surface.
        "map.ruleset.get",
        "map.ruleset.create",
        "map.ruleset.load",
        "map.ruleset.set",
        "map.ruleset.save",
        "map.ruleset.family.add",
        "map.ruleset.family.update",
        "map.ruleset.family.remove",
        "map.ruleset.family.override.set",
        "map.ruleset.family.override.remove",
        "map.ruleset.family.variant.set",
        "map.ruleset.family.variant.remove",
        // Phase 5 animated tiles: per-sheet-tile animations live in the same
        // ruleset asset (map.ruleset.get carries the current animations).
        "map.ruleset.animation.set",
        "map.ruleset.animation.remove",
    };

    [Fact]
    public async Task MapListReturnsSceneMapsAndActiveMap()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "map.list", new { });

        Assert.True(result.Success, result.Error);
        Assert.Equal("TestMap", result.Output.GetProperty("activeMapName").GetString());
        var maps = result.Output.GetProperty("maps").EnumerateArray().ToArray();
        Assert.Equal(2, maps.Length);
        Assert.Contains(maps, map =>
            map.GetProperty("name").GetString() == "TestMap" &&
            map.GetProperty("width").GetInt32() == 25 &&
            map.GetProperty("height").GetInt32() == 19 &&
            map.GetProperty("texturePath").GetString() == TexturePath &&
            map.GetProperty("databaseName").GetString() == DatabaseName &&
            map.GetProperty("active").GetBoolean());
        Assert.Contains(maps, map => map.GetProperty("name").GetString() == "Second" &&
            map.GetProperty("width").GetInt32() == 8 && map.GetProperty("height").GetInt32() == 6);
        Assert.Empty(result.Events);
    }

    [Fact]
    public async Task MapSelectChangesActiveMapAndReturnsItsPicker()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var selected = await Dispatch(dispatcher, "map.select", new { mapName = "Second" });

        Assert.True(selected.Success, selected.Error);
        Assert.Equal("Second", selected.Output.GetProperty("mapName").GetString());
        Assert.Equal(8, selected.Output.GetProperty("gridWidth").GetInt32());
        Assert.Equal(6, selected.Output.GetProperty("gridHeight").GetInt32());

        var sized = await Dispatch(dispatcher, "map.tile.size", new { tileSize = 32, scale = 1 });
        Assert.True(sized.Success, sized.Error);
        Assert.Equal("Second", sized.Output.GetProperty("mapName").GetString());
    }

    [Fact]
    public async Task MapListIncludesPickerWithLoadableTextureDataUrl()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, _) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "map.list", new { });

        Assert.True(result.Success, result.Error);
        var picker = result.Output.GetProperty("picker");
        Assert.Equal(1, picker.GetProperty("textureWidth").GetInt32());
        Assert.Equal(1, picker.GetProperty("textureHeight").GetInt32());

        var dataUrl = picker.GetProperty("textureDataUrl").GetString() ?? string.Empty;
        Assert.StartsWith(TextureDataUrlPrefix, dataUrl, StringComparison.Ordinal);
        var png = Convert.FromBase64String(dataUrl.Substring(TextureDataUrlPrefix.Length));
        Assert.Equal(MinimalPng, png);
        Assert.DoesNotContain(published, item => item.Type == EditorEventTypes.DirtyStateChanged);
    }

    [Fact]
    public async Task PickerReadCommandsDoNotMarkDirtyButMapSelectEmitsGeometry()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var map = session.RequireActiveScene().ActiveMap;
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);
        var mapChangedBefore = published.Count(item => item.Type == EditorEventTypes.MapTileChanged);

        var list = await Dispatch(dispatcher, "map.list", new { });
        var selected = await Dispatch(dispatcher, "map.select", new { mapName = "TestMap" });

        Assert.True(list.Success, list.Error);
        Assert.True(selected.Success, selected.Error);
        Assert.True(list.Output.TryGetProperty("picker", out _));
        Assert.True(selected.Output.TryGetProperty("picker", out _));
        Assert.Equal(32, map.TileSize);
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));

        // map.select emits MapTileChanged (geometry only, no dirty state) so the
        // native paint router learns the new map's grid when the map changes.
        Assert.Equal(mapChangedBefore + 1, published.Count(item => item.Type == EditorEventTypes.MapTileChanged));
        Assert.Equal("map.select", published.Last(item => item.Type == EditorEventTypes.MapTileChanged).Source);
    }

    [Fact]
    public async Task MapTileTypeSetRejectsUnknownRowWithoutMutatingMapOrScale()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var setup = await Dispatch(dispatcher, "map.tile.size", new { tileSize = 16, scale = 2 });
        Assert.True(setup.Success, setup.Error);

        var before = await Dispatch(dispatcher, "map.list", new { });
        Assert.Equal(2, before.Output.GetProperty("picker").GetProperty("scale").GetDouble());
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);

        var rejected = await Dispatch(dispatcher, "map.tile.type.set", new
        {
            tileIndex = 1,
            rowId = UnknownRowId,
        });

        Assert.False(rejected.Success);
        Assert.Contains("Unknown tile row id", FailureMessage(published));
        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(16, map.TileSize);
        var after = await Dispatch(dispatcher, "map.list", new { });
        Assert.Equal(2, after.Output.GetProperty("picker").GetProperty("scale").GetDouble());
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));
    }

    [Fact]
    public async Task MapTileTypeSetRejectsNegativeTileIndexWithoutMutatingMap()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);

        var rejected = await Dispatch(dispatcher, "map.tile.type.set", new
        {
            tileIndex = -1,
            rowId = FirstRowId,
        });

        Assert.False(rejected.Success);
        Assert.Contains("tileIndex", FailureMessage(published));
        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(32, map.TileSize);
        Assert.False(map.TileIndexDataDictionary.ContainsKey(-1));
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));
    }

    [Fact]
    public async Task MapTileCustomValueSetRejectsOutOfRangeValueWithoutMutatingMap()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);

        var rejected = await Dispatch(dispatcher, "map.tile.custom-value.set", new
        {
            tileIndex = 1,
            value = -10000,
        });

        Assert.False(rejected.Success);
        Assert.Contains("value", FailureMessage(published));
        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(32, map.TileSize);
        Assert.Equal(11, map.TileProperties[1]);
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));
    }

    [Fact]
    public async Task MapTileSizeAppliesScaleToPickerCellGrid()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);

        var sized = await Dispatch(dispatcher, "map.tile.size", new { tileSize = 16, scale = 2 });
        Assert.True(sized.Success, sized.Error);
        var valued = await Dispatch(dispatcher, "map.tile.custom-value.set", new { tileIndex = 1, value = 7 });
        Assert.True(valued.Success, valued.Error);
        var result = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 1, rowId = FirstRowId });

        Assert.True(result.Success, result.Error);
        Assert.Equal(16, result.Output.GetProperty("tileSize").GetInt32());
        Assert.Equal(2, result.Output.GetProperty("scale").GetDouble());
        Assert.Equal(32, result.Output.GetProperty("cellPixels").GetInt32());
        Assert.Equal(25, result.Output.GetProperty("gridWidth").GetInt32());
        Assert.Equal(19, result.Output.GetProperty("gridHeight").GetInt32());
        Assert.Equal(475, result.Output.GetProperty("cellCount").GetInt32());
        Assert.Equal(TexturePath, result.Output.GetProperty("texturePath").GetString());
        Assert.Equal(DatabaseName, result.Output.GetProperty("databaseName").GetString());
        Assert.Contains(FirstRowId, result.Output.GetProperty("rowIds").EnumerateArray()
            .Select(id => id.GetString()));
        Assert.Equal(7, result.Output.GetProperty("values").GetProperty("1").GetInt32());
    }

    [Fact]
    public async Task PaintPrimitiveStoresSelectedRowIdAndValueInMapCell()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var paintMode = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(paintMode.Success, paintMode.Error);

        var size = await Dispatch(harness.Dispatcher, "map.tile.size", new { tileSize = 32, scale = 1 });
        Assert.True(size.Success, size.Error);
        var value = await Dispatch(harness.Dispatcher, "map.tile.custom-value.set", new { tileIndex = 1, value = 7 });
        Assert.True(value.Success, value.Error);
        var bound = await Dispatch(harness.Dispatcher, "map.tile.type.set", new { tileIndex = 1, rowId = FirstRowId });
        Assert.True(bound.Success, bound.Error);

        // The paint primitive is the retained internal write path (viewport painting);
        // the user-facing "map.tile.paint" command was removed in the tilemap trim.
        var painted = harness.Service.Paint(new CellRequest { X = 2, Y = 3 });

        Assert.Equal("TestMap", painted.MapName);
        Assert.Equal(2, painted.X);
        Assert.Equal(3, painted.Y);
        Assert.Equal(FirstRowId, painted.RowId);
        Assert.Equal(7, painted.Value);

        var map = harness.Session.RequireActiveScene().ActiveMap;
        Assert.Equal(7, map.GetGridValue(2, 3));
        Assert.Equal(Guid.Parse(FirstRowId), map.GetTileDataId(2, 3));
        Assert.Equal(TexturePath, map.TileSetPath);
        Assert.Equal(7, map.GetCustomValueForTile(1));
    }

    [Fact]
    public async Task MapTileValueSetUpdatesCellWithoutChangingTexture()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var paintMode = await Dispatch(dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(paintMode.Success, paintMode.Error);

        var result = await Dispatch(dispatcher, "map.tile.value.set", new { x = 4, y = 5, value = 99 });

        Assert.True(result.Success, result.Error);
        Assert.Equal(99, result.Output.GetProperty("value").GetInt32());
        Assert.Equal(4, result.Output.GetProperty("x").GetInt32());
        Assert.Equal(5, result.Output.GetProperty("y").GetInt32());

        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(99, map.GetGridValue(4, 5));
        Assert.Equal(TexturePath, map.TileSetPath);
        Assert.Contains(EditorEventTypes.MapTileChanged, published.Select(item => item.Type));
    }

    [Fact]
    public async Task TilemapEnablePaintModeSatisfiesTheWholeGate()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        // Start from the gate's refused state: Translate viewport mode and a
        // closed Tilemap tool (the harness pre-configures the opposite).
        harness.Modes.Set(ViewportToolModes.Translate);
        Assert.True(harness.Tools.Close(BuiltInToolIds.Tilemap));
        Assert.False(harness.Service.EffectivePaintMode);

        var enabled = await Dispatch(harness.Dispatcher, "tilemap.enablepaintmode", new { });

        Assert.True(enabled.Success, enabled.Error);
        Assert.Equal(ViewportToolModes.TilePaint, harness.Modes.Mode);
        Assert.True(harness.Tools.IsOpen(BuiltInToolIds.Tilemap));
        Assert.True(harness.Service.EffectivePaintMode);
        Assert.True(enabled.Output.GetProperty("paintMode").GetBoolean());
        Assert.Contains(EditorEventTypes.MapPaintModeChanged, harness.Published.Select(item => item.Type));
    }

    [Fact]
    public async Task TileValuesSetWritesBulkRowsAsOneUndoEntry()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        harness.Service.UndoStackOverride = new UndoStack();
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);

        var result = await Dispatch(harness.Dispatcher, "map.tile.values.set", new
        {
            rows = new[]
            {
                new[] { 7, 0, 11 },
                new[] { 0, 7, 7 },
            },
            x0 = 2,
            y0 = 3,
        });

        Assert.True(result.Success, result.Error);
        Assert.Equal(4, result.Output.GetProperty("changed").GetInt32());
        var map = harness.Session.RequireActiveScene().ActiveMap;
        Assert.Equal(7, map.GetGridValue(2, 3));
        Assert.Equal(0, map.GetGridValue(3, 3));
        Assert.Equal(11, map.GetGridValue(4, 3));
        Assert.Equal(0, map.GetGridValue(2, 4));
        Assert.Equal(7, map.GetGridValue(3, 4));
        Assert.Equal(7, map.GetGridValue(4, 4));

        // The whole batch is ONE undo entry: a single map.undo restores every
        // written cell.
        var undo = await Dispatch(harness.Dispatcher, "map.undo", new { });
        Assert.True(undo.Success, undo.Error);
        Assert.Equal(0, map.GetGridValue(2, 3));
        Assert.Equal(0, map.GetGridValue(3, 4));
        Assert.Equal(0, map.GetGridValue(4, 4));
    }

    [Fact]
    public async Task TileValuesSetRejectsOutOfBoundsWithoutPartialWrites()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);

        var before = harness.Session.RequireActiveScene().ActiveMap.GetGridValue(24, 18);

        var result = await Dispatch(harness.Dispatcher, "map.tile.values.set", new
        {
            rows = new[]
            {
                new[] { 7, 7 },
                new[] { 7, 7, 7 },
            },
            x0 = 23,
            y0 = 17,
        });

        Assert.False(result.Success);
        // The error names the first offending row/cell.
        Assert.Contains("Row 1", FailureMessage(harness.Published));
        // Nothing was written.
        Assert.Equal(before, harness.Session.RequireActiveScene().ActiveMap.GetGridValue(24, 18));
    }

    [Fact]
    public async Task TileRectFillWritesUniformRectAsOneUndoEntry()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        harness.Service.UndoStackOverride = new UndoStack();
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);

        var result = await Dispatch(harness.Dispatcher, "map.tile.rect.fill", new
        {
            x = 1,
            y = 1,
            width = 3,
            height = 2,
            value = 11,
        });

        Assert.True(result.Success, result.Error);
        Assert.Equal(6, result.Output.GetProperty("changed").GetInt32());
        var map = harness.Session.RequireActiveScene().ActiveMap;
        for (var y = 1; y < 3; y++)
        {
            for (var x = 1; x < 4; x++)
            {
                Assert.Equal(11, map.GetGridValue(x, y));
            }
        }

        // Outside the rect nothing changed.
        Assert.Equal(0, map.GetGridValue(0, 1));
        Assert.Equal(0, map.GetGridValue(4, 2));

        var undo = await Dispatch(harness.Dispatcher, "map.undo", new { });
        Assert.True(undo.Success, undo.Error);
        Assert.Equal(0, map.GetGridValue(1, 1));
        Assert.Equal(0, map.GetGridValue(3, 2));
    }

    [Fact]
    public async Task TilesetSetBindsSpritesheetAndStoresCellMetrics()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);

        // Fixture assets: a 5×4 texture and a guttered .sprsheet over it —
        // 2×2 cells with 1px spacing → 2 columns × 1 row of cells.
        var texturesRoot = Path.Combine(fixture.RootPath, "Content", "Assets", "Textures");
        File.WriteAllBytes(Path.Combine(texturesRoot, "sheet.png"), GutteredSheetPng);
        var sheetsRoot = Path.Combine(fixture.RootPath, "Content", "Assets", "Spritesheets");
        Directory.CreateDirectory(sheetsRoot);
        SpritesheetSerializer.Save(new Spritesheet
        {
            Name = "TestSheet",
            TexturePath = "Assets/Textures/sheet.png",
            CellWidth = 2,
            CellHeight = 2,
            Spacing = 1,
            Margin = 0,
        }, Path.Combine(sheetsRoot, "TestSheet.sprsheet"));

        // Bare .sprsheet asset key form.
        var bound = await Dispatch(harness.Dispatcher, "map.tileset.set", new { mapName = "Second", tilesetPath = "TestSheet" });
        Assert.True(bound.Success, bound.Error);

        var map = harness.Session.RequireActiveScene().GetMapByName("Second")!;
        Assert.Equal("Assets/Textures/sheet.png", map.TileSetPath);
        Assert.Equal("Content/Assets/Spritesheets/TestSheet.sprsheet", map.SprSheetPath);
        Assert.Equal(2, map.SprCellWidth);
        Assert.Equal(2, map.SprCellHeight);
        Assert.Equal(1, map.SprSpacing);
        Assert.Equal(0, map.SprMargin);

        // The mismatch (tile size 32 vs 2×2 cells) surfaces as a picker warning
        // for the bound map (the tileset.set response carries the ACTIVE map's
        // picker, so select Second to read its warnings).
        var selected = await Dispatch(harness.Dispatcher, "map.select", new { mapName = "Second" });
        Assert.True(selected.Success, selected.Error);
        var warnings = selected.Output.GetProperty("picker").GetProperty("warnings").EnumerateArray()
            .Select(item => item.GetString() ?? string.Empty)
            .ToArray();
        Assert.Contains(warnings, warning => warning.Contains("spritesheet", StringComparison.OrdinalIgnoreCase));

        // Binding a plain texture afterwards clears the spritesheet binding.
        var texture = await Dispatch(harness.Dispatcher, "map.tileset.set", new { mapName = "Second", tilesetPath = "tiles.png" });
        Assert.True(texture.Success, texture.Error);
        Assert.Equal("tiles.png", map.TileSetPath);
        Assert.Equal(string.Empty, map.SprSheetPath);
        Assert.Equal(0, map.SprCellWidth);
    }

    [Fact]
    public async Task TilesetSetResolvesPathFormSpritesheet()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var texturesRoot = Path.Combine(fixture.RootPath, "Content", "Assets", "Textures");
        File.WriteAllBytes(Path.Combine(texturesRoot, "sheet.png"), GutteredSheetPng);
        var sheetsRoot = Path.Combine(fixture.RootPath, "Content", "Assets", "Spritesheets");
        Directory.CreateDirectory(sheetsRoot);
        SpritesheetSerializer.Save(new Spritesheet
        {
            Name = "TestSheet",
            TexturePath = "Assets/Textures/sheet.png",
            CellWidth = 2,
            CellHeight = 2,
        }, Path.Combine(sheetsRoot, "TestSheet.sprsheet"));

        var bound = await Dispatch(
            harness.Dispatcher, "map.tileset.set",
            new { mapName = "Second", tilesetPath = "Content/Assets/Spritesheets/TestSheet.sprsheet" });

        Assert.True(bound.Success, bound.Error);
        var map = harness.Session.RequireActiveScene().GetMapByName("Second")!;
        Assert.Equal(2, map.SprCellWidth);
        Assert.Equal(2, map.SprCellHeight);
    }

    [Fact]
    public async Task TilesetSetReportsMissingSpritesheetInsteadOfBindingTexture()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);

        var missing = await Dispatch(harness.Dispatcher, "map.tileset.set", new { mapName = "Second", tilesetPath = "Missing.sprsheet" });

        Assert.False(missing.Success);
        Assert.Contains("Missing.sprsheet", FailureMessage(harness.Published));
    }

    [Fact]
    public async Task MapCommandsRejectUnknownRowsMapsAndCellsWithReadableErrors()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var dispatcher = harness.Dispatcher;
        var published = harness.Published;

        var unknownRow = await Dispatch(dispatcher, "map.tile.type.set", new
        {
            tileIndex = 1,
            rowId = UnknownRowId,
        });
        Assert.False(unknownRow.Success);
        Assert.Contains("Unknown tile row id", FailureMessage(published));

        var missingMap = await Dispatch(dispatcher, "map.select", new { mapName = "Missing" });
        Assert.False(missingMap.Success);
        Assert.Contains("Unknown map", FailureMessage(published));

        var setup = await Dispatch(dispatcher, "map.tile.custom-value.set", new { tileIndex = 1, value = 7 });
        Assert.True(setup.Success, setup.Error);
        var bound = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 1, rowId = FirstRowId });
        Assert.True(bound.Success, bound.Error);
        var paintMode = await Dispatch(dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(paintMode.Success, paintMode.Error);

        var outOfBounds = Assert.Throws<InvalidOperationException>(
            () => harness.Service.Paint(new CellRequest { X = 99, Y = 3 }));
        Assert.Contains("outside map bounds", outOfBounds.Message);

        var badSize = await Dispatch(dispatcher, "map.tile.size", new { tileSize = 0, scale = 1 });
        Assert.False(badSize.Success);
        Assert.Contains("tileSize", FailureMessage(published));
    }

    [Fact]
    public async Task PaintPrimitiveRejectsMissingSelectedRow()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var paintMode = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(paintMode.Success, paintMode.Error);

        var result = Assert.Throws<InvalidOperationException>(
            () => harness.Service.Paint(new CellRequest { X = 1, Y = 1 }));

        Assert.Contains("No tile row is selected", result.Message);
    }

    [Fact]
    public async Task MapTileTypeSetBindsSelectedTileWithoutChangingSizeOrCell()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 3, rowId = FirstRowId });

        Assert.True(result.Success, result.Error);
        var picker = result.Output;
        Assert.Equal(3, picker.GetProperty("selectedTileIndex").GetInt32());
        Assert.Equal(FirstRowId, picker.GetProperty("selectedRowId").GetString());
        Assert.Equal(32, picker.GetProperty("tileSize").GetInt32());
        Assert.Equal(1, picker.GetProperty("scale").GetDouble());
        var values = picker.GetProperty("values");
        Assert.Equal(11, values.GetProperty("1").GetInt32());
        Assert.False(values.TryGetProperty("3", out _));

        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(0, map.GetGridValue(0, 0));
        Assert.Equal(Guid.Parse(FirstRowId), map.TileIndexDataDictionary[3].AssetID);
        Assert.Contains(published, item =>
            item.Type == EditorEventTypes.MapTileChanged && item.Source == "map.tile.type.set");
        Assert.Contains(published, item =>
            item.Type == EditorEventTypes.DirtyStateChanged && item.Source == "map.tile.type.set");
    }

    [Fact]
    public async Task MapTileCustomValueSetWritesTilePropertyNotGridCell()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "map.tile.custom-value.set", new { tileIndex = 3, value = 17 });

        Assert.True(result.Success, result.Error);
        var picker = result.Output;
        Assert.Equal(3, picker.GetProperty("selectedTileIndex").GetInt32());
        Assert.Equal(17, picker.GetProperty("values").GetProperty("3").GetInt32());

        var map = session.RequireActiveScene().ActiveMap;
        Assert.Equal(17, map.TileProperties[3]);
        Assert.Equal(11, map.TileProperties[1]);
        Assert.Equal(0, map.GetGridValue(0, 0));
    }

    [Fact]
    public async Task MapPaintModeSetIsNonMutatingAndEmitsModeEvent()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, _) = CreateDispatcher(fixture);
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);

        var result = await Dispatch(dispatcher, "map.paint.mode.set", new { enabled = true });

        Assert.True(result.Success, result.Error);
        Assert.True(result.Output.GetProperty("paintMode").GetBoolean());
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));
        var changed = published.Last(item => item.Type == EditorEventTypes.MapPaintModeChanged);
        Assert.Equal("map.paint.mode.set", changed.Source);
        Assert.True(changed.Payload.GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task PaintRejectedWhenTilemapToolClosed()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        Assert.True(harness.Service.EffectivePaintMode);
        harness.Tools.Close(BuiltInToolIds.Tilemap);

        // The retained paint primitive keeps the same gate as the removed command had.
        var paint = Assert.Throws<CommandBlockedException>(
            () => harness.Service.Paint(new CellRequest { X = 1, Y = 1 }));
        var setValue = await Dispatch(harness.Dispatcher, "map.tile.value.set", new { x = 1, y = 1, value = 7 });

        Assert.Contains("requires Tile Paint mode", paint.Message);
        Assert.False(setValue.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, setValue.Error);
        Assert.Equal(0, harness.Session.RequireActiveScene().ActiveMap.GetGridValue(1, 1));
    }

    [Fact]
    public async Task PaintRejectedWhenToggleIsOff()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);

        var paint = Assert.Throws<CommandBlockedException>(
            () => harness.Service.Paint(new CellRequest { X = 1, Y = 1 }));
        var setValue = await Dispatch(harness.Dispatcher, "map.tile.value.set", new { x = 1, y = 1, value = 7 });

        Assert.False(harness.Service.EffectivePaintMode);
        Assert.Contains("requires Tile Paint mode", paint.Message);
        Assert.Equal(CommandErrors.EditorCommandBlocked, setValue.Error);
    }

    [Fact]
    public async Task PaintRejectedWhenViewportModeIsNotTilePaint()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        harness.Modes.Set(ViewportToolModes.Translate);

        var paint = Assert.Throws<CommandBlockedException>(
            () => harness.Service.Paint(new CellRequest { X = 1, Y = 1 }));

        Assert.Contains("requires Tile Paint mode", paint.Message);
    }

    [Fact]
    public async Task PaintRejectedWhileSimulationIsPlaying()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        var play = harness.Session.Play();
        Assert.Equal(SimulationModes.Playing, play.Mode);

        var paint = Assert.Throws<CommandBlockedException>(
            () => harness.Service.Paint(new CellRequest { X = 1, Y = 1 }));

        Assert.Contains("requires Tile Paint mode", paint.Message);
    }

    [Fact]
    public async Task PickerReportsEffectivePaintModeWhenViewportModeIsWrong()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        harness.Modes.Set(ViewportToolModes.Scale);

        var list = await Dispatch(harness.Dispatcher, "map.list", new { });

        Assert.True(list.Success, list.Error);
        Assert.False(list.Output.GetProperty("picker").GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task PaintModeTrueRejectedWhileTilemapToolClosed()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        harness.Tools.Close(BuiltInToolIds.Tilemap);
        var modeEventsBefore = harness.Published.Count(
            item => item.Type == EditorEventTypes.MapPaintModeChanged);

        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });

        Assert.False(enabled.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, enabled.Error);
        Assert.False(harness.Service.EffectivePaintMode);
        Assert.Equal(
            modeEventsBefore,
            harness.Published.Count(item => item.Type == EditorEventTypes.MapPaintModeChanged));

        // Reopening must not resurrect a latent request: paint stays off until explicitly enabled.
        harness.Tools.Open(BuiltInToolIds.Tilemap);
        var list = await Dispatch(harness.Dispatcher, "map.list", new { });
        Assert.False(list.Output.GetProperty("picker").GetProperty("paintMode").GetBoolean());
        var paint = Assert.Throws<CommandBlockedException>(
            () => harness.Service.Paint(new CellRequest { X = 1, Y = 1 }));
        Assert.Contains("requires Tile Paint mode", paint.Message);

        var explicitEnable = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(explicitEnable.Success, explicitEnable.Error);
        Assert.True(explicitEnable.Output.GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task PaintModeFalseIsAcceptedWhileTilemapToolClosed()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);
        var enabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        harness.Tools.Close(BuiltInToolIds.Tilemap);

        var disabled = await Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = false });

        Assert.True(disabled.Success, disabled.Error);
        Assert.False(disabled.Output.GetProperty("paintMode").GetBoolean());
        Assert.False(harness.Service.EffectivePaintMode);

        harness.Tools.Open(BuiltInToolIds.Tilemap);
        var list = await Dispatch(harness.Dispatcher, "map.list", new { });
        Assert.False(list.Output.GetProperty("picker").GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task MapPickerProjectsTileTypeBindings()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);
        var map = session.RequireActiveScene().ActiveMap;
        var database = map.TileDatabase!;
        map.TileIndexDataDictionary[3] = database.GetComponent(Guid.Parse(FirstRowId))!;
        map.TileIndexDataDictionary[4] = new MapCommandsFixtureTileComponent
        {
            AssetID = Guid.Parse(UnknownRowId),
            DisplayName = "Ghost",
        };
        map.TileIndexDataDictionary[5] = new MapCommandsFixtureTileComponent
        {
            AssetID = Guid.Parse(FirstRowId.ToUpperInvariant()),
            DisplayName = "Stone",
        };
        map.TileIndexDataDictionary[6] = new MapCommandsFixtureTileComponent
        {
            AssetID = Guid.Parse(UnknownRowId),
            DisplayName = "Stone",
        };

        var result = await Dispatch(dispatcher, "map.list", new { });

        Assert.True(result.Success, result.Error);
        var bindings = result.Output.GetProperty("picker").GetProperty("typeBindings");
        Assert.Equal(FirstRowId, bindings.GetProperty("3").GetString());
        Assert.False(bindings.TryGetProperty("4", out _));
        Assert.Equal(FirstRowId, bindings.GetProperty("5").GetString());
        Assert.Equal(FirstRowId, bindings.GetProperty("6").GetString());
    }

    [Fact]
    public async Task MapTileSelectLoadsStoredTypeAndValueWithoutWriting()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);
        var map = session.RequireActiveScene().ActiveMap;
        map.TileIndexDataDictionary[3] = map.TileDatabase!.GetComponent(Guid.Parse(SecondRowId))!;
        map.TileProperties[3] = 17;
        map.RebuildTileDataGrid();
        var gridBefore = map.GetGridValue(0, 0);
        var dirtyBefore = published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged);

        var result = await Dispatch(dispatcher, "map.tile.select", new { tileIndex = 3 });

        Assert.True(result.Success, result.Error);
        var picker = result.Output;
        Assert.Equal(3, picker.GetProperty("selectedTileIndex").GetInt32());
        Assert.Equal(SecondRowId, picker.GetProperty("selectedRowId").GetString());
        Assert.Equal(17, picker.GetProperty("values").GetProperty("3").GetInt32());
        Assert.Equal(gridBefore, map.GetGridValue(0, 0));
        Assert.Equal(Guid.Parse(SecondRowId), map.TileIndexDataDictionary[3].AssetID);
        Assert.Equal(dirtyBefore, published.Count(item => item.Type == EditorEventTypes.DirtyStateChanged));
    }

    [Fact]
    public async Task MapTileSelectOnUnboundTileReturnsBlankRowAndIndexValue()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);
        var map = session.RequireActiveScene().ActiveMap;

        var result = await Dispatch(dispatcher, "map.tile.select", new { tileIndex = 3 });

        Assert.True(result.Success, result.Error);
        var picker = result.Output;
        Assert.Equal(3, picker.GetProperty("selectedTileIndex").GetInt32());
        Assert.Equal(JsonValueKind.Null, picker.GetProperty("selectedRowId").ValueKind);
        Assert.False(picker.GetProperty("values").TryGetProperty("3", out _));
        Assert.False(map.TileIndexDataDictionary.ContainsKey(3));
    }

    [Fact]
    public async Task MapTileTypeSetWithBlankRowIdClearsBinding()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);
        var map = session.RequireActiveScene().ActiveMap;
        map.SetGridValue(2, 2, 3);

        var bound = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 3, rowId = FirstRowId });
        Assert.True(bound.Success, bound.Error);
        Assert.IsType<MapCommandsFixtureTileComponent>(map.TileDataGrid[2, 2]);

        var cleared = await Dispatch(dispatcher, "map.tile.type.set", new { tileIndex = 3, rowId = "" });

        Assert.True(cleared.Success, cleared.Error);
        Assert.Equal(JsonValueKind.Null, cleared.Output.GetProperty("selectedRowId").ValueKind);
        Assert.False(map.TileIndexDataDictionary.ContainsKey(3));
        Assert.Null(map.TileDataGrid[2, 2]);
    }

    [Fact]
    public async Task MapTileSizeNoLongerAcceptsBindingFields()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);

        var result = await Dispatch(dispatcher, "map.tile.size", new
        {
            tileSize = 32,
            scale = 1,
            tileIndex = 1,
            rowId = FirstRowId,
            value = 9,
        });

        Assert.True(result.Success, result.Error);
        var picker = result.Output;
        Assert.Equal(32, picker.GetProperty("tileSize").GetInt32());
        Assert.Equal(1, picker.GetProperty("scale").GetDouble());
        Assert.Equal(JsonValueKind.Null, picker.GetProperty("selectedTileIndex").ValueKind);
        Assert.Equal(JsonValueKind.Null, picker.GetProperty("selectedRowId").ValueKind);
        Assert.Equal(11, picker.GetProperty("values").GetProperty("1").GetInt32());
        Assert.Equal(32, session.RequireActiveScene().ActiveMap.TileSize);
    }

    [Fact]
    public async Task MapCommandsDeclareApprovedCommandsAndEvents()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);

        var descriptions = (await harness.Catalog.DescribeAsync())
            .Where(item => !DispatcherCoreCommands.IsCoreCommandId(item.Id))
            .ToDictionary(item => item.Id);

        Assert.Equal(
            MapCommandIds.OrderBy(id => id, StringComparer.Ordinal),
            descriptions.Keys.OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal("MapTileChanged", EditorEventTypes.MapTileChanged);
        Assert.Equal("MapPaintModeChanged", EditorEventTypes.MapPaintModeChanged);
        Assert.All(descriptions.Values, metadata => Assert.False(metadata.Undoable));
        Assert.False(descriptions["map.list"].MutatesScene);
        Assert.Empty(descriptions["map.list"].EmittedEvents);
        Assert.False(descriptions["map.select"].MutatesScene);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.select"].EmittedEvents);
        Assert.False(descriptions["map.setActive"].MutatesScene);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.setActive"].EmittedEvents);
        Assert.False(descriptions["map.tile.select"].MutatesScene);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.select"].EmittedEvents);
        Assert.Contains(descriptions["map.tile.select"].Permissions, permission => permission == "map:write");
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.size"].EmittedEvents);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.value.set"].EmittedEvents);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.values.set"].EmittedEvents);
        Assert.True(descriptions["map.tile.values.set"].MutatesScene);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.rect.fill"].EmittedEvents);
        Assert.True(descriptions["map.tile.rect.fill"].MutatesScene);
        Assert.False(descriptions["tilemap.enablepaintmode"].MutatesScene);
        Assert.Contains(EditorEventTypes.MapPaintModeChanged, descriptions["tilemap.enablepaintmode"].EmittedEvents);
        Assert.Contains(descriptions["tilemap.enablepaintmode"].Permissions, permission => permission == "map:write");
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.type.set"].EmittedEvents);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.custom-value.set"].EmittedEvents);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.data.set"].EmittedEvents);
        Assert.Contains(EditorEventTypes.MapTileChanged, descriptions["map.tile.row-data.set"].EmittedEvents);
        Assert.False(descriptions["map.tile.data.get"].MutatesScene);
        Assert.Empty(descriptions["map.tile.data.get"].EmittedEvents);
        Assert.True(descriptions["map.tile.data.set"].MutatesScene);
        Assert.True(descriptions["map.tile.row-data.set"].MutatesScene);
        Assert.Contains(EditorEventTypes.MapPaintModeChanged, descriptions["map.paint.mode.set"].EmittedEvents);
        Assert.True(descriptions["map.tile.value.set"].MutatesScene);
        Assert.True(descriptions["map.tile.type.set"].MutatesScene);
        Assert.True(descriptions["map.tile.custom-value.set"].MutatesScene);
        Assert.False(descriptions["map.paint.mode.set"].MutatesScene);
        Assert.Contains(descriptions["map.paint.mode.set"].Permissions, permission => permission == "map:write");
        foreach (var mutatingId in new[]
                 {
                     "map.create",
                     "map.delete",
                     "map.duplicate",
                     "map.rename",
                     "map.resize",
                     "map.reorder",
                     "map.setEnabled",
                 })
        {
            Assert.True(descriptions[mutatingId].MutatesScene, mutatingId);
            Assert.Contains(EditorEventTypes.MapTileChanged, descriptions[mutatingId].EmittedEvents);
        }
    }

    [Fact]
    public async Task MapCommandsDeclareInputPropertyShapes()
    {
        using var fixture = new MapFixture();
        using var harness = CreateHarness(fixture);

        var descriptions = (await harness.Catalog.DescribeAsync())
            .ToDictionary(item => item.Id);

        // map.resize: required core fields are typed individually.
        var resizeProperties = descriptions["map.resize"].InputSchema.GetProperty("properties");
        Assert.Equal("string", resizeProperties.GetProperty("mapName").GetProperty("type").GetString());
        Assert.Equal("integer", resizeProperties.GetProperty("width").GetProperty("type").GetString());
        Assert.Equal("integer", resizeProperties.GetProperty("height").GetProperty("type").GetString());

        // map.gridType.set: the enum values the service accepts.
        var gridType = descriptions["map.gridType.set"].InputSchema
            .GetProperty("properties").GetProperty("gridType");
        Assert.Equal(
            new[] { "Square", "DualGrid", "Isometric" },
            gridType.GetProperty("enum").EnumerateArray().Select(item => item.GetString()).ToArray());

        // map.tileset.set: properties join the existing top-level description.
        var tilesetSchema = descriptions["map.tileset.set"].InputSchema;
        Assert.True(tilesetSchema.TryGetProperty("description", out _));
        Assert.Equal(
            "string",
            tilesetSchema.GetProperty("properties").GetProperty("tilesetPath").GetProperty("type").GetString());

        // map.tile.data.set: object/list-valued fields carry their own shapes.
        var cellProperties = descriptions["map.tile.data.set"].InputSchema.GetProperty("properties");
        Assert.Equal("boolean", cellProperties.GetProperty("hasCollider").GetProperty("type").GetString());
        var tags = cellProperties.GetProperty("tags");
        Assert.Equal("array", tags.GetProperty("type").GetString());
        Assert.Equal("string", tags.GetProperty("items").GetProperty("type").GetString());
    }

    [Fact]
    public async Task MapCreateAddsMapAndSwitchesEditTargetToIt()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);

        var created = await Dispatch(dispatcher, "map.create", new { mapName = "Level", width = 5, height = 4 });

        Assert.True(created.Success, created.Error);
        var maps = created.Output.GetProperty("maps").EnumerateArray().ToArray();
        Assert.Equal(3, maps.Length);
        Assert.Equal("Level", created.Output.GetProperty("activeMapName").GetString());
        var createdSummary = maps.Single(map => map.GetProperty("name").GetString() == "Level");
        Assert.Equal(5, createdSummary.GetProperty("width").GetInt32());
        Assert.Equal(4, createdSummary.GetProperty("height").GetInt32());
        Assert.True(createdSummary.GetProperty("active").GetBoolean());
        Assert.True(createdSummary.GetProperty("visible").GetBoolean());

        // New maps inherit tile size and tile database from the previous edit target
        // so they are immediately paintable.
        var activeMap = session.RequireActiveScene().ActiveMap;
        Assert.Equal("Level", activeMap.MapName);
        Assert.Equal(32, activeMap.TileSize);
        Assert.Equal(DatabaseName, activeMap.TileDatabaseName);

        var duplicateName = await Dispatch(dispatcher, "map.create", new { mapName = "Level", width = 5, height = 4 });
        Assert.False(duplicateName.Success);
        Assert.Contains("already exists", FailureMessage(published));

        var invalid = await Dispatch(dispatcher, "map.create", new { mapName = "Bad", width = 0, height = 4 });
        Assert.False(invalid.Success);
        Assert.Contains("width", FailureMessage(published));
    }

    [Fact]
    public async Task MapDeleteRemovesMapAndMovesActiveMapIndex()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);

        var selected = await Dispatch(dispatcher, "map.setActive", new { mapName = "Second" });
        Assert.True(selected.Success, selected.Error);

        var deleted = await Dispatch(dispatcher, "map.delete", new { mapName = "Second" });

        Assert.True(deleted.Success, deleted.Error);
        var scene = session.RequireActiveScene();
        Assert.Single(scene.SceneMaps);
        Assert.Equal("TestMap", scene.ActiveMap.MapName);
        Assert.Equal("TestMap", deleted.Output.GetProperty("activeMapName").GetString());

        var rejected = await Dispatch(dispatcher, "map.delete", new { mapName = "TestMap" });
        Assert.False(rejected.Success);
        Assert.Contains("last map", FailureMessage(published));

        var unknown = await Dispatch(dispatcher, "map.delete", new { mapName = "Missing" });
        Assert.False(unknown.Success);
        Assert.Contains("Unknown map", FailureMessage(published));
    }

    [Fact]
    public async Task MapDuplicateCopiesGridDataAndBindingsAfterSource()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);
        session.RequireActiveScene().SceneMaps[0].SetGridValue(2, 2, 11);

        var duplicated = await Dispatch(dispatcher, "map.duplicate", new { mapName = "TestMap", newName = "Clone" });

        Assert.True(duplicated.Success, duplicated.Error);
        var scene = session.RequireActiveScene();
        Assert.Equal(3, scene.SceneMaps.Count);
        Assert.Equal("TestMap", scene.ActiveMap.MapName);
        var copy = scene.GetMapByName("Clone")!;
        Assert.NotNull(copy);
        Assert.Equal(25, copy.Width);
        Assert.Equal(19, copy.Height);
        Assert.Equal(11, copy.GetGridValue(2, 2));
        Assert.Equal(11, copy.TileProperties[1]);
        Assert.Same(copy, scene.SceneMaps[1]);
        var maps = duplicated.Output.GetProperty("maps").EnumerateArray().ToArray();
        Assert.Equal(3, maps.Length);
    }

    [Fact]
    public async Task MapRenameRejectsCollisionsAndAppliesUniqueNames()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);

        var collision = await Dispatch(dispatcher, "map.rename", new { mapName = "Second", newName = "TestMap" });
        Assert.False(collision.Success);
        Assert.Contains("already exists", FailureMessage(published));
        var renamed = await Dispatch(dispatcher, "map.rename", new { mapName = "Second", newName = "Caves" });
        Assert.True(renamed.Success, renamed.Error);
        Assert.NotNull(session.RequireActiveScene().GetMapByName("Caves"));
        Assert.Null(session.RequireActiveScene().GetMapByName("Second"));
    }

    [Fact]
    public async Task MapRenameMovesTheOnDiskSidecarAndRewritesTheSceneReference()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);
        var sceneDir = Path.Combine(fixture.RootPath, "Content", "Assets", "Scenes");
        var sceneFile = Path.Combine(sceneDir, "Main.scene");

        // The fixture saved the scene to disk, so both derived sidecars exist
        // and the scene file references them (scratch paths only — never the
        // real saved projects).
        Assert.True(File.Exists(Path.Combine(sceneDir, "Main_TestMap.yaml")));
        Assert.True(File.Exists(Path.Combine(sceneDir, "Main_Second.yaml")));
        Assert.Contains("Main_Second.yaml", File.ReadAllText(sceneFile));

        var renamed = await Dispatch(dispatcher, "map.rename", new { mapName = "Second", newName = "Caves" });

        Assert.True(renamed.Success, renamed.Error);
        Assert.True(File.Exists(Path.Combine(sceneDir, "Main_Caves.yaml")), "the renamed sidecar must be written under the new name");
        Assert.False(File.Exists(Path.Combine(sceneDir, "Main_Second.yaml")), "the pre-rename sidecar must not be orphaned");
        var sceneText = File.ReadAllText(sceneFile);
        Assert.Contains("Main_Caves.yaml", sceneText);
        Assert.DoesNotContain("Main_Second.yaml", sceneText);
    }

    [Fact]
    public async Task MapRenameInsideCommandBatchDefersTheRetireUntilTheFlush()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);
        var sceneDir = Path.Combine(fixture.RootPath, "Content", "Assets", "Scenes");
        var oldPath = Path.Combine(sceneDir, "Main_Second.yaml");
        var newPath = Path.Combine(sceneDir, "Main_Caves.yaml");
        Assert.True(File.Exists(oldPath));

        // Same scope command.batch opens: the sidecar save AND the retire
        // defer to it, so inside the open batch neither has hit disk yet.
        using (CommandBatchScope.Begin())
        {
            var renamed = await Dispatch(dispatcher, "map.rename", new { mapName = "Second", newName = "Caves" });
            Assert.True(renamed.Success, renamed.Error);
            Assert.True(File.Exists(oldPath), "inside an open batch the old sidecar must not be retired yet");
            Assert.False(File.Exists(newPath), "inside an open batch the renamed sidecar must not be flushed yet");
        }

        // Scope closed: the flush wrote the renamed sidecar, THEN the retire
        // removed the old one.
        Assert.True(File.Exists(newPath), "the renamed sidecar must be flushed before the retire runs");
        Assert.False(File.Exists(oldPath), "the old sidecar must be retired only after the flush");
        var sceneText = File.ReadAllText(Path.Combine(sceneDir, "Main.scene"));
        Assert.Contains("Main_Caves.yaml", sceneText);
        Assert.DoesNotContain("Main_Second.yaml", sceneText);
    }

    [Fact]
    public async Task MapRenameWithoutSceneFileOnDiskRetiresTheOldSidecarDirectly()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);
        var sceneDir = Path.Combine(fixture.RootPath, "Content", "Assets", "Scenes");
        File.Delete(Path.Combine(sceneDir, "Main.scene"));

        var renamed = await Dispatch(dispatcher, "map.rename", new { mapName = "Second", newName = "Caves" });

        Assert.True(renamed.Success, renamed.Error);
        Assert.False(File.Exists(Path.Combine(sceneDir, "Main_Second.yaml")), "with no scene file to rewrite, the old sidecar is retired directly");
        Assert.True(File.Exists(Path.Combine(sceneDir, "Main_Caves.yaml")));
    }

    [Fact]
    public async Task MapRenameWithAmbiguousSceneReferenceKeepsTheOldSidecar()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, _) = CreateDispatcher(fixture);
        var sceneDir = Path.Combine(fixture.RootPath, "Content", "Assets", "Scenes");
        var sceneFile = Path.Combine(sceneDir, "Main.scene");
        // Duplicate the entry so the old file name is no longer exactly once.
        File.WriteAllText(sceneFile, File.ReadAllText(sceneFile).Replace("Main_Second.yaml", "Main_Second.yaml\n- Main_Second.yaml"));

        var renamed = await Dispatch(dispatcher, "map.rename", new { mapName = "Second", newName = "Caves" });

        Assert.True(renamed.Success, renamed.Error);
        Assert.True(File.Exists(Path.Combine(sceneDir, "Main_Second.yaml")), "the old sidecar must be kept when the reference rewrite is ambiguous");
        Assert.True(File.Exists(Path.Combine(sceneDir, "Main_Caves.yaml")));
        var sceneText = File.ReadAllText(sceneFile);
        Assert.DoesNotContain("Main_Caves.yaml", sceneText);
        Assert.Equal(2, sceneText.Split("Main_Second.yaml").Length - 1);
        Assert.False(File.Exists(sceneFile + ".autosave.tmp"), "an ambiguous rewrite must not leave a temp file");
    }

    [Fact]
    public async Task MapResizeAppliesToNamedMapAndRejectsInvalidSizes()
    {
        using var fixture = new MapFixture();
        var (dispatcher, published, session) = CreateDispatcher(fixture);

        var resized = await Dispatch(dispatcher, "map.resize", new { mapName = "Second", width = 4, height = 3 });
        Assert.True(resized.Success, resized.Error);
        var second = session.RequireActiveScene().GetMapByName("Second")!;
        Assert.Equal(4, second.Width);
        Assert.Equal(3, second.Height);
        Assert.Equal(25, session.RequireActiveScene().GetMapByName("TestMap")!.Width);

        var invalid = await Dispatch(dispatcher, "map.resize", new { mapName = "Second", width = 0, height = 3 });
        Assert.False(invalid.Success);
        Assert.Contains("width", FailureMessage(published));
    }

    [Fact]
    public async Task MapReorderWritesLayerOrderForTheWholeList()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);

        var reordered = await Dispatch(dispatcher, "map.reorder", new { mapName = "TestMap", order = 1 });

        Assert.True(reordered.Success, reordered.Error);
        var scene = session.RequireActiveScene();
        Assert.Equal(1, scene.GetMapByName("TestMap")!.LayerOrder);
        Assert.Equal(0, scene.GetMapByName("Second")!.LayerOrder);
        var names = reordered.Output.GetProperty("maps").EnumerateArray()
            .Select(map => map.GetProperty("name").GetString())
            .ToArray();
        Assert.Equal(new[] { "Second", "TestMap" }, names);
    }

    [Fact]
    public async Task MapSetEnabledTogglesVisibilityWithoutChangingEditTarget()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);

        var hidden = await Dispatch(dispatcher, "map.setEnabled", new { mapName = "Second", enabled = false });

        Assert.True(hidden.Success, hidden.Error);
        Assert.False(session.RequireActiveScene().GetMapByName("Second")!.IsEnabled);
        var maps = hidden.Output.GetProperty("maps").EnumerateArray().ToArray();
        Assert.False(maps.Single(map => map.GetProperty("name").GetString() == "Second")
            .GetProperty("visible").GetBoolean());
        Assert.Equal("TestMap", hidden.Output.GetProperty("activeMapName").GetString());

        var shown = await Dispatch(dispatcher, "map.setEnabled", new { mapName = "Second", enabled = true });
        Assert.True(shown.Success, shown.Error);
        Assert.True(session.RequireActiveScene().GetMapByName("Second")!.IsEnabled);
    }

    [Fact]
    public async Task MapGridTypeSetChangesProjectionAndKeepsGridData()
    {
        using var fixture = new MapFixture();
        var (dispatcher, _, session) = CreateDispatcher(fixture);

        var set = await Dispatch(dispatcher, "map.gridType.set", new { mapName = "TestMap", gridType = "Isometric" });

        Assert.True(set.Success, set.Error);
        var map = session.RequireActiveScene().GetMapByName("TestMap")!;
        Assert.Equal(MapGridType.Isometric, map.GridType);
        // The grid data survives: changing the type only swaps the projection.
        Assert.Equal(map.Width, map.Grid.GetLength(0));
        var summary = set.Output.GetProperty("maps").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == "TestMap");
        Assert.Equal("Isometric", summary.GetProperty("gridType").GetString());

        // Case-insensitive parse and the legacy default.
        await Dispatch(dispatcher, "map.gridType.set", new { mapName = "TestMap", gridType = "square" });
        Assert.Equal(MapGridType.Square, session.RequireActiveScene().GetMapByName("TestMap")!.GridType);

        var invalid = await Dispatch(dispatcher, "map.gridType.set", new { mapName = "TestMap", gridType = "Hex" });
        Assert.False(invalid.Success);
        Assert.Equal(MapGridType.Square, session.RequireActiveScene().GetMapByName("TestMap")!.GridType);
    }

    internal static Task<CommandResult> Dispatch(CommandDispatcher dispatcher, string id, object input)
        => dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static string FailureMessage(IReadOnlyList<EditorEvent> published)
        => published.Last(item => item.Type == EditorEventTypes.CommandFailed)
            .Payload.GetProperty("message").GetString() ?? string.Empty;

    private static (CommandDispatcher Dispatcher, List<EditorEvent> Published, EditorSceneSession Session) CreateDispatcher(
        MapFixture fixture)
    {
        var harness = CreateHarness(fixture);
        return (harness.Dispatcher, harness.Published, harness.Session);
    }

    internal static MapHarness CreateHarness(MapFixture fixture)
    {
        var settings = new UserSettingsService(fixture.SettingsPath);
        var session = new EditorSceneSession(settings);
        session.OpenProject(fixture.ProjectInfo);

        var eventBus = new EventBus();
        var published = new List<EditorEvent>();
        eventBus.Subscribe(published.Add);

        var registry = new ToolRegistry(
            BuiltInToolManifests.All.Append(new ToolManifestDto { Id = BuiltInToolIds.Tilemap, Title = "Tilemap" }),
            Array.Empty<string>());
        var tools = new ToolSession(registry, settings, eventBus);
        tools.Open(BuiltInToolIds.Tilemap);
        var modes = new ViewportToolModeService();
        modes.Set(ViewportToolModes.TilePaint);

        var catalog = new CommandCatalog();
        var service = MapCommands.RegisterCore(catalog, session, tools, modes);
        var coordinator = new PaintModeCoordinator(eventBus, service, tools, modes, session);
        var dispatcher = new CommandDispatcher(catalog, eventBus, new DirtyState(eventBus), new UndoStack());
        return new MapHarness(
            dispatcher,
            catalog,
            published,
            session,
            eventBus,
            tools,
            modes,
            service,
            coordinator);
    }

    internal sealed class MapHarness : IDisposable
    {
        public MapHarness(
            CommandDispatcher dispatcher,
            CommandCatalog catalog,
            List<EditorEvent> published,
            EditorSceneSession session,
            EventBus eventBus,
            ToolSession tools,
            ViewportToolModeService modes,
            MapToolService service,
            PaintModeCoordinator coordinator)
        {
            Dispatcher = dispatcher;
            Catalog = catalog;
            Published = published;
            Session = session;
            EventBus = eventBus;
            Tools = tools;
            Modes = modes;
            Service = service;
            Coordinator = coordinator;
        }

        public CommandDispatcher Dispatcher { get; }
        public CommandCatalog Catalog { get; }
        public List<EditorEvent> Published { get; }
        public EditorSceneSession Session { get; }
        public EventBus EventBus { get; }
        public ToolSession Tools { get; }
        public ViewportToolModeService Modes { get; }
        public MapToolService Service { get; }
        public PaintModeCoordinator Coordinator { get; }

        public void Dispose() => Coordinator.Dispose();
    }

    internal sealed class MapFixture : IDisposable
    {
        public MapFixture()
        {
            RootPath = Path.Combine(Path.GetTempPath(), $"t2d-map-commands-{Guid.NewGuid():N}");
            SettingsPath = Path.Combine(RootPath, "settings.json");
            DatabasesRoot = Path.Combine(RootPath, "Content", "Assets", "Databases");
            Directory.CreateDirectory(DatabasesRoot);
            var textureDir = Path.Combine(RootPath, "Content", "Assets", "Textures");
            Directory.CreateDirectory(textureDir);
            File.WriteAllBytes(Path.Combine(textureDir, "tiles.png"), MinimalPng);

            var database = new Database
            {
                Name = DatabaseName,
                DatabaseType = nameof(MapCommandsFixtureTileComponent),
                ComponentDatabase = new Dictionary<Guid, DataComponent>
                {
                    [Guid.Parse(FirstRowId)] = new MapCommandsFixtureTileComponent
                    {
                        AssetID = Guid.Parse(FirstRowId),
                        DisplayName = "Stone",
                        TileValue = 7,
                    },
                    [Guid.Parse(SecondRowId)] = new MapCommandsFixtureTileComponent
                    {
                        AssetID = Guid.Parse(SecondRowId),
                        DisplayName = "Water",
                        TileValue = 11,
                    },
                },
            };
            DatabaseSerializer.SaveDatabase(database, Path.Combine(DatabasesRoot, $"{DatabaseName}.database"));

            var context = new EngineContext
            {
                CurrentProjectRoot = RootPath,
                CurrentProjectName = "MapFixture",
            };
            var globals = new SessionGlobals(context, new NullInputSource());
            var scene = new GameScene(context, session: globals) { SceneName = "Main" };
            scene.SceneMaps.Clear();

            var map = scene.AddNewMap(25, 19);
            map.MapName = "TestMap";
            map.TileSize = 32;
            map.TileSetPath = TexturePath;
            map.TileDatabaseName = DatabaseName;
            map.TileProperties[1] = 11;
            map.TileIndexDataDictionary[1] = database.ComponentDatabase[Guid.Parse(FirstRowId)];
            map.ContextScene = scene;

            var second = scene.AddNewMap(8, 6);
            second.MapName = "Second";
            second.TileSetPath = TexturePath;
            second.TileDatabaseName = DatabaseName;
            second.ContextScene = scene;
            scene.ActiveMapIndex = 0;

            var sceneFullPath = Path.Combine(RootPath, ScenePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(sceneFullPath)!);
            SceneSerializer.SaveScene(scene, sceneFullPath);

            ProjectInfo = new ProjectInfoDto(
                RootPath,
                "MapFixture",
                "1.0.0",
                "1",
                ScenePath,
                new[] { ScenePath },
                new[] { "Desktop" });
        }

        public string RootPath { get; }
        public string SettingsPath { get; }
        public string DatabasesRoot { get; }
        public ProjectInfoDto ProjectInfo { get; }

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
    }
}

public sealed class MapCommandsFixtureTileComponent : DataComponent
{
    public override string DisplayName { get; set; } = string.Empty;

    public int TileValue { get; set; }
}
