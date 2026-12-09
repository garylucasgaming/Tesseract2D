namespace Engine.Core.Gameplay;

/// <summary>
/// Smart-tiling match model of a ruleset family.
/// </summary>
public enum TileMatchMode
{
    /// <summary>16-combination blob resolved from the 4 edge neighbors (N/E/S/W).</summary>
    Dir4,

    /// <summary>
    /// 47-slot standard blob resolved from the 8 neighbors. A corner only counts
    /// when both of its adjacent edges are present (standard blob corner rule).
    /// </summary>
    Dir8,

    /// <summary>
    /// DualGrid display tile resolved from the 4 surrounding logical cells via
    /// the 16-slot dual layout convention (see <see cref="MapGridMath.DualSlotIndex"/>).
    /// </summary>
    Dual,
}

/// <summary>
/// Neighbor state around a target cell — plain data sampled from a grid of cell
/// values (a neighbor is present when its cell value is non-zero). Pure data:
/// no map, scene, or editor types.
///
/// For <see cref="TileMatchMode.Dual"/> the four edge fields carry the dual
/// corner cells in READING ORDER: North = top-left, East = top-right,
/// South = bottom-left, West = bottom-right (see <see cref="FromDualCorners"/>).
/// </summary>
public readonly record struct TileNeighbors(
    bool North = false,
    bool East = false,
    bool South = false,
    bool West = false,
    bool NorthEast = false,
    bool SouthEast = false,
    bool SouthWest = false,
    bool NorthWest = false)
{
    /// <summary>
    /// DualGrid adapter: the 4 logical cells a display tile resolves from, in
    /// reading order TL, TR, BL, BR (the bit order of
    /// <see cref="MapGridMath.DualSlotIndex"/>).
    /// </summary>
    public static TileNeighbors FromDualCorners(bool topLeft, bool topRight, bool bottomLeft, bool bottomRight)
        => new TileNeighbors(topLeft, topRight, bottomLeft, bottomRight);

    /// <summary>4-bit edge mask: N=8, E=4, S=2, W=1 (identical to the dir4 slot index).</summary>
    public int CardinalMask => (North ? 8 : 0) | (East ? 4 : 0) | (South ? 2 : 0) | (West ? 1 : 0);

    /// <summary>
    /// Full 8-bit mask: edges in the low nibble (N=8, E=4, S=2, W=1), corners in
    /// the high nibble (NE=16, SE=32, SW=64, NW=128). This is the RAW sample —
    /// corners may violate the dir8 corner rule; the resolver canonicalizes
    /// before matching overrides or slots.
    /// </summary>
    public int Mask => CardinalMask
        | (NorthEast ? 1 << 4 : 0)
        | (SouthEast ? 1 << 5 : 0)
        | (SouthWest ? 1 << 6 : 0)
        | (NorthWest ? 1 << 7 : 0);
}

/// <summary>
/// Manual override entry: an exact canonical neighbor mask mapped to a sheet
/// tile index. Overrides are evaluated BEFORE the blob template, so a matching
/// mask wins over whatever slot the template would resolve.
/// </summary>
public readonly record struct TileRuleOverride(int NeighborMask, int SheetTileIndex);

/// <summary>
/// One weighted random variant of a family's resolved tile (Phase 4b). When a
/// family lists variants, the display tile resolved from the blob template is
/// REPLACED by a deterministic weighted pick among them (see
/// <see cref="TileRulesetResolver.PickVariant"/>). SheetTileIndex is a plain
/// tilesheet index; Weight defaults to 1 (equal weights), non-positive weights
/// are treated as 1.
/// </summary>
public readonly record struct TileVariant(int SheetTileIndex, int Weight = 1);

/// <summary>
/// One tile animation (Phase 5), mirroring the shape of
/// <c>Engine/ECS/Components/AnimationComponent.cs</c> (Frames/Fps/Loop) but
/// tile-scoped: it animates ONE sheet tile index, so the frame sequence is a
/// list of SHEET TILE indices (not slice indices of a bound sprite sheet).
/// Animations are keyed by sheet tile index — not by family — because any
/// resolution path (blob slot, override, random variant, plain TileProperties
/// fallback) can land on an animated tile; a top-level list on
/// <see cref="TileRuleset"/> is the placement that survives all of them.
/// </summary>
public sealed class TileAnimation
{
    /// <summary>The sheet tile index this animation animates (the key in TileRuleset.Animations).</summary>
    public int SheetTileIndex { get; set; }

    /// <summary>Sheet tile indices played in order; each is one frame of the animation.</summary>
    public List<int> Frames { get; set; } = new();

    /// <summary>Frames per second at speed 1; 0 or less freezes the animation on its first frame.</summary>
    public float Fps { get; set; } = 8f;

    /// <summary>Wraps to the first frame at the end; otherwise stops on the last frame.</summary>
    public bool Loop { get; set; } = true;
}

/// <summary>
/// One smart-tiling family. Cells whose grid value equals <see cref="CustomValue"/>
/// — the TileProperties custom value convention (TileProperties maps sheet tile
/// index → custom int; the grid stores custom ints) — resolve their sheet tile
/// through this family's template and overrides.
/// </summary>
public sealed class TileRulesetFamily
{
    public string Name { get; set; } = string.Empty;

    /// <summary>TileProperties custom value identifying the cells of this family.</summary>
    public int CustomValue { get; set; }

    public TileMatchMode MatchMode { get; set; } = TileMatchMode.Dir4;

    // Template region on the tilesheet, in SHEET TILE coordinates:
    // X/Y = top-left slot of the region, Columns/Rows = region extent in slots.
    // Slots fill the region row-major (see TileRulesetResolver.TrySlotToSheetTileIndex).
    // Dir4/Dual need 16 slots, Dir8 needs 47 (a 6x8 or 8x6 region works; unused
    // trailing slots are never addressed).
    public int TemplateX { get; set; }
    public int TemplateY { get; set; }
    public int TemplateColumns { get; set; } = 4;
    public int TemplateRows { get; set; } = 4;

    /// <summary>Manual overrides evaluated before the template (exact mask match).</summary>
    public List<TileRuleOverride> Overrides { get; } = new();

    /// <summary>
    /// Weighted random variants of the resolved tile (Phase 4b). Empty list = no
    /// variants — the template resolution stands. When non-empty the resolver
    /// replaces the resolved sheet tile with a deterministic weighted pick
    /// seeded by the cell coordinates and the resolved slot, so undo/redo and
    /// re-resolution stay stable per cell until the neighborhood changes.
    /// </summary>
    public List<TileVariant> Variants { get; } = new();
}

/// <summary>
/// Smart-tiling ruleset asset (the in-memory form of a <c>.tilerules.yaml</c>
/// file loaded via <c>TileRulesetSerializer</c>). Families are keyed by the
/// TileProperties custom value of the cells they govern.
/// </summary>
public sealed class TileRuleset
{
    public string RulesetName { get; set; } = string.Empty;

    public List<TileRulesetFamily> Families { get; } = new();

    /// <summary>
    /// Phase 5: tile animations keyed by sheet tile index (top-level list, NOT
    /// per family — see <see cref="TileAnimation"/>). The first entry for a
    /// sheet tile index wins; later duplicates are ignored by lookup.
    /// </summary>
    public List<TileAnimation> Animations { get; } = new();

    /// <summary>First family governing the given custom value, or null.</summary>
    public TileRulesetFamily? FindFamily(int customValue)
    {
        foreach (var family in Families)
        {
            if (family != null && family.CustomValue == customValue)
                return family;
        }

        return null;
    }

    /// <summary>The animation registered for the given sheet tile index, or null.</summary>
    public TileAnimation? FindAnimation(int sheetTileIndex)
    {
        foreach (var animation in Animations)
        {
            if (animation != null && animation.SheetTileIndex == sheetTileIndex && animation.Frames.Count > 0)
                return animation;
        }

        return null;
    }
}
