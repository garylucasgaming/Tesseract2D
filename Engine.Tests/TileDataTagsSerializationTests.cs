using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 3c tags are plain data on TileDataComponent rows/cells and on the
/// tile database's tag palette. Round-trips must preserve them and legacy
/// YAML without the fields must load with empty tags.
/// </summary>
public class TileDataTagsSerializationTests
{
    private static TileDataComponent TileRow(string displayName, Guid assetId, bool hasCollider, params string[] tags)
    {
        var tile = new TileDataComponent
        {
            DisplayName = displayName,
            AssetID = assetId,
            TileSize = 32,
            TileType = TileType.Stone,
            hasCollider = hasCollider,
        };
        tile.Tags.AddRange(tags);
        return tile;
    }

    [Fact]
    public void TileDatabaseTagsPaletteAndRowTagsRoundTrip()
    {
        var database = new Database
        {
            Name = "TagsDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.Tags.Add("solid");
        database.Tags.Add("hazard");
        var row = TileRow("Stone Tile", Guid.NewGuid(), hasCollider: true, "solid", "stone");
        database.ComponentDatabase[row.AssetID] = row;

        var path = Path.Combine(Path.GetTempPath(), $"t2d-tags-db-{Guid.NewGuid():N}.database");
        try
        {
            DatabaseSerializer.SaveDatabase(database, path);
            var loaded = DatabaseSerializer.LoadDatabase(path);

            Assert.NotNull(loaded);
            Assert.Equal(new[] { "solid", "hazard" }, loaded.Tags);

            var loadedTile = Assert.IsType<TileDataComponent>(loaded.GetComponent(row.AssetID));
            Assert.Equal(new[] { "solid", "stone" }, loadedTile.Tags);
            Assert.True(loadedTile.hasCollider);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void LegacyDatabaseWithoutTagsFieldLoadsEmpty()
    {
        // Pre-3c shape: no database-level Tags palette and no per-row tags.
        var yaml = """
            ID: cccccccc-1111-2222-3333-444444444444
            DataType: TileDataComponent
            Name: LegacyDb
            DataEntries:
              stoneTile:
                DisplayName: stoneTile
                TileSize: 32
                TileType: Stone
                hasCollider: true
                AssetID: dddddddd-1111-2222-3333-444444444444
            """;
        var path = Path.Combine(Path.GetTempPath(), $"t2d-tags-legacy-{Guid.NewGuid():N}.database");
        File.WriteAllText(path, yaml);

        try
        {
            var loaded = DatabaseSerializer.LoadDatabase(path);

            Assert.NotNull(loaded);
            Assert.Empty(loaded.Tags);
            var tile = Assert.IsType<TileDataComponent>(
                loaded.GetComponent(Guid.Parse("dddddddd-1111-2222-3333-444444444444")));
            Assert.Empty(tile.Tags);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void TileDataComponentCloneCopiesTagsIndependently()
    {
        var row = TileRow("Stone Tile", Guid.NewGuid(), hasCollider: true, "solid");

        var clone = Assert.IsType<TileDataComponent>(row.Clone());
        clone.Tags.Add("mutated");

        Assert.Equal(new[] { "solid" }, row.Tags);
        Assert.Equal(new[] { "solid", "mutated" }, clone.Tags);
    }

    [Fact]
    public void MapWithPaintedCellsRoundTripsTagsThroughTileDatabase()
    {
        const string databaseName = "TagsMapDb";
        var row = TileRow("Stone Tile", Guid.NewGuid(), hasCollider: true, "solid");
        var database = new Database
        {
            Name = databaseName,
            DatabaseType = nameof(TileDataComponent),
        };
        database.Tags.Add("solid");
        database.ComponentDatabase[row.AssetID] = row;

        var mapPath = Path.Combine(Path.GetTempPath(), $"t2d-tags-map-{Guid.NewGuid():N}.map");
        try
        {
            var saveContext = new EngineContext { CurrentProjectRoot = Path.GetTempPath() };
            var saveScene = new GameScene(saveContext);
            saveScene.Database.Databases.Add(database);

            var map = saveScene.AddNewMap(8, 6);
            map.MapName = "TagsMap";
            map.TileSize = 32;
            map.TileDatabaseName = databaseName;
            map.TileProperties[1] = 11;
            map.TileIndexDataDictionary[1] = row;
            map.ContextScene = saveScene;
            // Two painted cells derive their per-cell clones from the row.
            map.SetGridValue(2, 2, 11);
            map.SetGridValue(3, 2, 11);
            map.RebuildTileDataGrid();

            TileMapSerializer.SaveMap(map, mapPath);

            var loadScene = new GameScene(new EngineContext { CurrentProjectRoot = Path.GetTempPath() });
            loadScene.Database.Databases.Add(database);
            var loaded = TileMapSerializer.LoadMap(mapPath, loadScene);

            Assert.NotNull(loaded);
            Assert.Equal(11, loaded.GetGridValue(2, 2));
            var cell = Assert.IsType<TileDataComponent>(loaded.TileDataGrid[2, 2]);
            Assert.Equal(new[] { "solid" }, cell.Tags);
            Assert.True(cell.hasCollider);
            Assert.Equal(TileType.Stone, cell.TileType);
        }
        finally
        {
            if (File.Exists(mapPath))
                File.Delete(mapPath);
        }
    }

    [Fact]
    public void LegacyMapWithoutTagsLoadsCellsEmptyTags()
    {
        const string databaseName = "LegacyMapDb";
        // Database row carries no tags (legacy tile database shape).
        var row = TileRow("Water Tile", Guid.NewGuid(), hasCollider: false);
        var database = new Database
        {
            Name = databaseName,
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[row.AssetID] = row;

        var mapPath = Path.Combine(Path.GetTempPath(), $"t2d-tags-legacy-map-{Guid.NewGuid():N}.map");
        try
        {
            var saveContext = new EngineContext { CurrentProjectRoot = Path.GetTempPath() };
            var saveScene = new GameScene(saveContext);
            saveScene.Database.Databases.Add(database);

            var map = saveScene.AddNewMap(8, 6);
            map.MapName = "LegacyMap";
            map.TileSize = 32;
            map.TileDatabaseName = databaseName;
            map.TileProperties[1] = 5;
            map.TileIndexDataDictionary[1] = row;
            map.ContextScene = saveScene;
            map.SetGridValue(1, 1, 5);
            map.RebuildTileDataGrid();

            TileMapSerializer.SaveMap(map, mapPath);

            var loadScene = new GameScene(new EngineContext { CurrentProjectRoot = Path.GetTempPath() });
            loadScene.Database.Databases.Add(database);
            var loaded = TileMapSerializer.LoadMap(mapPath, loadScene);

            Assert.NotNull(loaded);
            var cell = Assert.IsType<TileDataComponent>(loaded.TileDataGrid[1, 1]);
            Assert.Empty(cell.Tags);
            Assert.False(cell.hasCollider);
            Assert.Empty(loadScene.Database.Databases[0].Tags);
        }
        finally
        {
            if (File.Exists(mapPath))
                File.Delete(mapPath);
        }
    }
}
