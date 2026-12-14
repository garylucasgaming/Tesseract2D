using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using System;

namespace Engine.Core.Gameplay;

/// <summary>
/// Sheet-tile resolution shared by the per-cell render paths and the Phase 6a
/// chunk bakes. Everything here is pure over the map grid, its ruleset and the
/// animation clock — no GPU types, so bakes and live draws always agree.
///
/// Two resolution tiers:
/// - <see cref="TryResolveBaseTile"/> / <see cref="TryResolveBaseDualTile"/>
///   return the BASE sheet tile index BEFORE the animation-clock remap, plus
///   <see cref="IsAnimatedTile"/> to detect tiles whose display changes every
///   frame (chunk bakes must exclude those cells; see the render system).
/// - <see cref="TryResolveDisplayTile"/> / <see cref="TryResolveDualDisplayTile"/>
///   are the per-frame APIs the per-cell paths use: identical resolution with
///   the animation remap already applied to the source rect.
/// </summary>
public static class TileDisplayResolver
{
    /// <summary>
    /// Per-cell resolution with the animation remap applied (the per-cell
    /// render paths). False when nothing should draw. Phase 5: the resolved
    /// base sheet tile is remapped through the ruleset's animations for the
    /// global clock time — only the source rect changes per frame.
    /// </summary>
    public static bool TryResolveDisplayTile(
        Map map,
        TileRuleset? ruleset,
        int gridVal,
        int x,
        int y,
        int tileSize,
        int textureColumns,
        float animationTime,
        out Rectangle sourceRect,
        // Texture bounds for source-rect clamping (0 = unclamped, legacy).
        int textureWidth = 0,
        int textureHeight = 0,
        // Optional spritesheet binding: cell-pitch slicing instead of uniform
        // TileSize squares. Default = legacy uniform behavior.
        TileSheetMetrics sheet = default)
    {
        sourceRect = default;
        if (!TryResolveBaseTile(map, ruleset, gridVal, x, y, textureColumns, out var baseTile))
            return false;

        sourceRect = SourceRect(
            AnimatedIndex(ruleset, baseTile, animationTime),
            tileSize,
            textureColumns,
            textureWidth,
            textureHeight,
            sheet);
        return true;
    }

    /// <summary>
    /// Base (pre-animation) resolution for one square/isometric cell: the
    /// ruleset family governing the cell's custom int resolves the sheet tile
    /// (overrides → template slot → variants); a TileProperties fallback covers
    /// non-family cells and families whose template math fails. False when
    /// nothing should draw.
    /// </summary>
    public static bool TryResolveBaseTile(
        Map map,
        TileRuleset? ruleset,
        int gridVal,
        int x,
        int y,
        int textureColumns,
        out int baseTileIndex)
    {
        var family = ruleset?.FindFamily(gridVal);
        if (family != null)
        {
            var neighbors = TileRulesetResolver.SampleNeighbors(map.GetGridValue, x, y);
            var slot = TileRulesetResolver.ResolveSlot(family.MatchMode, neighbors);
            if (TileRulesetResolver.TryResolveSheetTileIndex(family, neighbors, textureColumns, out var sheetTileIndex))
            {
                baseTileIndex = TileRulesetResolver.PickVariant(family, x, y, slot, sheetTileIndex);
                return true;
            }
        }

        // Legacy fallback: the TileProperties mapping stands as resolved.
        // Identity fallback: a map with NO TileProperties mapping at all
        // (painted straight from a sheet palette without custom ints) treats
        // the grid value as the sheet tile index. Non-empty mappings stay
        // authoritative — a value missing from them still draws nothing (the
        // mapping defines the custom-int vocabulary). Grid value 0 is the
        // empty-cell convention and must stay skipped.
        if (map.TileProperties == null || map.TileProperties.Count == 0)
        {
            if (gridVal <= 0)
            {
                baseTileIndex = -1;
                return false;
            }

            baseTileIndex = gridVal;
            return true;
        }

        return TryResolveSheetTileIndexFor(map, gridVal, out baseTileIndex);
    }

    /// <summary>
    /// Per-frame resolution for one DualGrid display tile (the per-cell dual
    /// path): base resolution plus the animation remap. False (→ the caller's
    /// legacy slot path) when no ruleset/governing dual family, or family
    /// resolution fails — which also covers the nothing-draws slot-0 case.
    /// </summary>
    public static bool TryResolveDualDisplayTile(
        Map map,
        TileRuleset? ruleset,
        MapCell topLeft,
        MapCell topRight,
        MapCell bottomLeft,
        MapCell bottomRight,
        int displayX,
        int displayY,
        int tileSize,
        int textureColumns,
        float animationTime,
        out Rectangle sourceRect,
        // Texture bounds for source-rect clamping (0 = unclamped, legacy).
        int textureWidth = 0,
        int textureHeight = 0,
        // Optional spritesheet binding: cell-pitch slicing instead of uniform
        // TileSize squares. Default = legacy uniform behavior.
        TileSheetMetrics sheet = default)
    {
        sourceRect = default;
        if (!TryResolveBaseDualTile(map, ruleset, topLeft, topRight, bottomLeft, bottomRight, displayX, displayY, textureColumns, out var baseTile))
            return false;

        sourceRect = SourceRect(
            AnimatedIndex(ruleset, baseTile, animationTime),
            tileSize,
            textureColumns,
            textureWidth,
            textureHeight,
            sheet);
        return true;
    }

    /// <summary>
    /// Base (pre-animation) resolution for one DualGrid display tile: the first
    /// filled logical corner governed by a dual-mode family resolves the tile
    /// (overrides → template slot → variants). False when no ruleset, no
    /// governing family, or family resolution fails (→ legacy slot mapping).
    /// </summary>
    public static bool TryResolveBaseDualTile(
        Map map,
        TileRuleset? ruleset,
        MapCell topLeft,
        MapCell topRight,
        MapCell bottomLeft,
        MapCell bottomRight,
        int displayX,
        int displayY,
        int textureColumns,
        out int baseTileIndex)
    {
        baseTileIndex = -1;
        if (ruleset == null)
            return false;

        TileRulesetFamily? family = null;
        foreach (var corner in new[] { topLeft, topRight, bottomLeft, bottomRight })
        {
            var cornerValue = map.GetGridValue(corner.X, corner.Y);
            if (cornerValue == 0)
                continue;

            var candidate = ruleset.FindFamily(cornerValue);
            if (candidate is { MatchMode: TileMatchMode.Dual })
            {
                family = candidate;
                break;
            }
        }

        if (family == null)
            return false;

        var neighbors = TileRulesetResolver.SampleDualCorners(map.Grid, displayX, displayY);
        var slot = TileRulesetResolver.ResolveSlot(TileMatchMode.Dual, neighbors);
        if (!TileRulesetResolver.TryResolveSheetTileIndex(family, neighbors, textureColumns, out var sheetTileIndex))
            return false;

        baseTileIndex = TileRulesetResolver.PickVariant(family, displayX, displayY, slot, sheetTileIndex);
        return true;
    }

    /// <summary>True when the ruleset animates this base sheet tile (its display rect changes with the global clock).</summary>
    public static bool IsAnimatedTile(TileRuleset? ruleset, int baseTileIndex)
        => ruleset?.FindAnimation(baseTileIndex) != null;

    /// <summary>The sheet tile index a base tile displays at the global clock time (pass-through when unanimated).</summary>
    public static int AnimatedIndex(TileRuleset? ruleset, int baseTileIndex, float animationTime)
        => TileAnimationClock.DisplayTileIndex(ruleset, baseTileIndex, animationTime);

    /// <summary>
    /// Source rect of a sheet tile index (columns derived from the sheet width
    /// at the caller). Unclamped — legacy API for callers without the texture
    /// bounds; prefer the clamping overload.
    /// </summary>
    public static Rectangle SourceRect(int tileIndex, int tileSize, int textureColumns)
        => SourceRect(tileIndex, tileSize, textureColumns, 0, 0);

    /// <summary>
    /// Source rect of a sheet tile index, clamped to the actual texture bounds
    /// when they are supplied. Tilesets whose dimensions are not a multiple of
    /// <paramref name="tileSize"/> (or sheet indexes past the last full tile)
    /// otherwise produce rects extending past the texture edge — sampling
    /// beyond the texture is a latent native crash, so the rect is clipped to
    /// the overlapping region (a fully out-of-bounds index yields an empty
    /// rect and draws nothing). Pass 0 width/height to skip clamping.
    /// </summary>
    public static Rectangle SourceRect(int tileIndex, int tileSize, int textureColumns, int textureWidth, int textureHeight)
    {
        var tileX = (tileIndex % textureColumns) * tileSize;
        var tileY = (tileIndex / textureColumns) * tileSize;
        var rect = new Rectangle(tileX, tileY, tileSize, tileSize);
        if (textureWidth > 0 && textureHeight > 0)
        {
            rect = Rectangle.Intersect(rect, new Rectangle(0, 0, textureWidth, textureHeight));
        }

        return rect;
    }

    /// <summary>
    /// Source rect of a sheet tile index through an optional spritesheet
    /// binding. Without cell metrics this is exactly the clamping overload
    /// above (legacy uniform slicing). With a bound sheet, the rect derives
    /// from the sheet's computed cell grid (cellWidth/cellHeight/spacing/
    /// margin over the texture, the same math as Spritesheet.ComputeGrid) and
    /// is clamped to the texture bounds like the uniform overload — a tile
    /// index past the sheet's last cell yields an empty rect and draws
    /// nothing.
    /// </summary>
    public static Rectangle SourceRect(
        int tileIndex,
        int tileSize,
        int textureColumns,
        int textureWidth,
        int textureHeight,
        TileSheetMetrics sheet)
    {
        if (!sheet.IsSpritesheet)
            return SourceRect(tileIndex, tileSize, textureColumns, textureWidth, textureHeight);

        if (textureWidth <= 0 || textureHeight <= 0)
            return SourceRect(tileIndex, tileSize, textureColumns, textureWidth, textureHeight);

        var (columns, rows) = Spritesheet.ComputeGrid(
            sheet.CellWidth,
            sheet.CellHeight,
            sheet.Spacing,
            sheet.Margin,
            textureWidth,
            textureHeight);
        if (columns <= 0 || rows <= 0)
            return Rectangle.Empty;

        var index = Math.Max(0, tileIndex);
        var rect = new Rectangle(
            Math.Max(0, sheet.Margin) + (index % columns) * (sheet.CellWidth + Math.Max(0, sheet.Spacing)),
            Math.Max(0, sheet.Margin) + (index / columns) * (sheet.CellHeight + Math.Max(0, sheet.Spacing)),
            sheet.CellWidth,
            sheet.CellHeight);
        return Rectangle.Intersect(rect, new Rectangle(0, 0, textureWidth, textureHeight));
    }

    /// <summary>
    /// Resolves a logical cell's custom int to a sheet tile index through
    /// TileProperties (Key = sheet index, Value = custom int); false when no
    /// mapping exists (cell draws nothing).
    /// </summary>
    private static bool TryResolveSheetTileIndexFor(Map map, int gridVal, out int tileIndex)
    {
        tileIndex = -1;
        if (map.TileProperties != null)
        {
            foreach (var kvp in map.TileProperties)
            {
                if (kvp.Value == gridVal)
                {
                    tileIndex = kvp.Key;
                    break;
                }
            }
        }

        return tileIndex >= 0;
    }
}
