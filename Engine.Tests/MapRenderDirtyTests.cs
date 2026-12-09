using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 6a chunked render caching — the map-side dirty queue the render
/// system consumes: cell writes mark raw cell rects, render-affecting property
/// changes mark the whole map, data-only writes do not, and the queue is
/// bounded (a huge edit stroke collapses into one full-map flag).
/// </summary>
public class MapRenderDirtyTests
{
    private static Map NewMap(int width = 4, int height = 4) => new(width, height);

    [Fact]
    public void SetGridValueMarksExactlyThatCell()
    {
        var map = NewMap();
        map.SetGridValue(2, 3, 5);

        var drained = new List<MapCellRect>();
        Assert.True(map.DrainRenderDirty(drained, out var allDirty));
        Assert.False(allDirty);
        Assert.Equal(new List<MapCellRect> { new(2, 3, 1, 1) }, drained);

        // Consumed state does not re-fire.
        Assert.False(map.DrainRenderDirty(new List<MapCellRect>(), out _));
    }

    [Fact]
    public void MultipleCellWritesQueueMultipleRects()
    {
        var map = NewMap();
        map.SetGridValue(0, 0, 1);
        map.SetGridValue(3, 3, 1);

        var rects = new List<MapCellRect>();
        Assert.True(map.DrainRenderDirty(rects, out var allDirty));
        Assert.False(allDirty);
        Assert.Equal(2, rects.Count);
    }

    [Fact]
    public void MarkAllChunksDirtyDrainsAsFullMap()
    {
        var map = NewMap();
        map.MarkCellsDirty(1, 1);
        map.MarkAllChunksDirty(); // also collapses queued rects

        var drained = new List<MapCellRect>();
        Assert.True(map.DrainRenderDirty(drained, out var allDirty));
        Assert.True(allDirty);
        Assert.Empty(drained);    }

    [Fact]
    public void QueuedRectsAreClampedToTheGridAndOutsideMarksDrop()
    {
        var map = NewMap();
        map.MarkCellsDirty(-5, -5);
        Assert.False(map.DrainRenderDirty(new List<MapCellRect>(), out _));

        // Partially inside: clamps to the in-grid part.
        map.MarkCellsDirty(new MapCellRect(-1, -1, 2, 2));
        var rects = new List<MapCellRect>();
        Assert.True(map.DrainRenderDirty(rects, out _));
        Assert.Equal(new List<MapCellRect> { new(0, 0, 1, 1) }, rects);
    }

    [Fact]
    public void OverflowCollapsesIntoFullMapDirty()
    {
        var map = NewMap();
        for (var i = 0; i < 512; i++)
        {
            map.MarkCellsDirty(i % 4, i % 4);
        }

        Assert.True(map.DrainRenderDirty(new List<MapCellRect>(), out var allDirty));
        Assert.True(allDirty);
    }

    [Fact]
    public void GridAssignmentMarksWholeMap()
    {
        var map = NewMap();
        map.Grid = new int[4, 4];
        Assert.True(map.DrainRenderDirty(new List<MapCellRect>(), out var allDirty));
        Assert.True(allDirty);
    }

    [Fact]
    public void PropertyChangesMarkWholeMap()
    {
        // Each of these changes what the baked chunks must contain.
        var changes = new Action<Map>[]
        {
            m => m.TileSize = 16,
            m => m.TileSetPath = "tiles.png",
            m => m.GridType = MapGridType.Isometric,
            m => m.Origin = new Microsoft.Xna.Framework.Vector2(3f, 4f),
            m => m.TileProperties = new Dictionary<int, int> { [1] = 2 },
            m => m.TileRulesetPath = "rules.tilerules.yaml",
            m => m.Resize(8, 8),
            m => m.GridFlattened = new List<int> { 1, 2, 3, 4 },
        };

        foreach (var change in changes)
        {
            var map = NewMap();
            change(map);
            Assert.True(map.DrainRenderDirty(new List<MapCellRect>(), out var allDirty));
            Assert.True(allDirty);
        }
    }

    [Fact]
    public void DataOnlyWritesDoNotDirty()
    {
        // TileDataGrid is gameplay data — the renderer never reads it, so
        // per-cell data edits must not re-bake chunks.
        var map = NewMap();
        map.SetTileData(0, 0, null);
        map.RebuildTileDataGrid();
        Assert.False(map.DrainRenderDirty(new List<MapCellRect>(), out _));
    }
}
