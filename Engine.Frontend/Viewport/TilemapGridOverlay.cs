using Engine.Core.Gameplay;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Drawing primitives the tilemap overlay needs, implemented by the viewport
/// renderer's adapter (shared SpriteBatch and pixel texture, inside the active
/// camera batch — no batch restructuring).
/// </summary>
public interface ITilemapOverlayDrawTarget
{
    void FillRect(Rectangle rectangle, Color color);

    /// <summary>Draws one ~2px segment at any angle (isometric lattices are diagonal).</summary>
    void DrawLine(Vector2 start, Vector2 end, Color color);

    void DrawSprite(Texture2D texture, Rectangle destination, Rectangle source, Color color);

    /// <summary>Theme token lookup with a sane fallback.</summary>
    Color ThemeColor(string token);

    /// <summary>Loads (and caches) the map's tilesheet for ghost sprites; null when unavailable.</summary>
    Texture2D? LoadTilesetTexture(string? tileSetPath);
}

/// <summary>
/// Phase 3a tilemap viewport gizmo: grid lattices for every visible map
/// (edit target strong, others faint, edit-target bounds outlined), the
/// hovered-cell brush with the selected-tile ghost, the dual-grid resulting
/// display-tile ghost, erase indication, per-map origin badges and the
/// painted-cell flash. All geometry comes from <see cref="TilemapOverlayModel"/>
/// over <see cref="MapGridMath"/>; all data arrives via the
/// <see cref="TilemapOverlayFrame"/> snapshot, never from scene objects.
/// </summary>
public sealed class TilemapGridOverlay
{
    public void Draw(
        TilemapOverlayFrame frame,
        ITilemapOverlayDrawTarget target,
        float visibleMinX,
        float visibleMinY,
        float visibleMaxX,
        float visibleMaxY)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(target);
        if (!frame.PaintMode || frame.Columns <= 0 || frame.Rows <= 0 || frame.TileSize <= 0)
            return;

        var editOrigin = new Vector2((float)frame.OriginX, (float)frame.OriginY);

        // Other visible maps: faint lattice + origin badge (no hover/ghost there).
        foreach (var map in frame.Maps)
        {
            if (map.Active || !map.Visible || map.Columns <= 0 || map.Rows <= 0 || map.TileSize <= 0)
                continue;

            var origin = new Vector2(map.OriginX, map.OriginY);
            DrawLattice(
                target,
                map.GridType,
                map.Columns,
                map.Rows,
                map.TileSize,
                origin,
                dualMarkers: false,
                visibleMinX, visibleMinY, visibleMaxX, visibleMaxY,
                TilemapOverlayModel.WithAlpha(target.ThemeColor("violet"), 0.35f));
            DrawOriginBadge(target, origin);
        }

        // Edit target: strong lattice (+ dual logical-corner markers) and the
        // outlined map bounds.
        DrawLattice(
            target,
            frame.GridType,
            frame.Columns,
            frame.Rows,
            frame.TileSize,
            editOrigin,
            dualMarkers: true,
            visibleMinX, visibleMinY, visibleMaxX, visibleMaxY,
            TilemapOverlayModel.WithAlpha(target.ThemeColor("accent"), 0.55f));
        DrawBoundsOutline(target, frame, editOrigin);

        // Phase 3b painting UX: shape-tool previews. All cells are logical
        // grid coordinates.
        if (frame.PreviewRect is { } preview)
        {
            // Shape-tool drag preview (rect fill / line drag): bright cyan
            // outline over a low-alpha fill so it reads on top of the
            // edit-target lattice (which uses the accent).
            DrawRegion(
                target,
                frame.GridType,
                preview,
                editOrigin,
                frame.TileSize,
                TilemapOverlayModel.WithAlpha(target.ThemeColor("cyan"), 0.14f));
            DrawRegionOutline(
                target,
                frame.GridType,
                preview,
                editOrigin,
                frame.TileSize,
                TilemapOverlayModel.WithAlpha(target.ThemeColor("cyan"), 0.95f));
        }

        if (frame.PreviewCells is { Count: > 0 } previewCells)
        {
            var previewFill = TilemapOverlayModel.WithAlpha(target.ThemeColor("cyan"), 0.3f);
            foreach (var cell in previewCells)
            {
                if (cell.X >= 0 && cell.X < frame.Columns && cell.Y >= 0 && cell.Y < frame.Rows)
                {
                    target.FillRect(
                        LogicalCellRect(editOrigin, frame.GridType, cell.X, cell.Y, frame.TileSize),
                        previewFill);
                }
            }
        }

        if (frame.FlashCell is { } flashCell)
            DrawFlash(target, frame, flashCell, editOrigin);

        if (frame.HasHover)
            DrawHoverAndGhost(target, frame, editOrigin);
    }

    private static void DrawLattice(
        ITilemapOverlayDrawTarget target,
        MapGridType gridType,
        int columns,
        int rows,
        int tileSize,
        Vector2 origin,
        bool dualMarkers,
        float visibleMinX, float visibleMinY, float visibleMaxX, float visibleMaxY,
        Color color)
    {
        var tile = (float)tileSize;

        // Cheap reject: the map's painted area (plus projection overhang) must
        // overlap the visible rect at all.
        var (boundsMin, boundsMax) = TilemapOverlayModel.MapWorldBounds(gridType, columns, rows, tile, tile);
        if (boundsMax.X + origin.X < visibleMinX || boundsMin.X + origin.X > visibleMaxX ||
            boundsMax.Y + origin.Y < visibleMinY || boundsMin.Y + origin.Y > visibleMaxY)
        {
            return;
        }

        var relMinX = visibleMinX - origin.X;
        var relMinY = visibleMinY - origin.Y;
        var relMaxX = visibleMaxX - origin.X;
        var relMaxY = visibleMaxY - origin.Y;

        foreach (var line in TilemapOverlayModel.CollectGridLines(
                     gridType, columns, rows, tile, tile, relMinX, relMinY, relMaxX, relMaxY))
        {
            target.DrawLine(origin + line.Start, origin + line.End, color);
        }

        if (dualMarkers && gridType == MapGridType.DualGrid)
        {
            var markerColor = TilemapOverlayModel.WithAlpha(target.ThemeColor("cyan"), 0.8f);
            foreach (var corner in TilemapOverlayModel.CollectDualCornerMarkers(
                         columns, rows, tile, tile, relMinX, relMinY, relMaxX, relMaxY))
            {
                target.FillRect(
                    new Rectangle(
                        (int)MathF.Round(origin.X + corner.X) - 1,
                        (int)MathF.Round(origin.Y + corner.Y) - 1,
                        3,
                        3),
                    markerColor);
            }
        }
    }

    private static void DrawBoundsOutline(ITilemapOverlayDrawTarget target, TilemapOverlayFrame frame, Vector2 origin)
    {
        var (min, max) = TilemapOverlayModel.MapWorldBounds(
            frame.GridType, frame.Columns, frame.Rows, frame.TileSize, frame.TileSize);
        var color = target.ThemeColor("borderActive");
        var topLeft = origin + min;
        var bottomRight = origin + max;
        DrawRectOutline(target, topLeft, bottomRight, color);
    }

    /// <summary>World-space pixel rect of one logical cell (isometric: the bounding box).</summary>
    private static Rectangle LogicalCellRect(Vector2 origin, MapGridType gridType, int x, int y, int tileSize)
    {
        var topLeft = origin + LogicalCellTopLeft(gridType, x, y, tileSize);
        return new Rectangle(
            (int)MathF.Round(topLeft.X),
            (int)MathF.Round(topLeft.Y),
            Math.Max(1, tileSize),
            Math.Max(1, tileSize));
    }

    private static void DrawRegion(
        ITilemapOverlayDrawTarget target,
        MapGridType gridType,
        MapCellRect region,
        Vector2 origin,
        int tileSize,
        Color color)
    {
        if (region.Width <= 0 || region.Height <= 0)
            return;

        var topLeft = origin + LogicalCellTopLeft(gridType, region.X, region.Y, (float)tileSize);
        target.FillRect(
            new Rectangle(
                (int)MathF.Round(topLeft.X),
                (int)MathF.Round(topLeft.Y),
                Math.Max(1, region.Width * Math.Max(1, tileSize)),
                Math.Max(1, region.Height * Math.Max(1, tileSize))),
            color);
    }

    private static void DrawRegionOutline(
        ITilemapOverlayDrawTarget target,
        MapGridType gridType,
        MapCellRect region,
        Vector2 origin,
        int tileSize,
        Color color)
    {
        if (region.Width <= 0 || region.Height <= 0)
            return;

        var tile = Math.Max(1, tileSize);
        var topLeft = origin + LogicalCellTopLeft(gridType, region.X, region.Y, (float)tileSize);
        var bottomRight = topLeft + new Vector2(region.Width * tile, region.Height * tile);
        DrawRectOutline(target, topLeft, bottomRight, color);
    }

    private static void DrawOriginBadge(ITilemapOverlayDrawTarget target, Vector2 origin)    {
        // Small origin marker for non-target visible maps (a text label needs a
        // sprite font the overlay pipeline does not have — deferred).
        var color = target.ThemeColor("violet");
        DrawRectOutline(target, origin - new Vector2(5, 5), origin + new Vector2(5, 5), color);
        target.FillRect(
            new Rectangle((int)MathF.Round(origin.X) - 1, (int)MathF.Round(origin.Y) - 1, 3, 3),
            color);
    }

    private static void DrawRectOutline(ITilemapOverlayDrawTarget target, Vector2 topLeft, Vector2 bottomRight, Color color)
    {
        target.DrawLine(new Vector2(topLeft.X, topLeft.Y), new Vector2(bottomRight.X, topLeft.Y), color);
        target.DrawLine(new Vector2(bottomRight.X, topLeft.Y), new Vector2(bottomRight.X, bottomRight.Y), color);
        target.DrawLine(new Vector2(bottomRight.X, bottomRight.Y), new Vector2(topLeft.X, bottomRight.Y), color);
        target.DrawLine(new Vector2(topLeft.X, bottomRight.Y), new Vector2(topLeft.X, topLeft.Y), color);
    }

    /// <summary>
    /// Top-left of a LOGICAL cell's W×H rect in map-relative world units.
    /// For DualGrid, <see cref="MapGridMath.CellToWorld"/> returns the
    /// half-offset DISPLAY quad — painting targets logical cells, so the
    /// logical rect is computed directly.
    /// </summary>
    private static Vector2 LogicalCellTopLeft(MapGridType gridType, int x, int y, float tile)
        => gridType == MapGridType.DualGrid
            ? new Vector2(x * tile, y * tile)
            : MapGridMath.CellToWorld(gridType, x, y, tile, tile);

    private static void DrawFlash(ITilemapOverlayDrawTarget target, TilemapOverlayFrame frame, MapCell cell, Vector2 origin)
    {
        var fade = 1f - Math.Clamp(frame.FlashAgeSeconds / TilemapOverlayState.FlashDurationSeconds, 0f, 1f);
        if (fade <= 0f)
            return;

        var tile = (float)frame.TileSize;
        var topLeft = origin + LogicalCellTopLeft(frame.GridType, cell.X, cell.Y, tile);
        target.FillRect(
            new Rectangle(
                (int)MathF.Round(topLeft.X),
                (int)MathF.Round(topLeft.Y),
                Math.Max(1, (int)tile),
                Math.Max(1, (int)tile)),
            TilemapOverlayModel.WithAlpha(target.ThemeColor("accent"), 0.4f * fade));
    }

    private static void DrawHoverAndGhost(ITilemapOverlayDrawTarget target, TilemapOverlayFrame frame, Vector2 origin)
    {
        var tile = (float)frame.TileSize;
        var relX = frame.HoverWorld.X - origin.X;
        var relY = frame.HoverWorld.Y - origin.Y;
        if (!MapGridMath.TryWorldToCell(
                frame.GridType, relX, relY, frame.Columns, frame.Rows, tile, tile, out var hoverX, out var hoverY))
        {
            return;
        }

        var corners = TilemapOverlayModel.CellQuadCorners(frame.GridType, hoverX, hoverY, tile, tile);
        var quadTopLeft = origin + LogicalCellTopLeft(frame.GridType, hoverX, hoverY, tile);
        var quadRect = new Rectangle(
            (int)MathF.Round(quadTopLeft.X),
            (int)MathF.Round(quadTopLeft.Y),
            Math.Max(1, (int)tile),
            Math.Max(1, (int)tile));

        // Brush footprint preview (Phase 3b): the brush tool's square
        // footprint (size 1–4) fills faintly around the hovered cell.
        if (!frame.EraseActive && frame.Tool == MapViewportTool.Brush)
        {
            var footprintColor = TilemapOverlayModel.WithAlpha(target.ThemeColor("accent"), 0.15f);
            foreach (var cell in MapGridMath.BrushFootprint(hoverX, hoverY, frame.BrushSize))
            {
                if ((cell.X != hoverX || cell.Y != hoverY)
                    && cell.X >= 0 && cell.X < frame.Columns
                    && cell.Y >= 0 && cell.Y < frame.Rows)
                {
                    target.FillRect(
                        LogicalCellRect(origin, frame.GridType, cell.X, cell.Y, frame.TileSize),
                        footprintColor);
                }
            }
        }

        if (frame.EraseActive)
        {
            // Erase: dimmed red fill across the FULL brush footprint (the
            // same BrushFootprint math as painting — logical cells on every
            // grid type), then the hovered cell's dim fill and red X on top.
            var eraseFill = TilemapOverlayModel.WithAlpha(target.ThemeColor("meterRed"), 0.18f);
            foreach (var cell in TilemapOverlayModel.BrushFootprintCells(
                         hoverX, hoverY, frame.BrushSize, frame.Columns, frame.Rows))
            {
                if (cell.X != hoverX || cell.Y != hoverY)
                {
                    target.FillRect(
                        LogicalCellRect(origin, frame.GridType, cell.X, cell.Y, frame.TileSize),
                        eraseFill);
                }
            }

            target.FillRect(quadRect, TilemapOverlayModel.WithAlpha(target.ThemeColor("muted"), 0.2f));
            var eraseColor = target.ThemeColor("meterRed");
            target.DrawLine(origin + corners[0], origin + corners[2], eraseColor);
            target.DrawLine(origin + corners[1], origin + corners[3], eraseColor);
        }
        else
        {
            // Paint brush: hovered-cell fill + strong outline.
            target.FillRect(quadRect, TilemapOverlayModel.WithAlpha(target.ThemeColor("accent"), 0.25f));
            var outlineColor = target.ThemeColor("accent");
            for (var i = 0; i < corners.Length; i++)
            {
                target.DrawLine(origin + corners[i], origin + corners[(i + 1) % corners.Length], outlineColor);
            }
        }

        var pendingFill = !frame.EraseActive && frame.SelectedTileValue is { } value && value != 0;
        if (frame.GridType == MapGridType.DualGrid)
        {
            DrawDualDisplayGhost(target, frame, relX, relY, hoverX, hoverY, origin, tile);
            return;
        }

        // Square/isometric: ghost of the selected sheet tile in the hovered cell.
        DrawSheetGhost(
            target,
            frame,
            frame.SelectedTileIndex,
            new Rectangle((int)MathF.Round(quadTopLeft.X), (int)MathF.Round(quadTopLeft.Y), (int)tile, (int)tile),
            pendingFill ? 0.55f : 0f);
    }

    private static void DrawDualDisplayGhost(
        ITilemapOverlayDrawTarget target,
        TilemapOverlayFrame frame,
        float relX,
        float relY,
        int hoverX,
        int hoverY,
        Vector2 origin,
        float tile)
    {
        // The display tile under the cursor; the display range is inclusive
        // ([0..columns] × [0..rows]) for the dual projection.
        var (displayX, displayY) = MapGridMath.WorldToDisplayTile(MapGridType.DualGrid, relX, relY, tile, tile);
        if (displayX < 0 || displayX > frame.Columns || displayY < 0 || displayY > frame.Rows)
            return;

        var pendingFill = !frame.EraseActive && frame.SelectedTileValue is { } value && value != 0;
        var slot = TilemapOverlayModel.ResolveDualGhostSlot(
            (x, y) => TilemapOverlayModel.IsGridCellFilled(frame.GridValues, frame.Columns, frame.Rows, x, y),
            displayX,
            displayY,
            new MapCell(hoverX, hoverY),
            pendingFill);
        if (slot == 0)
            return;

        var displayTopLeft = origin + MapGridMath.DisplayTileToWorld(displayX, displayY, tile, tile);
        var displayRect = new Rectangle(
            (int)MathF.Round(displayTopLeft.X),
            (int)MathF.Round(displayTopLeft.Y),
            Math.Max(1, (int)tile),
            Math.Max(1, (int)tile));
        if (frame.EraseActive)
        {
            // Erasing dims the resulting display tile instead of ghosting a sprite.
            DrawRectOutline(target, new Vector2(displayRect.X, displayRect.Y), new Vector2(displayRect.Right, displayRect.Bottom), target.ThemeColor("meterRed"));
            return;
        }

        if (DrawSheetGhost(target, frame, slot, displayRect, 0.55f))
            return;

        // No sheet available: outline the resulting display tile instead.
        DrawRectOutline(
            target,
            new Vector2(displayRect.X, displayRect.Y),
            new Vector2(displayRect.Right, displayRect.Bottom),
            TilemapOverlayModel.WithAlpha(target.ThemeColor("accent"), 0.7f));
    }

    /// <summary>Draws one sheet tile into a world rect; false when the sheet is unavailable or the index is invalid.</summary>
    private static bool DrawSheetGhost(
        ITilemapOverlayDrawTarget target,
        TilemapOverlayFrame frame,
        int? tileIndex,
        Rectangle destination,
        float alpha)
    {
        if (alpha <= 0f || tileIndex is not { } index || index < 0 || frame.SheetColumns <= 0)
            return false;

        var texture = target.LoadTilesetTexture(frame.TileSetPath);
        if (texture is null)
            return false;

        var tile = Math.Max(1, frame.TileSize);
        // The engine's SourceRect owns the slicing math: uniform TileSize
        // squares when unbound, the sheet's cell grid (pitch = cell + spacing,
        // honoring margin, clamped to the texture) when a spritesheet binding
        // rides the frame.
        var source = TileDisplayResolver.SourceRect(
            index,
            tile,
            frame.SheetColumns,
            texture.Width,
            texture.Height,
            frame.SprSheet);
        if (source.IsEmpty || source.X >= texture.Width || source.Y >= texture.Height)
            return false;

        target.DrawSprite(texture, destination, source, TilemapOverlayModel.WithAlpha(Color.White, alpha));
        return true;
    }
}
