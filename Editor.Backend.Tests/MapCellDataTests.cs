using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Maps;
using Editor.Backend.Session;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;
using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Phase 3c per-cell data editing: tile type / hasCollider / tags writes flow
/// through the per-cell journal (one entry per edit, undo restores the previous
/// tags), new tags register in the tile database palette, and per-tile-type
/// row defaults re-stamp painted cells.
/// </summary>
public sealed class MapCellDataTests
{
    private const string TileRowId = "11111111-1111-4111-8111-111111111111";

    /// <summary>
    /// A harness whose active map holds a real TileDataComponent row (tags +
    /// hasCollider defaults) bound to tile index 1, paint gate satisfied, and
    /// an isolated undo stack.
    /// </summary>
    private static (MapCommandsTests.MapHarness Harness, TileDataComponent Row, Map Map) CreateHarness(
        MapCommandsTests.MapFixture fixture)
    {
        var harness = MapCommandsTests.CreateHarness(fixture);
        harness.Service.UndoStackOverride = new UndoStack();
        var requested = harness.Service.SetPaintMode(true);
        Assert.True(requested.PaintMode);

        var map = harness.Session.RequireActiveScene().ActiveMap;
        var row = new TileDataComponent
        {
            AssetID = Guid.Parse(TileRowId),
            DisplayName = "Stone",
            TileSize = 32,
            TileType = TileType.Stone,
            hasCollider = true,
        };
        row.Tags.Add("solid");
        var database = new Database
        {
            Name = "TagsToolDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.Tags.Add("solid");
        database.ComponentDatabase[row.AssetID] = row;
        map.TileDatabase = database;
        map.TileIndexDataDictionary[1] = row;
        map.RebuildTileDataGrid();

        var selected = MapCommandsTests.Dispatch(harness.Dispatcher, "map.tile.select", new { tileIndex = 1 });
        selected.GetAwaiter().GetResult();
        return (harness, row, map);
    }

    private static void Paint(MapCommandsTests.MapHarness harness, int x, int y)
    {
        var press = harness.Service.ApplyViewportTool(
            new ViewportToolIntent(MapViewportTool.Brush, 1, MapStrokePhase.Press, x, y));
        Assert.True(press.Mutated);
        harness.Service.ApplyViewportTool(
            new ViewportToolIntent(MapViewportTool.Brush, 1, MapStrokePhase.Release, x, y));
    }

    [Fact]
    public void SetCellDataFlowsThroughJournalAndUndoRestoresTags()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, _, map) = CreateHarness(fixture);
        Paint(harness, 2, 2);

        var painted = Assert.IsType<TileDataComponent>(map.TileDataGrid[2, 2]);
        Assert.True(painted.hasCollider);
        Assert.Equal(new[] { "solid" }, painted.Tags);

        var result = harness.Service.SetCellData(new CellDataRequest
        {
            X = 2,
            Y = 2,
            TileType = "Grass",
            HasCollider = false,
            Tags = new List<string> { "hazard", "lava" },
        });

        Assert.True(result.HasData);
        Assert.Equal("Grass", result.TileType);
        Assert.False(result.HasCollider);
        Assert.Equal(new[] { "hazard", "lava" }, result.Tags);
        var edited = Assert.IsType<TileDataComponent>(map.TileDataGrid[2, 2]);
        Assert.Equal(new[] { "hazard", "lava" }, edited.Tags);
        Assert.False(edited.hasCollider);

        // Undo restores the pre-edit tags/hasCollider/type.
        var undo = MapCommandsTests.Dispatch(harness.Dispatcher, "map.undo", new { }).Result;
        Assert.True(undo.Success, undo.Error);
        var restored = Assert.IsType<TileDataComponent>(map.TileDataGrid[2, 2]);
        Assert.Equal(new[] { "solid" }, restored.Tags);
        Assert.True(restored.hasCollider);
        Assert.Equal(TileType.Stone, restored.TileType);

        var redo = MapCommandsTests.Dispatch(harness.Dispatcher, "map.redo", new { }).Result;
        Assert.True(redo.Success, redo.Error);
        var redone = Assert.IsType<TileDataComponent>(map.TileDataGrid[2, 2]);
        Assert.Equal(new[] { "hazard", "lava" }, redone.Tags);
        Assert.False(redone.hasCollider);
    }

    [Fact]
    public void SetCellDataRegistersNewTagsInTheDatabasePalette()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, _, map) = CreateHarness(fixture);
        Paint(harness, 3, 3);

        harness.Service.SetCellData(new CellDataRequest
        {
            X = 3,
            Y = 3,
            Tags = new List<string> { "lava", "solid" },
        });

        var database = map.TileDatabase;
        Assert.NotNull(database);
        Assert.Equal(new[] { "solid", "lava" }, database.Tags);

        // The refreshed picker exposes the palette for the editor autocomplete.
        var palette = harness.Service.List().Picker.TagPalette;
        Assert.NotNull(palette);
        Assert.Contains("lava", palette);
        Assert.Contains("solid", palette);
    }

    [Fact]
    public void SetCellDataRejectsEmptyCellsAndInvalidTypes()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, _, _) = CreateHarness(fixture);

        // Empty cell: nothing to edit.
        Assert.Throws<InvalidOperationException>(() => harness.Service.SetCellData(
            new CellDataRequest { X = 0, Y = 0, HasCollider = false }));

        Paint(harness, 2, 2);
        Assert.Throws<ArgumentException>(() => harness.Service.SetCellData(
            new CellDataRequest { X = 2, Y = 2, TileType = "LavaRock" }));

        // Out of bounds.
        Assert.Throws<InvalidOperationException>(() => harness.Service.SetCellData(
            new CellDataRequest { X = 99, Y = 99, HasCollider = false }));
    }

    [Fact]
    public void SetCellDataCommandEmitsMapTileChangedAndGatesPaintMode()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, _, map) = CreateHarness(fixture);
        Paint(harness, 4, 4);

        var write = MapCommandsTests.Dispatch(
            harness.Dispatcher, "map.tile.data.set", new
            {
                x = 4,
                y = 4,
                hasCollider = false,
                tags = new[] { "ice" },
            }).Result;
        Assert.True(write.Success, write.Error);
        var cell = Assert.IsType<TileDataComponent>(map.TileDataGrid[4, 4]);
        Assert.Equal(new[] { "ice" }, cell.Tags);
        Assert.Contains(
            write.Events,
            published => published.Type == EditorEventTypes.MapTileChanged);

        // A read is side-effect free.
        var read = MapCommandsTests.Dispatch(
            harness.Dispatcher, "map.tile.data.get", new { x = 4, y = 4 }).Result;
        Assert.True(read.Success, read.Error);
        Assert.Equal("ice", read.Output.GetProperty("tags")[0].GetString());
        Assert.Empty(read.Events);

        // The write path is gated like the other cell writes.
        harness.Modes.Set("Translate");
        var gated = MapCommandsTests.Dispatch(
            harness.Dispatcher, "map.tile.data.set", new { x = 4, y = 4, hasCollider = true }).Result;
        Assert.False(gated.Success);
    }

    [Fact]
    public void SetRowDataUpdatesRowDefaultsRestampsCellsAndRegistersTags()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, row, map) = CreateHarness(fixture);
        Paint(harness, 5, 5);
        Paint(harness, 6, 5);

        var result = harness.Service.SetRowData(new RowDataRequest
        {
            TileIndex = 1,
            TileType = "Water",
            HasCollider = false,
            Tags = new List<string> { "flowing" },
        });

        Assert.Equal("Water", result.SelectedRowData!.TileType);
        Assert.False(result.SelectedRowData.HasCollider);
        Assert.Equal(new[] { "flowing" }, result.SelectedRowData.Tags);
        Assert.Equal(new[] { "solid", "flowing" }, map.TileDatabase.Tags);

        // Painted cells of the type re-stamp from the updated row defaults.
        foreach (var (x, y) in new[] { (5, 5), (6, 5) })
        {
            var cell = Assert.IsType<TileDataComponent>(map.TileDataGrid[x, y]);
            Assert.Equal(new[] { "flowing" }, cell.Tags);
            Assert.False(cell.hasCollider);
        }

        Assert.Same(row, map.TileIndexDataDictionary[1]);
    }

    [Fact]
    public void GetCellDataReturnsResolvedTileIndexAndPalette()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, _, map) = CreateHarness(fixture);
        Paint(harness, 7, 2);

        var dto = harness.Service.GetCellData(new CellRequest { X = 7, Y = 2 });

        Assert.True(dto.HasData);
        Assert.Equal(11, dto.Value);
        Assert.Equal(1, dto.TileIndex);
        Assert.Equal(TileRowId, dto.RowId);
        Assert.Equal("Stone", dto.DisplayName);
        Assert.Equal("Stone", dto.TileType);
        Assert.True(dto.HasCollider);
        Assert.Equal(new[] { "solid" }, dto.Tags);
        Assert.Equal(new[] { "solid" }, dto.TagPalette);

        var empty = harness.Service.GetCellData(new CellRequest { X = 0, Y = 0 });
        Assert.False(empty.HasData);
        Assert.Empty(empty.Tags);
        Assert.Equal(string.Empty, empty.TileType);
    }

    // ------------------------------------------------------------------
    // M5: map.tile.value.set stamps the bound row's data onto empty cells,
    // mirroring the viewport Paint path.
    // ------------------------------------------------------------------

    [Fact]
    public void SetValueStampsBoundRowDataOnEmptyCell()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, row, map) = CreateHarness(fixture);

        // Tile index 1 carries custom value 11 in the fixture; the cell starts empty.
        var result = harness.Service.SetValue(new CellValueRequest { X = 4, Y = 4, Value = 11 });

        Assert.Equal(11, result.Value);
        var stamped = Assert.IsType<TileDataComponent>(map.TileDataGrid[4, 4]);
        Assert.Equal(row.AssetID, stamped.AssetID);
        Assert.True(stamped.hasCollider);
        Assert.Equal(new[] { "solid" }, stamped.Tags);
        Assert.NotSame(row, stamped); // a fresh clone, same as the Paint path

        // Cells that already hold data are never overwritten by a value write.
        harness.Service.SetCellData(new CellDataRequest { X = 4, Y = 4, HasCollider = false });
        harness.Service.SetValue(new CellValueRequest { X = 4, Y = 4, Value = 11 });
        var kept = Assert.IsType<TileDataComponent>(map.TileDataGrid[4, 4]);
        Assert.False(kept.hasCollider);
        Assert.Equal(new[] { "solid" }, kept.Tags);
    }

    // ------------------------------------------------------------------
    // M2: map.tileset.set / map.database.set write paths round-trip
    // through the map serializer (bare-asset-key convention documented in
    // the command input schemas).
    // ------------------------------------------------------------------

    [Fact]
    public void TilesetAndDatabaseSettersRoundTripThroughSerializer()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        var scene = harness.Session.RequireActiveScene();
        var database = new Database
        {
            Name = "RoundTripDb",
            DatabaseType = nameof(MapCommandsFixtureTileComponent),
        };
        scene.Database.Databases.Add(database);

        var tileset = MapCommandsTests.Dispatch(
            harness.Dispatcher, "map.tileset.set",
            new { mapName = "Second", tilesetPath = "roundtrip.png" }).GetAwaiter().GetResult();
        Assert.True(tileset.Success, tileset.Error);
        Assert.Contains(tileset.Events, published => published.Type == EditorEventTypes.MapTileChanged);

        var dbSet = MapCommandsTests.Dispatch(
            harness.Dispatcher, "map.database.set",
            new { mapName = "Second", databaseName = "RoundTripDb" }).GetAwaiter().GetResult();
        Assert.True(dbSet.Success, dbSet.Error);

        var map = scene.GetMapByName("Second")!;
        Assert.Equal("roundtrip.png", map.TileSetPath);
        Assert.Equal("RoundTripDb", map.TileDatabaseName);
        Assert.Same(database, map.TileDatabase);

        var path = Path.Combine(fixture.RootPath, "roundtrip-map.yaml");
        TileMapSerializer.SaveMap(map, path);
        var loaded = TileMapSerializer.LoadMap(path, scene);
        Assert.Equal("roundtrip.png", loaded.TileSetPath);
        Assert.Equal("RoundTripDb", loaded.TileDatabaseName);
        Assert.NotNull(loaded.TileDatabase);
        Assert.Equal("RoundTripDb", loaded.TileDatabase.Name);
    }

    // ------------------------------------------------------------------
    // Spritesheet binding serialization: the .sprsheet reference + cell
    // metrics round-trip, and legacy YAML without the fields still loads
    // unchanged (uniform slicing).
    // ------------------------------------------------------------------

    [Fact]
    public void SprSheetBindingRoundTripsThroughSerializer()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);
        var scene = harness.Session.RequireActiveScene();
        var map = scene.GetMapByName("Second")!;
        map.SprSheetPath = "Content/Assets/Spritesheets/TestSheet.sprsheet";
        map.SprCellWidth = 18;
        map.SprCellHeight = 18;
        map.SprSpacing = 1;
        map.SprMargin = 0;

        var path = Path.Combine(fixture.RootPath, "sprsheet-map.yaml");
        TileMapSerializer.SaveMap(map, path);
        var loaded = TileMapSerializer.LoadMap(path, scene);

        Assert.Equal("Content/Assets/Spritesheets/TestSheet.sprsheet", loaded.SprSheetPath);
        Assert.Equal(18, loaded.SprCellWidth);
        Assert.Equal(18, loaded.SprCellHeight);
        Assert.Equal(1, loaded.SprSpacing);
        Assert.Equal(0, loaded.SprMargin);
        Assert.True(loaded.SprSheetMetrics.IsSpritesheet);
    }

    [Fact]
    public void LegacyMapYamlWithoutSprSheetFieldsLoadsUnchanged()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        const string legacyYaml = """
            Version: 1
            MapName: Legacy
            Width: 2
            Height: 2
            TileSize: 16
            LayerOrder: 0
            TilesetPath: tiles.png
            IsEnabled: true
            TileDatabaseName: ""
            GridFlattened: []
            TileProperties: {}
            TileIndexDataDictionary: {}
            """;
        var path = Path.Combine(fixture.RootPath, "legacy-map.yaml");
        File.WriteAllText(path, legacyYaml);

        var loaded = TileMapSerializer.LoadMap(path);

        Assert.NotNull(loaded);
        Assert.Equal("Legacy", loaded.MapName);
        Assert.Equal(2, loaded.Width);
        Assert.Equal(16, loaded.TileSize);
        Assert.Equal("tiles.png", loaded.TileSetPath);
        // No spritesheet binding: legacy uniform slicing.
        Assert.Equal(string.Empty, loaded.SprSheetPath);
        Assert.False(loaded.SprSheetMetrics.IsSpritesheet);
    }
}
