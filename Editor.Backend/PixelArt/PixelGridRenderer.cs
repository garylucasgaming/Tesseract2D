namespace Editor.Backend.PixelArt;

/// <summary>Sheet packing direction for <c>pixelart.exportPng</c> kind "sheet".</summary>
public enum PixelSheetStrip
{
    Horizontal,
    Vertical,
    Grid,
}

/// <summary>
/// Renders <c>pixelgrid.v1</c> token grids to RGBA pixel buffers and composites
/// tilemaps / packed sheets. Nearest-neighbor only: every pixel is one palette
/// lookup, null (or an unknown token in non-strict rendering) = alpha 0. PNG
/// bytes are produced with <c>NoisePng.EncodeRgba32</c>, the same hand-rolled
/// deterministic PNG writer the noise preview and EyeDropper use — no new image
/// dependency.
/// </summary>
public static class PixelGridRenderer
{
    /// <summary>RGBA bytes of one token grid; width * height * 4 long, row-major.</summary>
    public static byte[] RenderRgba(
        IReadOnlyList<string> rows, int width, int height,
        IReadOnlyDictionary<string, PixelPaletteColor> palette)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Width and height must be positive.");
        if (rows.Count != height)
            throw new ArgumentException($"Expected {height} rows, found {rows.Count}.", nameof(rows));

        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var row = y < rows.Count ? rows[y] : string.Empty;
            for (var x = 0; x < width; x++)
            {
                if (x >= row.Length)
                {
                    continue; // stays transparent
                }

                if (!palette.TryGetValue(row[x].ToString(), out var color))
                {
                    continue; // unknown token renders transparent
                }

                var offset = (y * width + x) * 4;
                if (color.IsTransparent || color.Hex!.Length != 7 || color.Hex[0] != '#')
                {
                    continue;
                }

                rgba[offset] = HexByte(color.Hex, 1);
                rgba[offset + 1] = HexByte(color.Hex, 3);
                rgba[offset + 2] = HexByte(color.Hex, 5);
                rgba[offset + 3] = 0xFF;
            }
        }

        return rgba;
    }

    /// <summary>Parses a <c>#RRGGBB</c> hex string into RGBA bytes (alpha 255).</summary>
    public static (byte R, byte G, byte B) ParseHex(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#')
            throw new FormatException($"'{hex}' is not a #RRGGBB hex color.");

        return (HexByte(hex, 1), HexByte(hex, 3), HexByte(hex, 5));
    }

    private static byte HexByte(string hex, int offset)
        => Convert.ToByte(hex.Substring(offset, 2), 16);

    /// <summary>
    /// Applies <paramref name="flipX"/>/<paramref name="flipY"/> mirrors and
    /// <paramref name="rot90"/> clockwise quarter turns to a token grid. Flips
    /// happen in tile space, then rotation; odd rotations swap width/height.
    /// </summary>
    public static string[] Transform(
        IReadOnlyList<string> rows, int width, int height, bool flipX, bool flipY, int rot90)
    {
        var grid = ToGrid(rows, width, height);
        if (flipX)
        {
            grid = FlipX(grid, width, height);
        }

        if (flipY)
        {
            grid = FlipY(grid, width, height);
        }

        var turns = ((rot90 % 4) + 4) % 4;
        for (var turn = 0; turn < turns; turn++)
        {
            grid = Rotate90Clockwise(grid, width, height);
            (width, height) = (height, width);
        }

        var result = new string[height];
        for (var y = 0; y < height; y++)
        {
            result[y] = new string(grid, y * width, width);
        }

        return result;
    }

    /// <summary>Composites the tilemap (or null → an empty 1×1 transparent image).</summary>
    public static (int Width, int Height, byte[] Rgba) RenderTilemap(PixelGridDocument document)
    {
        var tilemap = document.Tilemap ?? throw new InvalidOperationException("The document has no tilemap.");
        var (cellWidth, cellHeight) = RequireCellSize(document);
        var palette = RequirePalette(document);

        var width = Math.Max(tilemap.Cols, 0) * cellWidth;
        var height = Math.Max(tilemap.Rows, 0) * cellHeight;
        var rgba = new byte[Math.Max(width * height * 4, 0)];
        if (width == 0 || height == 0)
        {
            return (width, height, rgba);
        }

        foreach (var placement in tilemap.Cells)
        {
            var tile = FindTile(document, placement.Tile);
            if (tile is null)
            {
                continue; // invalid references render empty; validation reports them
            }

            var (tileWidth, tileHeight) = TileSize(tile, cellWidth, cellHeight);
            var transformed = Transform(tile.Rows, tileWidth, tileHeight, placement.FlipX, placement.FlipY, placement.Rot90);
            Blit(rgba, width, height, RenderRgba(transformed, tileWidth, tileHeight, palette), tileWidth, tileHeight, placement.X * cellWidth, placement.Y * cellHeight);
        }

        return (width, height, rgba);
    }

    /// <summary>Renders one cell (or a 1×1 transparent image when the id is unknown).</summary>
    public static (int Width, int Height, byte[] Rgba) RenderCell(PixelGridDocument document, int cellId)
    {
        var (cellWidth, cellHeight) = RequireCellSize(document);
        var palette = RequirePalette(document);
        var cell = document.Cells?.FirstOrDefault(candidate => candidate.Id == cellId);
        if (cell is null)
        {
            return (cellWidth, cellHeight, new byte[cellWidth * cellHeight * 4]);
        }

        return (cellWidth, cellHeight, RenderRgba(cell.Rows, cellWidth, cellHeight, palette));
    }

    /// <summary>
    /// Renders one tile from the bank at its effective size (or a transparent
    /// cell-size image when the id is unknown); used by
    /// <c>pixelart.renderPreview</c> so agents can inspect single tiles.
    /// </summary>
    public static (int Width, int Height, byte[] Rgba) RenderTile(PixelGridDocument document, string tileId)
    {
        var (cellWidth, cellHeight) = RequireCellSize(document);
        var palette = RequirePalette(document);
        var tile = FindTile(document, tileId);
        if (tile is null)
        {
            return (cellWidth, cellHeight, new byte[cellWidth * cellHeight * 4]);
        }

        var (width, height) = TileSize(tile, cellWidth, cellHeight);
        return (width, height, RenderRgba(tile.Rows, width, height, palette));
    }

    /// <summary>
    /// Packs every declared cell into one image: a horizontal strip, a vertical
    /// strip, or a grid with <paramref name="gridColumns"/> columns (default:
    /// the document's grid_size columns).
    /// </summary>
    public static (int Width, int Height, byte[] Rgba) RenderSheet(
        PixelGridDocument document, PixelSheetStrip strip, int? gridColumns)
    {
        var (cellWidth, cellHeight) = RequireCellSize(document);
        var palette = RequirePalette(document);
        var cells = document.Cells ?? new List<PixelCellDto>();
        var count = cells.Count;
        var columns = strip switch
        {
            PixelSheetStrip.Horizontal => count,
            PixelSheetStrip.Vertical => 1,
            PixelSheetStrip.Grid => Math.Max(1, gridColumns ?? document.GridSize?[0] ?? count),
            _ => throw new ArgumentOutOfRangeException(nameof(strip), strip, "Unknown strip mode."),
        };
        if (count == 0)
        {
            return (cellWidth, cellHeight, new byte[cellWidth * cellHeight * 4]);
        }

        columns = Math.Min(columns, Math.Max(count, 1));
        var rows = (count + columns - 1) / columns;
        var width = columns * cellWidth;
        var height = rows * cellHeight;
        var rgba = new byte[width * height * 4];
        for (var index = 0; index < count; index++)
        {
            var (x, y) = (index % columns, index / columns);
            var cell = cells[index];
            Blit(rgba, width, height, RenderRgba(cell.Rows, cellWidth, cellHeight, palette), cellWidth, cellHeight, x * cellWidth, y * cellHeight);
        }

        return (width, height, rgba);
    }

    /// <summary>Expands an animation definition to its ordered frame cell ids (range inclusive / frame list).</summary>
    public static List<int> ExpandAnimation(PixelAnimationDto animation)
    {
        if (animation.Range is { Length: 2 } range)
        {
            var frames = new List<int>();
            for (var id = Math.Min(range[0], range[1]); id <= Math.Max(range[0], range[1]); id++)
            {
                frames.Add(id);
            }

            return frames;
        }

        return animation.Frames is null ? new List<int>() : new List<int>(animation.Frames);
    }

    private static (int Width, int Height) RequireCellSize(PixelGridDocument document)
    {
        if (document.CellSize is { Length: 2 } size && size[0] > 0 && size[1] > 0)
        {
            return (size[0], size[1]);
        }

        throw new InvalidOperationException("The document has no valid cell_size.");
    }

    private static Dictionary<string, PixelPaletteColor> RequirePalette(PixelGridDocument document)
        => document.Palette ?? throw new InvalidOperationException("The document has no palette.");

    private static (int Width, int Height) TileSize(PixelTileDto tile, int cellWidth, int cellHeight)
        => tile.Size is { Length: 2 } size && size[0] > 0 && size[1] > 0 ? (size[0], size[1]) : (cellWidth, cellHeight);

    private static PixelTileDto? FindTile(PixelGridDocument document, string? tileId)
    {
        var id = PixelGridValidator.CanonicalTileId(tileId);
        return document.Tiles?.FirstOrDefault(tile => PixelGridValidator.CanonicalTileId(tile.Id) == id);
    }

    /// <summary>Source-over copy of an RGBA buffer into a larger canvas, clipped to bounds.</summary>
    private static void Blit(byte[] canvas, int canvasWidth, int canvasHeight, byte[] source, int sourceWidth, int sourceHeight, int offsetX, int offsetY)
    {
        for (var y = 0; y < sourceHeight; y++)
        {
            var canvasY = offsetY + y;
            if (canvasY < 0 || canvasY >= canvasHeight)
            {
                continue;
            }

            for (var x = 0; x < sourceWidth; x++)
            {
                var canvasX = offsetX + x;
                if (canvasX < 0 || canvasX >= canvasWidth)
                {
                    continue;
                }

                var sourceOffset = (y * sourceWidth + x) * 4;
                if (source[sourceOffset + 3] == 0)
                {
                    continue; // transparent pixels never overwrite
                }

                var canvasOffset = (canvasY * canvasWidth + canvasX) * 4;
                canvas[canvasOffset] = source[sourceOffset];
                canvas[canvasOffset + 1] = source[sourceOffset + 1];
                canvas[canvasOffset + 2] = source[sourceOffset + 2];
                canvas[canvasOffset + 3] = source[sourceOffset + 3];
            }
        }
    }

    private static char[] ToGrid(IReadOnlyList<string> rows, int width, int height)
    {
        var grid = new char[width * height];
        Array.Fill(grid, '.');
        for (var y = 0; y < height && y < rows.Count; y++)
        {
            var row = rows[y];
            for (var x = 0; x < width && x < row.Length; x++)
            {
                grid[y * width + x] = row[x];
            }
        }

        return grid;
    }

    private static char[] FlipX(char[] grid, int width, int height)
    {
        var flipped = new char[grid.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                flipped[y * width + x] = grid[y * width + (width - 1 - x)];
            }
        }

        return flipped;
    }

    private static char[] FlipY(char[] grid, int width, int height)
    {
        var flipped = new char[grid.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                flipped[y * width + x] = grid[(height - 1 - y) * width + x];
            }
        }

        return flipped;
    }

    private static char[] Rotate90Clockwise(char[] grid, int width, int height)
    {
        // Output is height x width.
        var rotated = new char[grid.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                rotated[x * height + (height - 1 - y)] = grid[y * width + x];
            }
        }

        return rotated;
    }
}
