using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Microsoft.Xna.Framework;
using System.Collections.Generic;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 6a chunked render caching — the display-resolution seam the chunk
/// bakes share with the per-cell paths: base (pre-animation) tile resolution,
/// animated-cell detection (cells excluded from bakes), and the invariant that
/// per-cell source rects equal base resolution plus the animation remap.
/// </summary>
public class TileDisplayResolverTests
{
    private const int TextureColumns = 8;

    private static TileAnimation Animation(int baseTile, params int[] frames) => new()
    {
        SheetTileIndex = baseTile,
        Frames = new List<int>(frames),
        Fps = 4f,
        Loop = true,
    };

    [Fact]
    public void AnimatedDetectionFollowsTheRuleset()
    {
        var ruleset = new TileRuleset();
        ruleset.Animations.Add(Animation(baseTile: 3, 3, 4, 5));

        Assert.True(TileDisplayResolver.IsAnimatedTile(ruleset, 3));
        Assert.False(TileDisplayResolver.IsAnimatedTile(ruleset, 4)); // frame ≠ animated base
        Assert.False(TileDisplayResolver.IsAnimatedTile(null, 3));
    }

    [Fact]
    public void BaseResolutionFallsBackToTilePropertiesWithoutRuleset()
    {
        var map = new Map(4, 4);
        map.TileProperties[3] = 7; // sheet tile 3 ↔ custom int 7
        map.SetGridValue(1, 1, 7);

        Assert.True(TileDisplayResolver.TryResolveBaseTile(map, null, map.GetGridValue(1, 1), 1, 1, TextureColumns, out var baseTile));
        Assert.Equal(3, baseTile);

        // A cell whose custom int has no mapping draws nothing.
        map.SetGridValue(2, 2, 9);
        Assert.False(TileDisplayResolver.TryResolveBaseTile(map, null, 9, 2, 2, TextureColumns, out _));
    }

    [Fact]
    public void BaseResolutionUsesIdentityWhenTilePropertiesIsEmpty()
    {
        var map = new Map(4, 4); // no ruleset, no TileProperties entries

        // The grid value IS the sheet tile index.
        Assert.True(TileDisplayResolver.TryResolveBaseTile(map, null, 5, 1, 1, TextureColumns, out var baseTile));
        Assert.Equal(5, baseTile);
        Assert.True(TileDisplayResolver.TryResolveBaseTile(map, null, 157, 2, 2, TextureColumns, out baseTile));
        Assert.Equal(157, baseTile);

        // Empty-cell convention: grid value 0 (and negatives) draw nothing —
        // otherwise every empty cell would paint sheet tile 0.
        Assert.False(TileDisplayResolver.TryResolveBaseTile(map, null, 0, 0, 0, TextureColumns, out _));
        Assert.False(TileDisplayResolver.TryResolveBaseTile(map, null, -1, 0, 0, TextureColumns, out _));
    }

    [Fact]
    public void BaseResolutionSkipsIdentityWhenTilePropertiesIsNonEmpty()
    {
        var map = new Map(4, 4);
        map.TileProperties[3] = 7; // non-empty mapping is authoritative

        // A value absent from the mapping draws nothing (no identity fallback).
        Assert.False(TileDisplayResolver.TryResolveBaseTile(map, null, 5, 1, 1, TextureColumns, out _));
    }

    [Fact]
    public void FamilyResolutionIsPreAnimation()
    {
        var map = new Map(4, 4);
        map.TileProperties[1] = 1; // sheet tile 1 ↔ custom int 1 (the family key)
        map.SetGridValue(1, 1, 1);

        var ruleset = new TileRuleset();
        ruleset.Families.Add(new TileRulesetFamily
        {
            Name = "blob",
            CustomValue = 1,
            MatchMode = TileMatchMode.Dir4,
            TemplateX = 1, // isolated cell → slot 0 → sheet tile 1 (8-column sheet)
            TemplateY = 0,
            TemplateColumns = 4,
            TemplateRows = 4,
        });
        // Animate the family's resolved base tile so the distinction matters.
        ruleset.Animations.Add(Animation(baseTile: 1, 1, 2));

        Assert.True(TileDisplayResolver.TryResolveBaseTile(map, ruleset, 1, 1, 1, TextureColumns, out var baseTile));
        Assert.Equal(1, baseTile);
        Assert.True(TileDisplayResolver.IsAnimatedTile(ruleset, baseTile));

        // The per-cell rect is base resolution + the animation remap.
        var at = 0.25f; // 4 fps → frame 1
        var animatedIndex = TileDisplayResolver.AnimatedIndex(ruleset, baseTile, at);
        TileDisplayResolver.TryResolveDisplayTile(map, ruleset, 1, 1, 1, 32, TextureColumns, at, out var perCellRect);
        Assert.Equal(TileDisplayResolver.SourceRect(animatedIndex, 32, TextureColumns), perCellRect);
    }

    [Fact]
    public void LegacyFallbackAnimatesLikeAnyBaseTile()
    {
        var map = new Map(4, 4);
        map.TileProperties[3] = 7;
        map.SetGridValue(1, 1, 7);

        var ruleset = new TileRuleset();
        ruleset.Animations.Add(Animation(baseTile: 3, 3, 6)); // no family — legacy fallback path

        Assert.True(TileDisplayResolver.TryResolveBaseTile(map, ruleset, 7, 1, 1, TextureColumns, out var baseTile));
        Assert.Equal(3, baseTile);
        Assert.True(TileDisplayResolver.IsAnimatedTile(ruleset, baseTile));

        var at = 0.25f;
        TileDisplayResolver.TryResolveDisplayTile(map, ruleset, 7, 1, 1, 32, TextureColumns, at, out var perCellRect);
        Assert.Equal(TileDisplayResolver.SourceRect(6, 32, TextureColumns), perCellRect);
    }

    [Fact]
    public void DualLegacySlotDetectsAnimatedSlots()
    {
        var map = new Map(2, 2);
        map.SetGridValue(0, 0, 1); // display tile (0,0)'s only filled corner is BR → slot 1

        var ruleset = new TileRuleset();
        ruleset.Animations.Add(Animation(baseTile: 1, 1, 2));

        MapGridMath.DualCornerCells(0, 0, out var tl, out var tr, out var bl, out var br);
        Assert.False(TileDisplayResolver.TryResolveBaseDualTile(map, ruleset, tl, tr, bl, br, 0, 0, TextureColumns, out _)); // no dual family → legacy
        Assert.True(TileDisplayResolver.IsAnimatedTile(ruleset, 1));
        Assert.False(TileDisplayResolver.IsAnimatedTile(ruleset, 0)); // slot 0 never draws
    }

    [Fact]
    public void SourceRectWithSpritesheetMetricsSlicesByCellPitch()
    {
        // Guttered atlas: 2×2 cells with 1px spacing (18px art + 1px gutters
        // is the real-world case) over a texture with known bounds.
        var sheet = new TileSheetMetrics(CellWidth: 2, CellHeight: 2, Spacing: 1, Margin: 0);

        // Tile 1 sits one pitch right: x = 0 + 1 * (2+1) = 3, y = 0.
        Assert.Equal(new Rectangle(3, 0, 2, 2), TileDisplayResolver.SourceRect(1, 32, 8, 12, 5, sheet));
        // Tile 2 wraps to the second row: columns = (12 + 1) / 3 = 4 → row 1, y = 3.
        Assert.Equal(new Rectangle(0, 3, 2, 2), TileDisplayResolver.SourceRect(4, 32, 8, 12, 5, sheet));
        // A margin offsets the whole grid.
        var margined = new TileSheetMetrics(CellWidth: 2, CellHeight: 2, Spacing: 0, Margin: 1);
        Assert.Equal(new Rectangle(1, 1, 2, 2), TileDisplayResolver.SourceRect(0, 32, 8, 12, 5, margined));
        // An index past the last cell clamps to an empty rect (draws nothing).
        Assert.Equal(Rectangle.Empty, TileDisplayResolver.SourceRect(9, 32, 8, 12, 5, sheet));
        // Unbound metrics keep the legacy uniform slicing.
        Assert.Equal(
            TileDisplayResolver.SourceRect(1, 32, 8, 12, 5),
            TileDisplayResolver.SourceRect(1, 32, 8, 12, 5, TileSheetMetrics.None));
    }
}
