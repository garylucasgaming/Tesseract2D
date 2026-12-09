using Engine.Core.Gameplay;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 4a smart-tiling resolver: dir4 16-slot blob, dir8 47-slot standard blob
/// (corner rule), dual 16-slot resolution, override precedence, template-region
/// slot→sheet math, and plain-grid neighbor sampling.
/// </summary>
public class TileRulesetResolverTests
{
    private static TileNeighbors Cardinals(bool n, bool e, bool s, bool w)
        => new TileNeighbors(n, e, s, w);

    private static TileRulesetFamily Family(
        TileMatchMode mode,
        int templateX = 0,
        int templateY = 0,
        int templateColumns = 4,
        int templateRows = 4)
        => new TileRulesetFamily
        {
            Name = "Test",
            CustomValue = 1,
            MatchMode = mode,
            TemplateX = templateX,
            TemplateY = templateY,
            TemplateColumns = templateColumns,
            TemplateRows = templateRows,
        };

    // --- dir4: all 16 combinations -----------------------------------------

    [Fact]
    public void Dir4SlotCoversAllSixteenEdgeCombinations()
    {
        for (int mask = 0; mask < 16; mask++)
        {
            var neighbors = Cardinals(
                n: (mask & 8) != 0,
                e: (mask & 4) != 0,
                s: (mask & 2) != 0,
                w: (mask & 1) != 0);

            Assert.Equal(mask, TileRulesetResolver.ResolveSlot(TileMatchMode.Dir4, neighbors));
            Assert.Equal(mask, TileRulesetResolver.CanonicalNeighborMask(TileMatchMode.Dir4, neighbors));
        }
    }

    [Fact]
    public void Dir4TemplateResolvesEverySlotToDistinctSheetTile()
    {
        // 4x4 region at sheet tile (3, 2), sheet is 8 tiles wide.
        var family = Family(TileMatchMode.Dir4, templateX: 3, templateY: 2);
        int sheetColumns = 8;

        var seen = new HashSet<int>();
        for (int slot = 0; slot < 16; slot++)
        {
            var neighbors = Cardinals(
                n: (slot & 8) != 0,
                e: (slot & 4) != 0,
                s: (slot & 2) != 0,
                w: (slot & 1) != 0);

            Assert.True(TileRulesetResolver.TryResolveSheetTileIndex(family, neighbors, sheetColumns, out var tileIndex));
            int expected = (2 + slot / 4) * 8 + 3 + slot % 4;
            Assert.Equal(expected, tileIndex);
            Assert.True(seen.Add(tileIndex), $"dir4 slot {slot} collided with another slot");
        }
    }

    // --- dir8: 47-slot standard blob + corner rule --------------------------

    /// <summary>
    /// Independent brute-force enumeration of the 47 corner-rule-valid dir8
    /// masks in the documented slot order: slots 0–15 are the cornerless masks
    /// (slot = edge mask), slots 16–46 are the corner variants ascending by
    /// (edge mask, corner nibble). Corner nibble here: NE=1, SE=2, SW=4, NW=8.
    /// </summary>
    private static List<int> ExpectedDir8MasksOrdered()
    {
        bool CornersValid(int cardinal, int corners)
        {
            bool neOk = (corners & 1) == 0 || ((cardinal & 8) != 0 && (cardinal & 4) != 0);
            bool seOk = (corners & 2) == 0 || ((cardinal & 2) != 0 && (cardinal & 4) != 0);
            bool swOk = (corners & 4) == 0 || ((cardinal & 2) != 0 && (cardinal & 1) != 0);
            bool nwOk = (corners & 8) == 0 || ((cardinal & 8) != 0 && (cardinal & 1) != 0);
            return neOk && seOk && swOk && nwOk;
        }

        var cornerVariants = new List<(int Mask, int Cardinal, int Corners)>();
        for (int mask = 0; mask < 256; mask++)
        {
            int cardinal = mask & 0xF;
            int corners = mask >> 4;
            if (corners != 0 && CornersValid(cardinal, corners))
                cornerVariants.Add((mask, cardinal, corners));
        }

        var slots = new List<int>();
        for (int cardinal = 0; cardinal < 16; cardinal++)
            slots.Add(cardinal); // cornerless variant, keyed like dir4
        slots.AddRange(cornerVariants
            .OrderBy(v => v.Cardinal)
            .ThenBy(v => v.Corners)
            .Select(v => v.Mask));
        return slots;
    }

    [Fact]
    public void Dir8HasExactlyFortySevenSlotsInDocumentedOrder()
    {
        var expected = ExpectedDir8MasksOrdered();
        Assert.Equal(47, expected.Count);

        for (int slot = 0; slot < expected.Count; slot++)
        {
            Assert.True(TileRulesetResolver.TryDir8MaskForSlot(slot, out var mask));
            Assert.Equal(expected[slot], mask);
            Assert.Equal(slot, TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, MaskToNeighbors(mask)));
        }
    }

    [Fact]
    public void Dir8SlotTableBoundsAreIsolatedAndFullBlob()
    {
        Assert.True(TileRulesetResolver.TryDir8MaskForSlot(0, out var isolatedMask));
        Assert.Equal(0, isolatedMask);
        Assert.True(TileRulesetResolver.TryDir8MaskForSlot(46, out var fullMask));
        Assert.Equal(255, fullMask); // all 8 neighbors
        Assert.False(TileRulesetResolver.TryDir8MaskForSlot(47, out _));
        Assert.False(TileRulesetResolver.TryDir8MaskForSlot(-1, out _));
    }

    [Fact]
    public void Dir8FirstSixteenSlotsMatchDir4Slots()
    {
        // The cornerless masks come first, so a dir8 template's first 16 slots
        // coincide with the dir4 slots of the same edges.
        for (int mask = 0; mask < 16; mask++)
        {
            var neighbors = Cardinals(
                n: (mask & 8) != 0,
                e: (mask & 4) != 0,
                s: (mask & 2) != 0,
                w: (mask & 1) != 0);
            Assert.Equal(
                TileRulesetResolver.ResolveSlot(TileMatchMode.Dir4, neighbors),
                TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, neighbors));
        }
    }

    [Fact]
    public void Dir8CornerWithoutBothAdjacentEdgesDropsToEdgeTile()
    {
        // NW corner sampled but neither N nor W present: the corner cannot draw,
        // so the cell must resolve to the same slot as its edges alone — an edge
        // (or isolated) tile, never a corner tile.
        var nwAlone = new TileNeighbors(NorthWest: true);
        Assert.Equal(0, TileRulesetResolver.CanonicalNeighborMask(TileMatchMode.Dir8, nwAlone));
        Assert.Equal(
            TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, default(TileNeighbors)),
            TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, nwAlone));

        // W present + NW sampled without N → plain W edge tile.
        var westWithOrphanNw = new TileNeighbors(West: true, NorthWest: true);
        Assert.Equal(
            TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, Cardinals(false, false, false, true)),
            TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, westWithOrphanNw));

        // N present + NW sampled without W → plain N edge tile.
        var northWithOrphanNw = new TileNeighbors(North: true, NorthWest: true);
        Assert.Equal(
            TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, Cardinals(true, false, false, false)),
            TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, northWithOrphanNw));
    }

    [Fact]
    public void Dir8ValidCornerRequiresBothAdjacentEdgesAndChangesSlot()
    {
        // N + E present: NE is a real corner and must land on a corner slot.
        var innerCorner = new TileNeighbors(North: true, East: true, NorthEast: true);
        Assert.NotEqual(
            TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, Cardinals(true, true, false, false)),
            TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, innerCorner));

        // Adding SE without S must NOT change the resolution (SE is invalid).
        var withInvalidSe = new TileNeighbors(North: true, East: true, NorthEast: true, SouthEast: true);
        Assert.Equal(
            TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, innerCorner),
            TileRulesetResolver.ResolveSlot(TileMatchMode.Dir8, withInvalidSe));
        // Canonical mask of N+E+NE with SE sampled (S missing → SE dropped) is 8|4|16 = 28.
        Assert.Equal(28, TileRulesetResolver.CanonicalNeighborMask(TileMatchMode.Dir8, withInvalidSe));
    }

    [Fact]
    public void Dir8CanonicalMaskDropsInvalidCornersForEveryRawMask()
    {
        for (int mask = 0; mask < 256; mask++)
        {
            var neighbors = MaskToNeighbors(mask);
            int canonical = TileRulesetResolver.CanonicalNeighborMask(TileMatchMode.Dir8, neighbors);

            // Canonicalization is idempotent: the canonical mask always
            // satisfies the corner rule.
            Assert.Equal(canonical, TileRulesetResolver.CanonicalNeighborMask(TileMatchMode.Dir8, MaskToNeighbors(canonical)));

            // And it only ever REMOVES bits (never adds), with edges untouched.
            Assert.Equal(mask & 0xF, canonical & 0xF);
            Assert.Equal(0, canonical & ~mask);
        }
    }

    // --- overrides -----------------------------------------------------------

    [Fact]
    public void OverrideBeatsTemplateOnExactMaskMatch()
    {
        var family = Family(TileMatchMode.Dir4);
        family.Overrides.Add(new TileRuleOverride(NeighborMask: 8, SheetTileIndex: 99)); // {N}
        family.Overrides.Add(new TileRuleOverride(NeighborMask: 0, SheetTileIndex: 55)); // isolated

        Assert.True(TileRulesetResolver.TryResolveSheetTileIndex(family, Cardinals(true, false, false, false), 8, out var northTile));
        Assert.Equal(99, northTile);

        // Override wins even though slot 0 has a normal template tile.
        Assert.True(TileRulesetResolver.TryResolveSheetTileIndex(family, default(TileNeighbors), 8, out var isolatedTile));
        Assert.Equal(55, isolatedTile);

        // No override for {E} → template path: slot 4 (E=4) → row 1, col 0 → tile 8.
        Assert.True(TileRulesetResolver.TryResolveSheetTileIndex(family, Cardinals(false, true, false, false), 8, out var eastTile));
        Assert.Equal(8, eastTile);
    }

    [Fact]
    public void Dir8OverrideMatchesCanonicalMaskNotRawSample()
    {
        var family = Family(TileMatchMode.Dir8, templateX: 0, templateY: 0, templateColumns: 6, templateRows: 8);
        // Canonical mask of N+E+NE (SE sampled but S missing → dropped) = 8|4|16 = 28.
        family.Overrides.Add(new TileRuleOverride(NeighborMask: 28, SheetTileIndex: 120));
        family.Overrides.Add(new TileRuleOverride(NeighborMask: 28 | 32, SheetTileIndex: 999)); // invalid-corner mask never matches

        var neighbors = new TileNeighbors(North: true, East: true, NorthEast: true, SouthEast: true);
        Assert.True(TileRulesetResolver.TryResolveSheetTileIndex(family, neighbors, 10, out var tileIndex));
        Assert.Equal(120, tileIndex);
    }

    // --- dual: 16-slot resolution --------------------------------------------

    [Fact]
    public void DualSlotCoversAllSixteenCornerCombinations()
    {
        for (int slot = 0; slot < 16; slot++)
        {
            var neighbors = TileNeighbors.FromDualCorners(
                topLeft: (slot & 8) != 0,
                topRight: (slot & 4) != 0,
                bottomLeft: (slot & 2) != 0,
                bottomRight: (slot & 1) != 0);

            Assert.Equal(slot, TileRulesetResolver.ResolveSlot(TileMatchMode.Dual, neighbors));
        }
    }

    [Fact]
    public void DualSlotZeroResolvesToNothingWithoutOverride()
    {
        var family = Family(TileMatchMode.Dual);
        Assert.False(TileRulesetResolver.TryResolveSheetTileIndex(family, TileNeighbors.FromDualCorners(false, false, false, false), 8, out _));

        // An explicit override for mask 0 still wins and draws.
        family.Overrides.Add(new TileRuleOverride(NeighborMask: 0, SheetTileIndex: 77));
        Assert.True(TileRulesetResolver.TryResolveSheetTileIndex(family, TileNeighbors.FromDualCorners(false, false, false, false), 8, out var tileIndex));
        Assert.Equal(77, tileIndex);
    }

    [Fact]
    public void DualTemplateMapsSlotToSheetTile()
    {
        var family = Family(TileMatchMode.Dual, templateX: 0, templateY: 0);
        // TL+BL+BR filled → slot (1<<3)|(0<<2)|(1<<1)|1 = 11 → row 2, col 3 → sheet tile 2*8+3 = 19.
        var neighbors = TileNeighbors.FromDualCorners(true, false, true, true);
        Assert.True(TileRulesetResolver.TryResolveSheetTileIndex(family, neighbors, 8, out var tileIndex));
        Assert.Equal(19, tileIndex);
    }

    // --- template region math --------------------------------------------------

    [Fact]
    public void TemplateRegionMapsSlotsRowMajorWithinRegion()
    {
        var family = Family(TileMatchMode.Dir4, templateX: 3, templateY: 2);

        Assert.True(TileRulesetResolver.TrySlotToSheetTileIndex(family, 0, 8, out var slot0));
        Assert.Equal(2 * 8 + 3, slot0);

        Assert.True(TileRulesetResolver.TrySlotToSheetTileIndex(family, 5, 8, out var slot5));
        Assert.Equal(3 * 8 + 3 + 1, slot5);

        Assert.True(TileRulesetResolver.TrySlotToSheetTileIndex(family, 15, 8, out var slot15));
        Assert.Equal(5 * 8 + 3 + 3, slot15);
    }

    [Fact]
    public void FortySevenSlotTemplateUsesSixByEightRegion()
    {
        var family = Family(TileMatchMode.Dir8, templateX: 1, templateY: 4, templateColumns: 6, templateRows: 8);

        Assert.True(TileRulesetResolver.TrySlotToSheetTileIndex(family, 0, 10, out var first));
        Assert.Equal(4 * 10 + 1, first);

        Assert.True(TileRulesetResolver.TrySlotToSheetTileIndex(family, 46, 10, out var last));
        Assert.Equal((4 + 7) * 10 + 1 + 4, last);

        // Region covers 48 slots; 47 used, 48th addressable but unused.
        Assert.True(TileRulesetResolver.TrySlotToSheetTileIndex(family, 47, 10, out _));
        Assert.False(TileRulesetResolver.TrySlotToSheetTileIndex(family, 48, 10, out _));
    }

    [Fact]
    public void TemplateRegionRejectsDegenerateMath()
    {
        Assert.False(TileRulesetResolver.TrySlotToSheetTileIndex(Family(TileMatchMode.Dir4, templateColumns: 0), 0, 8, out _));
        Assert.False(TileRulesetResolver.TrySlotToSheetTileIndex(Family(TileMatchMode.Dir4, templateRows: 0), 0, 8, out _));
        Assert.False(TileRulesetResolver.TrySlotToSheetTileIndex(Family(TileMatchMode.Dir4), 0, 0, out _));
        Assert.False(TileRulesetResolver.TrySlotToSheetTileIndex(Family(TileMatchMode.Dir4), -1, 8, out _));
        Assert.False(TileRulesetResolver.TrySlotToSheetTileIndex(null, 0, 8, out _));
        Assert.False(TileRulesetResolver.TryResolveSheetTileIndex(null, default, 8, out _));
    }

    [Fact]
    public void ExpectedSlotCountMatchesMatchMode()
    {
        Assert.Equal(16, TileRulesetResolver.ExpectedSlotCount(TileMatchMode.Dir4));
        Assert.Equal(47, TileRulesetResolver.ExpectedSlotCount(TileMatchMode.Dir8));
        Assert.Equal(16, TileRulesetResolver.ExpectedSlotCount(TileMatchMode.Dual));
    }

    // --- plain-grid sampling ---------------------------------------------------

    /// <summary>
    /// 3x3 grid indexed [x, y]. C# initializer braces are rows of the FIRST
    /// index, so each brace below is one x-column (fixed x, varying y):
    ///   y=0: 1 0 1
    ///   y=1: 1 1 0
    ///   y=2: 0 1 1
    /// </summary>
    private static readonly int[,] SampleGrid =
    {
        { 1, 1, 0 }, // x=0: (0,0)=1, (0,1)=1, (0,2)=0
        { 0, 1, 1 }, // x=1: (1,0)=0, (1,1)=1, (1,2)=1
        { 1, 0, 1 }, // x=2: (2,0)=1, (2,1)=0, (2,2)=1
    };

    [Fact]
    public void SampleNeighborsReadsAllEightSurroundingCells()
    {
        var neighbors = TileRulesetResolver.SampleNeighbors(SampleGrid, 1, 1);
        Assert.Equal(new TileNeighbors(
            North: false,        // (1,0) = 0
            East: false,         // (2,1) = 0
            South: true,         // (1,2) = 1
            West: true,          // (0,1) = 1
            NorthEast: true,     // (2,0) = 1
            SouthEast: true,     // (2,2) = 1
            SouthWest: false,    // (0,2) = 0
            NorthWest: true),    // (0,0) = 1
            neighbors);
    }

    [Fact]
    public void SampleNeighborsTreatsOutOfBoundsAsEmpty()
    {
        var neighbors = TileRulesetResolver.SampleNeighbors(SampleGrid, 0, 0);
        Assert.Equal(new TileNeighbors(South: true, SouthEast: true), neighbors);
    }

    [Fact]
    public void SampleNeighborsAcceptsDelegateGrids()
    {
        TileNeighbors neighbors = TileRulesetResolver.SampleNeighbors((x, y) => x == 0 && y == 0 ? 5 : 0, 0, 0);
        Assert.Equal(default(TileNeighbors), neighbors); // target cell itself is never sampled

        neighbors = TileRulesetResolver.SampleNeighbors((x, y) => x == 0 && y == -1 ? 3 : 0, 0, 0);
        Assert.Equal(new TileNeighbors(North: true), neighbors);
    }

    [Fact]
    public void SampleDualCornersReadsTheFourSurroundingLogicalCells()
    {
        // Display tile (1,1) reads TL=(0,0), TR=(1,0), BL=(0,1), BR=(1,1).
        var corners = TileRulesetResolver.SampleDualCorners(SampleGrid, 1, 1);
        Assert.Equal(TileNeighbors.FromDualCorners(true, false, true, true), corners);
        Assert.Equal(11, TileRulesetResolver.ResolveSlot(TileMatchMode.Dual, corners));
    }

    // --- family lookup ----------------------------------------------------------

    [Fact]
    public void RulesetFindsFamilyByCustomValue()
    {
        var ruleset = new TileRuleset { RulesetName = "Terrain" };
        var grass = Family(TileMatchMode.Dir4);
        grass.CustomValue = 1;
        var cliff = Family(TileMatchMode.Dir8);
        cliff.CustomValue = 2;
        ruleset.Families.Add(grass);
        ruleset.Families.Add(cliff);

        Assert.Same(grass, ruleset.FindFamily(1));
        Assert.Same(cliff, ruleset.FindFamily(2));
        Assert.Null(ruleset.FindFamily(3));
    }

    // --- Phase 4b random variants --------------------------------------------

    [Fact]
    public void EmptyVariantListKeepsTemplateResolution()
    {
        var family = Family(TileMatchMode.Dir4);
        Assert.Equal(0, TileRulesetResolver.PickVariant(family, 3, 4, 0, 0));
        Assert.Equal(7, TileRulesetResolver.PickVariant(null, 3, 4, 0, 7));
    }

    [Fact]
    public void VariantPickIsDeterministicPerCellAndSlot()
    {
        var family = Family(TileMatchMode.Dir4);
        family.Variants.Add(new TileVariant(20));
        family.Variants.Add(new TileVariant(21));
        family.Variants.Add(new TileVariant(22));

        var first = TileRulesetResolver.PickVariant(family, 5, 9, 3, 0);
        Assert.Equal(first, TileRulesetResolver.PickVariant(family, 5, 9, 3, 0));
        // Same slot elsewhere can pick differently; a different slot re-seeds.
        var picks = new HashSet<int>();
        for (var slot = 0; slot < 16; slot++)
        {
            picks.Add(TileRulesetResolver.PickVariant(family, 5, 9, slot, 0));
        }

        Assert.Subset(new HashSet<int> { 20, 21, 22 }, picks);
        // The pick is always one of the variants, never the fallback.
        Assert.Contains(first, new HashSet<int> { 20, 21, 22 });
    }

    [Fact]
    public void WeightedVariantPickHonorsWeights()
    {
        // One heavy variant (weight 9) and one light (weight 1): across a large
        // spread of cells the heavy one wins ~90% of the time (bounds-checked,
        // never an exact ratio assertion).
        var family = Family(TileMatchMode.Dir4);
        family.Variants.Add(new TileVariant(30, 9));
        family.Variants.Add(new TileVariant(31, 1));

        var heavy = 0;
        var light = 0;
        for (var x = 0; x < 20; x++)
        {
            for (var y = 0; y < 20; y++)
            {
                var pick = TileRulesetResolver.PickVariant(family, x, y, 0, 0);
                if (pick == 30) heavy++;
                else if (pick == 31) light++;
            }
        }

        Assert.Equal(400, heavy + light);
        // Weight 9 vs 1 over 400 cells: the heavy variant must dominate by a
        // wide margin (not an exact-ratio assertion).
        Assert.True(heavy > light * 3, $"heavy={heavy}, light={light}");
    }

    private static TileNeighbors MaskToNeighbors(int mask)
    {
        return new TileNeighbors(
            North: (mask & TileRulesetResolver.MaskNorth) != 0,
            East: (mask & TileRulesetResolver.MaskEast) != 0,
            South: (mask & TileRulesetResolver.MaskSouth) != 0,
            West: (mask & TileRulesetResolver.MaskWest) != 0,
            NorthEast: (mask & TileRulesetResolver.MaskNorthEast) != 0,
            SouthEast: (mask & TileRulesetResolver.MaskSouthEast) != 0,
            SouthWest: (mask & TileRulesetResolver.MaskSouthWest) != 0,
            NorthWest: (mask & TileRulesetResolver.MaskNorthWest) != 0);
    }
}
