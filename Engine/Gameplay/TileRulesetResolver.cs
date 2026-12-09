namespace Engine.Core.Gameplay;

/// <summary>
/// Pure smart-tiling resolver: given a family (ruleset data), the neighbor state
/// around a target cell, and the tilesheet column count, resolves the sheet tile
/// index the target cell should display. Works on plain data only (grid arrays,
/// ruleset model objects) — no map, scene, or editor types.
///
/// Slot conventions (locked, keep consistent with the tool UI):
/// - <b>dir4</b>: 16 slots. Slot = edge mask with N=8, E=4, S=2, W=1
///   (N/E/S/W = up/right/down/left in logical grid space). Slot 0 is the
///   isolated tile — it is a REAL tile for dir4.
/// - <b>dir8</b>: 47 slots, the standard blob. Slots 0–15 are the 16 CORNERLESS
///   masks keyed exactly like dir4 (slot = edge mask), so a dir4 template and a
///   dir8 template share their first 16 tiles. Slots 16–46 are the 31 corner
///   variants (a corner only counts when both of its adjacent edges are present),
///   enumerated in ascending (edge mask, corner nibble) order.
/// - <b>dual</b>: 16 slots via <see cref="MapGridMath.DualSlotIndex"/>:
///   (TL&lt;&lt;3)|(TR&lt;&lt;2)|(BL&lt;&lt;1)|BR on the 4 logical cells surrounding a
///   display tile. Slot 0 (all four cells empty) draws NOTHING for dual mode —
///   matching <c>TileMapRenderSystem.RenderDualGrid</c> — and resolves to no tile.
/// - <b>template region</b>: sheet region in SHEET TILE coordinates; slots fill
///   the region ROW-MAJOR (slot 0 = region top-left, slot 1 = one slot right,
///   wrapping at TemplateColumns). Sheet tile index =
///   (TemplateY + slot / TemplateColumns) * sheetColumns + TemplateX + slot % TemplateColumns.
/// - <b>overrides</b>: exact match on the CANONICAL neighbor mask (dir4: edge
///   mask; dir8: 8-bit mask AFTER the corner rule drops invalid corners; dual:
///   the 16-slot mask), evaluated before the template.
/// </summary>
public static class TileRulesetResolver
{
    // Canonical neighbor-mask bits. Edges mirror the dir4 slot bit order; corners
    // occupy the high nibble in reading order (NE, SE, SW, NW).
    public const int MaskNorth = 1 << 3;
    public const int MaskEast = 1 << 2;
    public const int MaskSouth = 1 << 1;
    public const int MaskWest = 1 << 0;
    public const int MaskNorthEast = 1 << 4;
    public const int MaskSouthEast = 1 << 5;
    public const int MaskSouthWest = 1 << 6;
    public const int MaskNorthWest = 1 << 7;

    public const int Dir4SlotCount = 16;

    /// <summary>47 = number of 8-neighbor masks that satisfy the standard blob corner rule.</summary>
    public const int Dir8SlotCount = 47;

    public const int DualSlotCount = MapGridMath.DualSlotCount;

    // Compact corner bits used while enumerating dir8 slots (low nibble of the
    // corner field before it is shifted into the mask's high nibble).
    private const int CornerNE = 1 << 0;
    private const int CornerSE = 1 << 1;
    private const int CornerSW = 1 << 2;
    private const int CornerNW = 1 << 3;

    private static readonly int[] Dir8SlotByMask = new int[256];
    private static readonly int[] Dir8MaskBySlot = new int[Dir8SlotCount];

    static TileRulesetResolver()
    {
        for (var i = 0; i < Dir8SlotByMask.Length; i++)
            Dir8SlotByMask[i] = -1;

        // Slots 0-15: the cornerless masks, keyed exactly like dir4 (slot = edge
        // mask). Slots 16-46: the corner-rule-valid corner variants, ascending by
        // (edge mask, corner nibble). A corner is allowed only when both adjacent
        // edges are present in the edge mask.
        var cornerVariantSlot = 0;
        for (var cardinal = 0; cardinal < 16; cardinal++)
        {
            Dir8SlotByMask[cardinal] = cardinal;
            Dir8MaskBySlot[cardinal] = cardinal;

            var allowed = 0;
            if ((cardinal & MaskNorth) != 0 && (cardinal & MaskEast) != 0) allowed |= CornerNE;
            if ((cardinal & MaskSouth) != 0 && (cardinal & MaskEast) != 0) allowed |= CornerSE;
            if ((cardinal & MaskSouth) != 0 && (cardinal & MaskWest) != 0) allowed |= CornerSW;
            if ((cardinal & MaskNorth) != 0 && (cardinal & MaskWest) != 0) allowed |= CornerNW;

            for (var corners = 1; corners < 16; corners++)
            {
                if ((corners & ~allowed) != 0)
                    continue;

                var mask = cardinal
                    | ((corners & CornerNE) != 0 ? MaskNorthEast : 0)
                    | ((corners & CornerSE) != 0 ? MaskSouthEast : 0)
                    | ((corners & CornerSW) != 0 ? MaskSouthWest : 0)
                    | ((corners & CornerNW) != 0 ? MaskNorthWest : 0);

                Dir8SlotByMask[mask] = Dir4SlotCount + cornerVariantSlot;
                Dir8MaskBySlot[Dir4SlotCount + cornerVariantSlot] = mask;
                cornerVariantSlot++;
            }
        }
    }

    /// <summary>Slot count a template region must cover for the given match mode.</summary>
    public static int ExpectedSlotCount(TileMatchMode mode) => mode switch
    {
        TileMatchMode.Dir8 => Dir8SlotCount,
        _ => Dir4SlotCount, // Dir4 and Dual both use 16 slots
    };

    /// <summary>Inverse of the dir8 slot table — primarily for tool preview (Phase 4b).</summary>
    public static bool TryDir8MaskForSlot(int slot, out int neighborMask)
    {
        neighborMask = 0;
        if (slot < 0 || slot >= Dir8SlotCount)
            return false;
        neighborMask = Dir8MaskBySlot[slot];
        return true;
    }

    /// <summary>
    /// Phase 4b random variants: deterministic weighted pick among the family's
    /// variants, seeded by the cell coordinates AND the resolved slot. Two
    /// properties fall out of that seed choice:
    /// - the same cell with an unchanged neighborhood resolves to the same
    ///   variant forever (undo/redo stable, no per-cell state anywhere);
    /// - a neighborhood change resolves to a different slot, which re-seeds the
    ///   pick — the variant shuffles exactly when the blob shape changes.
    /// Weights default to equal (a missing/empty list returns <paramref name="fallbackIndex"/>;
    /// non-positive weights are treated as 1).
    /// </summary>
    public static int PickVariant(TileRulesetFamily? family, int cellX, int cellY, int resolvedSlot, int fallbackIndex)
    {
        var variants = family?.Variants;
        if (variants == null || variants.Count == 0)
            return fallbackIndex;

        long total = 0;
        foreach (var variant in variants)
        {
            total += variant.Weight > 0 ? variant.Weight : 1;
        }

        if (total <= 0)
            return fallbackIndex;

        // FNV-1a 64-bit over the seed bytes; the modulo is taken on a masked
        // positive ulong so the pick stays deterministic across platforms.
        ulong hash = 14695981039346656037UL;
        foreach (var value in new[] { cellX, cellY, resolvedSlot })
        {
            for (var shift = 0; shift < sizeof(int) * 8; shift += 8)
            {
                hash ^= (ulong)((uint)value >> shift) & 0xFFUL;
                hash *= 1099511628211UL;
            }
        }

        var threshold = (long)(hash % (ulong)total);
        foreach (var variant in variants)
        {
            var weight = variant.Weight > 0 ? variant.Weight : 1;
            threshold -= weight;
            if (threshold < 0)
                return variant.SheetTileIndex;
        }

        return fallbackIndex;
    }

    /// <summary>
    /// Canonical neighbor mask used for override matching and slot resolution:
    /// dir4 → 4-bit edge mask; dir8 → 8-bit mask with corner-rule-invalid corners
    /// dropped; dual → the 16-slot (TL&lt;&lt;3)|(TR&lt;&lt;2)|(BL&lt;&lt;1)|BR mask.
    /// </summary>
    public static int CanonicalNeighborMask(TileMatchMode mode, TileNeighbors neighbors) => mode switch
    {
        TileMatchMode.Dir4 => neighbors.CardinalMask,
        TileMatchMode.Dir8 => CanonicalDir8Mask(neighbors),
        TileMatchMode.Dual => MapGridMath.DualSlotIndex(neighbors.North, neighbors.East, neighbors.South, neighbors.West),
        _ => 0,
    };

    /// <summary>Resolved template slot (0-based) for the given neighbor state.</summary>
    public static int ResolveSlot(TileMatchMode mode, TileNeighbors neighbors)
        => ResolveSlotFromMask(mode, CanonicalNeighborMask(mode, neighbors));

    /// <summary>
    /// Full resolution: overrides first (exact canonical mask match), then the
    /// blob template. Returns false when nothing should draw (null family,
    /// invalid template math, or — for dual — the all-empty slot 0 with no
    /// override).
    /// </summary>
    public static bool TryResolveSheetTileIndex(
        TileRulesetFamily? family,
        TileNeighbors neighbors,
        int sheetColumns,
        out int sheetTileIndex)
    {
        sheetTileIndex = -1;
        if (family == null)
            return false;

        var mask = CanonicalNeighborMask(family.MatchMode, neighbors);

        var overrides = family.Overrides;
        if (overrides != null)
        {
            for (var i = 0; i < overrides.Count; i++)
            {
                if (overrides[i].NeighborMask == mask)
                {
                    sheetTileIndex = overrides[i].SheetTileIndex;
                    return true;
                }
            }
        }

        var slot = ResolveSlotFromMask(family.MatchMode, mask);

        // Dual slot 0 (all four surrounding logical cells empty) draws nothing —
        // same convention as TileMapRenderSystem.RenderDualGrid. An explicit
        // override for mask 0 still wins (checked above).
        if (family.MatchMode == TileMatchMode.Dual && slot == 0)
            return false;

        return TrySlotToSheetTileIndex(family, slot, sheetColumns, out sheetTileIndex);
    }

    /// <summary>
    /// Template region math: maps a resolved slot to a sheet tile index. Slots
    /// fill the template region row-major: slot 0 is the region's top-left slot,
    /// +1 moves one slot right, wrapping at TemplateColumns.
    /// </summary>
    public static bool TrySlotToSheetTileIndex(
        TileRulesetFamily? family,
        int slot,
        int sheetColumns,
        out int sheetTileIndex)
    {
        sheetTileIndex = -1;
        if (family == null)
            return false;

        var columns = family.TemplateColumns;
        var rows = family.TemplateRows;
        if (columns <= 0 || rows <= 0 || sheetColumns <= 0)
            return false;
        if (slot < 0 || slot >= columns * rows)
            return false;

        var column = slot % columns;
        var row = slot / columns;
        sheetTileIndex = (family.TemplateY + row) * sheetColumns + family.TemplateX + column;
        return sheetTileIndex >= 0;
    }

    /// <summary>
    /// Samples the 8 neighbors of (x, y) from a grid of cell values. Out-of-bounds
    /// cells count as empty (value 0), matching <c>Map.GetGridValue</c>. A
    /// neighbor is present when its cell value is non-zero.
    /// </summary>
    public static TileNeighbors SampleNeighbors(int[,] grid, int x, int y)
        => SampleNeighbors((cx, cy) => GridValue(grid, cx, cy), x, y);

    /// <summary>
    /// Delegate-based sampling overload so callers can back the lookup with any
    /// grid-like store (e.g. Map.GetGridValue) without handing scene objects to
    /// the resolver.
    /// </summary>
    public static TileNeighbors SampleNeighbors(Func<int, int, int> gridValueAt, int x, int y)
    {
        bool Filled(int cx, int cy) => gridValueAt(cx, cy) != 0;
        return new TileNeighbors(
            North: Filled(x, y - 1),
            East: Filled(x + 1, y),
            South: Filled(x, y + 1),
            West: Filled(x - 1, y),
            NorthEast: Filled(x + 1, y - 1),
            SouthEast: Filled(x + 1, y + 1),
            SouthWest: Filled(x - 1, y + 1),
            NorthWest: Filled(x - 1, y - 1));
    }

    /// <summary>
    /// Samples the 4 logical cells a DualGrid display tile (displayX, displayY)
    /// resolves from. Out-of-bounds logical cells count as empty. The result
    /// carries the corners in reading order (N=TL, E=TR, S=BL, W=BR) — feed it
    /// straight into resolution with a <see cref="TileMatchMode.Dual"/> family.
    /// </summary>
    public static TileNeighbors SampleDualCorners(int[,] grid, int displayX, int displayY)
    {
        MapGridMath.DualCornerCells(displayX, displayY, out var topLeft, out var topRight, out var bottomLeft, out var bottomRight);
        return TileNeighbors.FromDualCorners(
            Filled(grid, topLeft.X, topLeft.Y),
            Filled(grid, topRight.X, topRight.Y),
            Filled(grid, bottomLeft.X, bottomLeft.Y),
            Filled(grid, bottomRight.X, bottomRight.Y));
    }

    private static int ResolveSlotFromMask(TileMatchMode mode, int canonicalMask) => mode switch
    {
        TileMatchMode.Dir4 => canonicalMask,                                  // mask IS the slot (0..15)
        TileMatchMode.Dir8 => Dir8SlotByMask[canonicalMask & 0xFF],           // canonical mask always satisfies the corner rule
        TileMatchMode.Dual => canonicalMask,                                  // dual mask IS the slot (0..15)
        _ => 0,
    };

    private static int CanonicalDir8Mask(TileNeighbors n)
    {
        var cardinal = n.CardinalMask;
        var mask = cardinal;
        if (n.NorthEast && (cardinal & MaskNorth) != 0 && (cardinal & MaskEast) != 0) mask |= MaskNorthEast;
        if (n.SouthEast && (cardinal & MaskSouth) != 0 && (cardinal & MaskEast) != 0) mask |= MaskSouthEast;
        if (n.SouthWest && (cardinal & MaskSouth) != 0 && (cardinal & MaskWest) != 0) mask |= MaskSouthWest;
        if (n.NorthWest && (cardinal & MaskNorth) != 0 && (cardinal & MaskWest) != 0) mask |= MaskNorthWest;
        return mask;
    }

    private static int GridValue(int[,] grid, int x, int y)
    {
        if (grid != null && x >= 0 && x < grid.GetLength(0) && y >= 0 && y < grid.GetLength(1))
            return grid[x, y];
        return 0;
    }

    private static bool Filled(int[,] grid, int x, int y) => GridValue(grid, x, y) != 0;
}
