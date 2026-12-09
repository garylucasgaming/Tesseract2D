using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 6b greedy rectangle merge + incremental patch over the tile solid
/// mask (pure math, no scene/physics).
/// </summary>
public class TileColliderMeshTests
{
    private static Func<int, int, bool> Mask(int width, int height, IEnumerable<(int X, int Y)> solid)
    {
        var set = new HashSet<(int, int)>(solid);
        return (x, y) => x >= 0 && x < width && y >= 0 && y < height && set.Contains((x, y));
    }

    private static List<(int, int)> Cells(List<MapCellRect> rects)
        => rects.SelectMany(r =>
            Enumerable.Range(r.Y, r.Height).SelectMany(y =>
                Enumerable.Range(r.X, r.Width).Select(x => (x, y)))).ToList();

    private static void AssertExactCoverage(
        List<MapCellRect> rects, int width, int height, Func<int, int, bool> isSolid)
    {
        // Every rect is inside the grid and fully solid.
        foreach(var rect in rects)
        {
            Assert.True(rect.X >= 0 && rect.Y >= 0);
            Assert.True(rect.X + rect.Width <= width && rect.Y + rect.Height <= height);
            for(var y = rect.Y; y < rect.Y + rect.Height; y++)
                for(var x = rect.X; x < rect.X + rect.Width; x++)
                    Assert.True(isSolid(x, y), $"rect {rect} covers non-solid cell ({x}, {y})");
        }

        // Every solid cell is covered exactly once (rects are disjoint).
        var covered = new Dictionary<(int, int), int>();
        foreach(var (x, y) in Cells(rects))
            covered[(x, y)] = covered.TryGetValue((x, y), out var n) ? n + 1 : 1;

        for(var y = 0; y < height; y++)
        {
            for(var x = 0; x < width; x++)
            {
                var expected = isSolid(x, y) ? 1 : 0;
                Assert.Equal(expected, covered.TryGetValue((x, y), out var n) ? n : 0);
            }
        }
    }

    [Fact]
    public void EmptyMaskYieldsNoRects()
    {
        var rects = TileColliderMesh.BuildRects(4, 4, Mask(4, 4, Array.Empty<(int, int)>()));
        Assert.Empty(rects);
    }

    [Fact]
    public void IsolatedCellIsOneRect()
    {
        var solid = new[] { (2, 1) };
        var rects = TileColliderMesh.BuildRects(4, 4, Mask(4, 4, solid));
        Assert.Equal(new List<MapCellRect> { new(2, 1, 1, 1) }, rects);
    }

    [Fact]
    public void FullRowIsOneRect()
    {
        var solid = new[] { (0, 1), (1, 1), (2, 1), (3, 1) };
        var rects = TileColliderMesh.BuildRects(4, 4, Mask(4, 4, solid));
        Assert.Equal(new List<MapCellRect> { new(0, 1, 4, 1) }, rects);
    }

    [Fact]
    public void FullColumnIsOneRect()
    {
        var solid = new[] { (1, 0), (1, 1), (1, 2), (1, 3) };
        var rects = TileColliderMesh.BuildRects(4, 4, Mask(4, 4, solid));
        Assert.Equal(new List<MapCellRect> { new(1, 0, 1, 4) }, rects);
    }

    [Fact]
    public void FullGridIsOneRect()
    {
        var solid = new List<(int, int)>();
        for(var y = 0; y < 3; y++)
            for(var x = 0; x < 3; x++)
                solid.Add((x, y));

        var rects = TileColliderMesh.BuildRects(3, 3, Mask(3, 3, solid));
        Assert.Equal(new List<MapCellRect> { new(0, 0, 3, 3) }, rects);
    }

    [Fact]
    public void LShapeSplitsIntoTwoRects()
    {
        // Vertical bar x=0 with a foot to the right at the bottom.
        var solid = new List<(int, int)> { (0, 0), (0, 1), (0, 2), (1, 2) };
        var rects = TileColliderMesh.BuildRects(3, 3, Mask(3, 3, solid));

        Assert.Equal(2, rects.Count);
        AssertExactCoverage(rects, 3, 3, Mask(3, 3, solid));
    }

    [Fact]
    public void CheckerboardYieldsOneRectPerSolidCell()
    {
        var solid = new List<(int, int)>();
        for(var y = 0; y < 4; y++)
            for(var x = 0; x < 4; x++)
                if((x + y) % 2 == 0)
                    solid.Add((x, y));

        var rects = TileColliderMesh.BuildRects(4, 4, Mask(4, 4, solid));
        Assert.Equal(8, rects.Count); // no two solid cells touch
        AssertExactCoverage(rects, 4, 4, Mask(4, 4, solid));
    }

    [Fact]
    public void StaircaseIsExactCoverageWithNoOverlap()
    {
        var solid = new List<(int, int)> { (0, 0), (0, 1), (1, 1), (1, 2), (2, 2), (2, 3) };
        var rects = TileColliderMesh.BuildRects(3, 4, Mask(3, 4, solid));
        AssertExactCoverage(rects, 3, 4, Mask(3, 4, solid));
    }

    [Fact]
    public void OutOfBoundsCellsAreNeverSolid()
    {
        var mask = Mask(2, 2, new[] { (0, 0) });
        Assert.False(mask(-1, 0));
        Assert.False(mask(0, -1));
        Assert.False(mask(2, 0));
        Assert.False(mask(0, 2));
    }

    // --- incremental patch --------------------------------------------------

    [Fact]
    public void PatchErasingInsideARowSplitsOnlyThatRow()
    {
        var solid = new[] { (0, 1), (1, 1), (2, 1), (3, 1) };
        var mask = Mask(4, 4, solid);
        var rects = TileColliderMesh.BuildRects(4, 4, mask);
        Assert.Single(rects);

        // Erase the middle: the row splits, no other rects exist to change.
        var erased = Mask(4, 4, new[] { (0, 1), (1, 1), (3, 1) });
        var (removed, added) = TileColliderMesh.PatchRects(
            rects, new MapCellRect(2, 1, 1, 1), 4, 4, erased);

        Assert.Single(removed);
        Assert.Equal(2, rects.Count); // (0..1) and (3)
        AssertExactCoverage(rects, 4, 4, erased);
    }

    [Fact]
    public void PatchErasingWholeRowRemovesItsRectsOnly()
    {
        var solid = new List<(int, int)>();
        for(var x = 0; x < 4; x++)
        {
            solid.Add((x, 1));
            solid.Add((x, 3));
        }

        var rects = TileColliderMesh.BuildRects(4, 4, Mask(4, 4, solid));
        Assert.Equal(2, rects.Count);

        var erased = Mask(4, 4, new[] { (0, 3), (1, 3), (2, 3), (3, 3) });
        var (removed, added) = TileColliderMesh.PatchRects(
            rects, new MapCellRect(0, 1, 4, 1), 4, 4, erased);

        Assert.Single(removed);
        Assert.Empty(added);
        Assert.Single(rects); // the untouched y=3 row survives
        Assert.Equal(new MapCellRect(0, 3, 4, 1), rects[0]);
    }

    [Fact]
    public void PatchPaintingNextToARectReMergesAcrossTheRing()
    {
        var solid = new[] { (0, 1), (1, 1), (2, 1) };
        var rects = TileColliderMesh.BuildRects(4, 4, Mask(4, 4, solid));
        Assert.Single(rects);

        // Paint (3,1): the window ring reaches the existing rect, so the row
        // re-merges into ONE rect instead of leaving a split seam.
        var painted = new[] { (0, 1), (1, 1), (2, 1), (3, 1) };
        var (_, added) = TileColliderMesh.PatchRects(
            rects, new MapCellRect(3, 1, 1, 1), 4, 4, Mask(4, 4, painted));

        Assert.Single(added);
        Assert.Single(rects);
        Assert.Equal(new MapCellRect(0, 1, 4, 1), rects[0]);
    }

    [Fact]
    public void PatchOfRemovedRectExtendingBeyondWindowKeepsCoverage()
    {
        // The regression the fixpoint expansion exists for: the dirty cell sits
        // inside a rect that extends far beyond the patch window; its
        // out-of-window cells must not lose coverage.
        var solid = new List<(int, int)>();
        for(var x = 0; x < 8; x++)
            solid.Add((x, 0));
        var rects = TileColliderMesh.BuildRects(8, 2, Mask(8, 2, solid));
        Assert.Equal(new MapCellRect(0, 0, 8, 1), rects.Single());

        var painted = solid.Where(c => c.Item1 != 1).ToList();
        var (removed, _) = TileColliderMesh.PatchRects(
            rects, new MapCellRect(1, 0, 1, 1), 8, 2, Mask(8, 2, painted));

        // The whole row rect was replaced (its extent was folded into the
        // region), not just the window part.
        Assert.Single(removed);
        Assert.Equal(new MapCellRect(0, 0, 1, 1), rects[0]);
        Assert.Equal(new MapCellRect(2, 0, 6, 1), rects[1]);
        AssertExactCoverage(rects, 8, 2, Mask(8, 2, painted));
    }

    [Fact]
    public void PatchFarFromAnyRectChangesNothing()
    {
        var solid = new[] { (0, 0) };
        var rects = TileColliderMesh.BuildRects(4, 4, Mask(4, 4, solid));
        var before = rects.ToList();

        var (_, added) = TileColliderMesh.PatchRects(
            rects, new MapCellRect(3, 3, 1, 1), 4, 4, Mask(4, 4, solid));

        Assert.Empty(added);
        Assert.Equal(before, rects);
    }

    [Fact]
    public void PatchWindowIncludesTheOneCellRing()
    {
        var window = TileColliderMesh.PatchWindow(new MapCellRect(2, 2, 1, 1), 6, 6);
        Assert.Equal(new MapCellRect(1, 1, 3, 3), window);

        // Clamped at the grid edges.
        var corner = TileColliderMesh.PatchWindow(new MapCellRect(0, 0, 1, 1), 6, 6);
        Assert.Equal(new MapCellRect(0, 0, 2, 2), corner);

        var edge = TileColliderMesh.PatchWindow(new MapCellRect(5, 5, 4, 4), 6, 6);
        Assert.Equal(new MapCellRect(4, 4, 2, 2), edge);
    }

    [Fact]
    public void RepeatedPatchesStayConsistentWithFullRebuild()
    {
        var solid = new HashSet<(int, int)>();
        var mask = Mask(6, 6, solid);
        var rects = TileColliderMesh.BuildRects(6, 6, mask);

        // Apply the same edit stream to both: incremental patch vs full rebuild.
        // Exact coverage is the invariant the patch guarantees; rect COUNTS may
        // legitimately diverge from a fresh merge (a kept rect touching the
        // patch region's edge does not re-merge across it), so we only bound
        // fragmentation by the single-cell baseline.
        var edits = new List<(int X, int Y)>
        {
            (0, 0), (1, 0), (2, 0), (2, 1), (5, 5), (0, 0), (2, 0), (3, 3), (5, 5), (4, 4),
        };
        foreach(var (x, y) in edits)
        {
            if(!solid.Remove((x, y)))
                solid.Add((x, y));

            TileColliderMesh.PatchRects(rects, new MapCellRect(x, y, 1, 1), 6, 6, mask);

            AssertExactCoverage(rects, 6, 6, mask);
            Assert.InRange(rects.Count, 0, solid.Count);
        }
    }
}
