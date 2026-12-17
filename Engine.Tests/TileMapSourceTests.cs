using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

public class TileMapSourceTests
{
    private sealed class StubTileMapSource : ITileMapSource
    {
        private readonly Dictionary<(int X, int Y, int Slice), int> _grid = new();
        private readonly Dictionary<(int X, int Y, int Slice), DataComponent?> _data = new();

        public void Set(int x, int y, int slice, int gridValue, DataComponent? data = null)
        {
            _grid[(x, y, slice)] = gridValue;
            _data[(x, y, slice)] = data;
        }

        public int GetGridValue(int x, int y, int slice)
            => _grid.TryGetValue((x, y, slice), out var value) ? value : 0;

        public DataComponent? GetTileData(int x, int y, int slice)
            => _data.TryGetValue((x, y, slice), out var data) ? data : null;
    }

    private static TileDataComponent Tile(string name, bool solid, params string[] tags) => new()
    {
        AssetID = Guid.NewGuid(),
        DisplayName = name,
        TileSize = 32,
        hasCollider = solid,
        Tags = new List<string>(tags),
    };

    [Fact]
    public void SetTileSourceRoutesCellQueriesToActiveSlice()
    {
        var wall = Tile("Wall", solid: true, "solid");
        var door = Tile("Door", solid: false, "door");
        var source = new StubTileMapSource();
        source.Set(1, 0, 0, 5, wall);
        source.Set(2, 1, 0, 7, door);
        source.Set(1, 0, 1, 9, Tile("Water", solid: false, "water"));

        var map = new Map(3, 2);
        Assert.Equal(0, map.GetGridValue(1, 0));
        Assert.Null(map.GetTileData(1, 0));
        Assert.False(map.IsCellColliderSolid(1, 0));

        map.SetTileSource(source, sliceZ: 0);

        Assert.Same(source, map.TileSource);
        Assert.Equal(0, map.SliceZ);
        Assert.Equal(5, map.GetGridValue(1, 0));
        Assert.Same(wall, map.GetTileData(1, 0));
        Assert.Equal(wall.AssetID, map.GetTileDataId(1, 0));
        Assert.True(map.IsCellColliderSolid(1, 0));
        Assert.False(map.IsCellColliderSolid(2, 1));

        Assert.Equal(new[] { (1, 0) }, map.GetCellsWithTag("solid").ToArray());
        Assert.Equal((1, 0), map.FirstCellWithTag("solid"));
        Assert.Equal((2, 1), map.FirstCellWithTag("door"));
        Assert.Null(map.FirstCellWithTag("missing"));

        // Out-of-bounds follows the normal map contract.
        Assert.Equal(0, map.GetGridValue(-1, 0));
        Assert.Equal(0, map.GetGridValue(3, 0));
        Assert.Null(map.GetTileData(-1, 0));
        Assert.Null(map.GetTileData(3, 0));
        Assert.False(map.IsCellColliderSolid(-1, 0));
        Assert.Equal(Guid.Empty, map.GetTileDataId(3, 0));
    }

    [Fact]
    public void SetSliceZSwitchesSliceAndBumpsVersionOnChange()
    {
        var wall = Tile("Wall", solid: true, "solid");
        var water = Tile("Water", solid: false, "water");
        var source = new StubTileMapSource();
        source.Set(1, 0, 0, 5, wall);
        source.Set(1, 0, 1, 9, water);

        var map = new Map(3, 2);
        map.SetTileSource(source, 0);
        int version0 = map.Version;

        map.SetTileSource(source, 0);
        Assert.Equal(version0, map.Version);

        map.SetSliceZ(1);
        Assert.Equal(1, map.SliceZ);
        Assert.Equal(version0 + 1, map.Version);
        Assert.Equal(9, map.GetGridValue(1, 0));
        Assert.Same(water, map.GetTileData(1, 0));
        Assert.Equal(water.AssetID, map.GetTileDataId(1, 0));
        Assert.False(map.IsCellColliderSolid(1, 0));
        Assert.Equal((1, 0), map.FirstCellWithTag("water"));
        Assert.Null(map.FirstCellWithTag("solid"));

        map.SetSliceZ(1);
        Assert.Equal(version0 + 1, map.Version);

        map.SetSliceZ(0);
        Assert.Equal(version0 + 2, map.Version);
        Assert.Equal(5, map.GetGridValue(1, 0));
        Assert.True(map.IsCellColliderSolid(1, 0));

        map.InvalidateTileSource();
        Assert.Equal(version0 + 3, map.Version);

        map.SetTileSource(null);
        Assert.Null(map.TileSource);
        Assert.Equal(version0 + 4, map.Version);
        Assert.Equal(0, map.GetGridValue(1, 0));
        Assert.False(map.IsCellColliderSolid(1, 0));
    }

    [Fact]
    public void TintAndOpacityComputeRenderColorAndClampOpacity()
    {
        var map = new Map(2, 2);
        Assert.Equal(Color.White, map.Tint);
        Assert.Equal(1f, map.Opacity);
        Assert.Equal(Color.White, map.RenderColor);

        int version = map.Version;
        map.Tint = new Color(200, 100, 50, 255);
        map.Opacity = 0.5f;

        Assert.Equal(0.5f, map.Opacity);
        Assert.Equal(map.Tint * map.Opacity, map.RenderColor);
        Assert.Equal(version, map.Version);

        map.Opacity = 5f;
        Assert.Equal(1f, map.Opacity);
        map.Opacity = -1f;
        Assert.Equal(0f, map.Opacity);
        Assert.Equal(version, map.Version);
    }
}
