using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Grid-type serialization (Phase 2 of the tilemap refactor): the field must be
/// additive — legacy YAML without it loads as Square and saves back loadable.
/// </summary>
public class MapGridRoundTripTests
{
    [Fact]
    public void SaveAndLoadPreservesAllGridTypes()
    {
        string dir = Path.Combine(Path.GetTempPath(), "t2d-map-gridtype-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var gridType in new[] { MapGridType.Square, MapGridType.DualGrid, MapGridType.Isometric })
            {
                var map = new Map(3, 2)
                {
                    MapName = $"Grid {gridType}",
                    TileSize = 16,
                    GridType = gridType,
                };
                map.SetGridValue(0, 0, 7);
                map.SetGridValue(2, 1, 9);

                string path = Path.Combine(dir, $"{gridType}.yaml");
                TileMapSerializer.SaveMap(map, path);

                var loaded = TileMapSerializer.LoadMap(path);
                Assert.NotNull(loaded);
                Assert.Equal(gridType, loaded.GridType);
                Assert.Equal(7, loaded.GetGridValue(0, 0));
                Assert.Equal(9, loaded.GetGridValue(2, 1));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LegacyYamlWithoutGridTypeLoadsAsSquareAndSavesBackLoadable()
    {
        string dir = Path.Combine(Path.GetTempPath(), "t2d-map-gridtype-legacy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "Legacy.yaml");
            File.WriteAllText(path, string.Join('\n',
                "Version: 1",
                "MapName: Legacy Map",
                "Width: 2",
                "Height: 2",
                "TileSize: 16",
                "GridFlattened: [5, 0, 0, 3]"));

            string yaml = File.ReadAllText(path);
            Assert.DoesNotContain("GridType", yaml, StringComparison.Ordinal);

            var loaded = TileMapSerializer.LoadMap(path);
            Assert.NotNull(loaded);
            Assert.Equal(MapGridType.Square, loaded.GridType);
            Assert.Equal(5, loaded.GetGridValue(0, 0));
            Assert.Equal(3, loaded.GetGridValue(1, 1));

            // The save must stay a legacy-compatible map file.
            string savedPath = Path.Combine(dir, "Legacy-resaved.yaml");
            TileMapSerializer.SaveMap(loaded, savedPath);
            Assert.Contains("GridType: Square", File.ReadAllText(savedPath), StringComparison.Ordinal);

            var reloaded = TileMapSerializer.LoadMap(savedPath);
            Assert.NotNull(reloaded);
            Assert.Equal(MapGridType.Square, reloaded.GridType);
            Assert.Equal(5, reloaded.GetGridValue(0, 0));
            Assert.Equal(3, reloaded.GetGridValue(1, 1));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
