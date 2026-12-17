using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

// Iso entity-vs-tile draw-order merge (doc 27 §4, L-item): headless tests for
// the shared painter's sort-key computation and the merged ordering decision.
// GL draws are not exercised here — the merge core (IsoDrawMerge) is pure, and
// the tile/sprite passes feed it through TileMapRenderSystem.IsoTileDraw /
// SpriteRenderSystem's merge entries, reusing the exact keys these tests pin.
public class IsoDrawMergeTests
{
    private const int TileSize = 32;

    private static (float Key, int Seq) KeyOf((float Key, int Seq) entry) => entry;

    private static List<(float Key, int Seq)> Tiles(params float[] keys)
    {
        var list = new List<(float, int)>();
        for(var i = 0; i < keys.Length; i++)
            list.Add((keys[i], i));
        return list;
    }

    private static List<(float Key, int Seq)> Sprites(params float[] keys)
    {
        var list = new List<(float, int)>();
        for(var i = 0; i < keys.Length; i++)
            list.Add((keys[i], i));
        return list;
    }

    private static List<(bool IsTile, int Index)> Merge(List<(float Key, int Seq)> tiles, List<(float Key, int Seq)> sprites)
    {
        var order = new List<(bool, int)>();
        IsoDrawMerge.BuildOrder(tiles, KeyOf, sprites, KeyOf, order);
        return order;
    }

    // --- sort key: the diamond center's authored world Y ---

    [Fact]
    public void TileKeyIsTheDiamondCenterWorldY()
    {
        foreach(var (x, y) in new[] { (0, 0), (1, 0), (0, 1), (2, 1), (5, 3) })
        {
            var topLeft = MapGridMath.CellToWorld(MapGridType.Isometric, x, y, TileSize, TileSize);
            var key = IsoDrawMerge.TileKey(originY: 0f, topLeft.Y, offsetY: 0f, tileHeight: TileSize);
            Assert.Equal(topLeft.Y + TileSize * 0.5f, key);
        }
    }

    [Fact]
    public void TileKeyIncludesMapOriginAndOffset()
    {
        var topLeft = MapGridMath.CellToWorld(MapGridType.Isometric, 3, 2, TileSize, TileSize);
        var key = IsoDrawMerge.TileKey(originY: 100f, topLeft.Y, offsetY: 7f, tileHeight: TileSize);
        Assert.Equal(100f + topLeft.Y + 7f + TileSize * 0.5f, key);
    }

    // Doc 27 semantic: a unit standing ON a cell (WorldPosition.Y at the
    // diamond center) ties exactly with its own tile — same key.
    [Fact]
    public void UnitStandingOnCellCenterTiesWithItsTile()
    {
        var topLeft = MapGridMath.CellToWorld(MapGridType.Isometric, 2, 3, TileSize, TileSize);
        float mapOriginY = 40f;
        float unitWorldY = mapOriginY + topLeft.Y + TileSize * 0.5f;

        var tileKey = IsoDrawMerge.TileKey(mapOriginY, topLeft.Y, 0f, TileSize);
        Assert.Equal(tileKey, unitWorldY);
    }

    // --- merged order decision ---

    [Fact]
    public void TileDrawsFirstOnEqualKey()
    {
        var order = Merge(Tiles(100f), Sprites(100f));
        Assert.Equal(new[] { (true, 0), (false, 0) }, order);
    }

    [Fact]
    public void ColumnScenarioMatchesPainterExpectations()
    {
        // One iso column (tileSize 32 → row step 16): cells at Y 100, 116, 132.
        // A sprite BEHIND (84) draws before the first diamond; a sprite
        // BETWEEN rows (108) draws after cell 1, before cell 2; a unit
        // standing on cell 2 (132) draws after its own diamond, before the
        // front diamond (148).
        var tiles = Tiles(100f, 116f, 132f, 148f);
        var sprites = Sprites(84f, 108f, 132f);
        var order = Merge(tiles, sprites);

        var expected = new (bool, int)[]
        {
            (false, 0), // sprite behind the whole column
            (true, 0),  // diamond 1
            (false, 1), // sprite between rows 1 and 2
            (true, 1),  // diamond 2
            (true, 2),  // unit's own diamond first...
            (false, 2), // ...then the unit standing on it
            (true, 3),  // front diamond occludes the unit's feet
        };
        Assert.Equal(expected, order);
    }

    [Fact]
    public void EqualKeysPreserveStreamOrderBySeq()
    {
        // Same-depth iso row: cells (2,0) and (1,1) share a diamond-center key;
        // enqueue order (Seq) must survive the merge.
        var tiles = Tiles(100f, 100f, 100f);
        var sprites = Sprites(100f);
        var order = Merge(tiles, sprites);

        Assert.Equal(new[] { (true, 0), (true, 1), (true, 2), (false, 0) }, order);
    }

    [Fact]
    public void SortByDepthIsStableThroughSeq()
    {
        var entries = new List<(float Key, int Seq)>
        {
            (100f, 3),
            (100f, 1),
            (50f, 9),
            (100f, 2),
        };
        IsoDrawMerge.SortByDepth(entries, KeyOf);
        Assert.Equal(new[] { (50f, 9), (100f, 1), (100f, 2), (100f, 3) }, entries);
    }

    [Fact]
    public void EmptyStreamsProduceEmptyOrSingleSidedOrder()
    {
        Assert.Empty(Merge(Tiles(), Sprites()));
        Assert.Equal(new[] { (true, 0), (true, 1) }, Merge(Tiles(10f, 20f), Sprites()));
        Assert.Equal(new[] { (false, 0), (false, 1) }, Merge(Tiles(), Sprites(10f, 20f)));
    }

    // --- tile/sprite handshake plumbing (no GL: queue states only) ---

    [Fact]
    public void DrainWithoutMergeReturnsEmptyAndKeepsSystemConsistent()
    {
        var tileRenderer = new TileMapRenderSystem();
        Assert.False(tileRenderer.IsoMergeActive);
        Assert.Empty(tileRenderer.DrainIsoMergeQueue());

        // Drain flag off → Render-side merge never activates; the drain stays
        // a no-op for the sprite pass.
        tileRenderer.SetIsoMergeDrain(false);
        Assert.Empty(tileRenderer.DrainIsoMergeQueue());
    }

    [Fact]
    public void SceneDrainIsEmptyBeforeAnyTilePass()
    {
        var scene = new GameScene();
        Assert.Empty(scene.DrainIsoTileMerge());
    }

    // --- per-frame decisions (extracted from Render for headless tests) ---

    private static Map MapWith(MapGridType gridType) => new Map(4, 4) { GridType = gridType };

    [Fact]
    public void MixedSceneDeactivatesTheMerge()
    {
        var iso = MapWith(MapGridType.Isometric);
        var square = MapWith(MapGridType.Square);

        // Drain expected + all-iso → merge on.
        Assert.True(TileMapRenderSystem.ShouldActivateIsoMerge(true, new[] { iso }));

        // One non-iso map → merge off (legacy LayerOrder map-then-sprites),
        // regardless of order or count.
        Assert.False(TileMapRenderSystem.ShouldActivateIsoMerge(true, new[] { iso, square }));
        Assert.False(TileMapRenderSystem.ShouldActivateIsoMerge(true, new[] { square, iso }));
        Assert.False(TileMapRenderSystem.ShouldActivateIsoMerge(true, new[] { iso, MapWith(MapGridType.DualGrid), iso }));

        // No sprite pass expected → always off, even all-iso.
        Assert.False(TileMapRenderSystem.ShouldActivateIsoMerge(false, new[] { iso }));
    }

    [Fact]
    public void ChunkedPathBypassesIsoMapsOnlyWhileMerging()
    {
        var iso = MapWith(MapGridType.Isometric);
        var square = MapWith(MapGridType.Square);

        // While merging, iso cells interleave per-cell: no chunk baking.
        Assert.False(TileMapRenderSystem.UseChunkedPath(chunkedCachingEnabled: true, iso, isoMergeActive: true));

        // Merge off (or a non-iso map): chunked path as before.
        Assert.True(TileMapRenderSystem.UseChunkedPath(true, iso, isoMergeActive: false));
        Assert.True(TileMapRenderSystem.UseChunkedPath(true, square, isoMergeActive: true));

        // The global toggle still wins.
        Assert.False(TileMapRenderSystem.UseChunkedPath(false, iso, isoMergeActive: false));
    }
}
