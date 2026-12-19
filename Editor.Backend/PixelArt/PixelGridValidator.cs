using System.Text.RegularExpressions;

namespace Editor.Backend.PixelArt;

/// <summary>
/// Strict deterministic validator for <c>pixelgrid.v1</c> documents (plan doc
/// §3 "Validation &amp; agent-edit contract"). Returns structured
/// <see cref="PixelGridError"/>s with the exact cell/tile/row/column so agents
/// and the editor can fix lines without guessing. Never snaps or invents
/// colors: an unknown token or wrong row length is an error, not a repair.
/// </summary>
public static partial class PixelGridValidator
{
    private const string LoopLoop = "loop";
    private const string LoopPingPong = "ping_pong";
    private const string LoopOnce = "once";

    private static readonly Regex HexColorRegex = HexColorRegexSource();

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColorRegexSource();

    public static IReadOnlyList<PixelGridError> Validate(PixelGridDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var errors = new List<PixelGridError>();

        ValidateHeader(document, errors);
        var palette = ValidatePalette(document, errors);
        var (cellWidth, cellHeight) = ValidateCellSize(document, errors);
        ValidateGridSize(document, errors);
        var cellIds = ValidateCells(document, cellWidth, cellHeight, palette, errors);
        ValidateTiles(document, cellWidth, cellHeight, palette, errors);
        ValidateTilemap(document, cellIds, errors);
        ValidateAnimations(document, cellIds, errors);

        return errors;
    }

    private static void ValidateHeader(PixelGridDocument document, List<PixelGridError> errors)
    {
        if (document.Format != PixelGridSerializer.Format)
        {
            errors.Add(Error("format", Message: $"format must be \"{PixelGridSerializer.Format}\" (found '{document.Format}')."));
        }

        if (string.IsNullOrWhiteSpace(document.Name))
        {
            errors.Add(Error("name", Message: "name is required."));
        }
    }

    private static Dictionary<string, PixelPaletteColor> ValidatePalette(PixelGridDocument document, List<PixelGridError> errors)
    {
        var palette = document.Palette ?? new Dictionary<string, PixelPaletteColor>();
        if (document.Palette is null)
        {
            errors.Add(Error("palette", Message: "palette is required."));
        }

        foreach (var (token, color) in palette)
        {
            if (token.Length != 1 || token[0] <= ' ' || token[0] > '~')
            {
                errors.Add(Error($"palette.{TokenPath(token)}", Message: $"palette key '{token}' must be a single printable non-whitespace ASCII character."));
            }

            if (!color.IsTransparent && !HexColorRegex.IsMatch(color.Hex!))
            {
                errors.Add(Error($"palette.{TokenPath(token)}", Message: $"palette key '{token}' must map to a #RRGGBB hex string or null for transparent (found '{color.Hex}')."));
            }
        }

        return palette;
    }

    private static (int Width, int Height) ValidateCellSize(PixelGridDocument document, List<PixelGridError> errors)
    {
        if (document.CellSize is null || document.CellSize.Length != 2)
        {
            errors.Add(Error("cell_size", Message: "cell_size must be [width, height] in pixels."));
            return (0, 0);
        }

        var (width, height) = (document.CellSize[0], document.CellSize[1]);
        if (width <= 0 || height <= 0)
        {
            errors.Add(Error("cell_size", Message: "cell_size width and height must be positive."));
            return (Math.Max(width, 0), Math.Max(height, 0));
        }

        return (width, height);
    }

    private static void ValidateGridSize(PixelGridDocument document, List<PixelGridError> errors)
    {
        if (document.GridSize is null)
        {
            return;
        }

        if (document.GridSize.Length != 2)
        {
            errors.Add(Error("grid_size", Message: "grid_size must be [cols, rows] in cells."));
            return;
        }

        if (document.GridSize[0] <= 0 || document.GridSize[1] <= 0)
        {
            errors.Add(Error("grid_size", Message: "grid_size cols and rows must be positive."));
        }
    }

    /// <summary>Returns the set of declared cell ids (empty when there are no cells).</summary>
    private static HashSet<int> ValidateCells(
        PixelGridDocument document, int cellWidth, int cellHeight,
        Dictionary<string, PixelPaletteColor> palette, List<PixelGridError> errors)
    {
        var cells = document.Cells;
        if (cells is null || cells.Count == 0)
        {
            return new HashSet<int>();
        }

        var seen = new HashSet<int>();
        foreach (var cell in cells)
        {
            if (!seen.Add(cell.Id))
            {
                errors.Add(Error($"cells[{cell.Id}]", cellId: cell.Id, Message: $"cell id {cell.Id} is declared more than once."));
            }

            ValidateRows(
                cell.Rows, cellWidth, cellHeight, palette,
                path: $"cells[{cell.Id}].rows",
                cellId: cell.Id,
                tileId: null,
                errors);
        }

        // Contiguity: ids must cover 0..N-1 exactly (scanning left-to-right, top-to-bottom).
        var expected = 0;
        foreach (var id in seen.OrderBy(id => id))
        {
            if (id != expected)
            {
                errors.Add(Error("cells", Message: $"cell ids must be contiguous 0..N-1 (missing or out-of-order id {expected})."));
                break;
            }

            expected++;
        }

        return seen;
    }

    private static void ValidateTiles(
        PixelGridDocument document, int cellWidth, int cellHeight,
        Dictionary<string, PixelPaletteColor> palette, List<PixelGridError> errors)
    {
        var tiles = document.Tiles;
        if (tiles is null || tiles.Count == 0)
        {
            return;
        }

        var seen = new HashSet<string>();
        for (var index = 0; index < tiles.Count; index++)
        {
            var tile = tiles[index];
            var id = CanonicalTileId(tile.Id);
            if (id.Length == 0)
            {
                errors.Add(Error($"tiles[{index}].id", tileId: tile.Id, Message: $"tile at index {index} needs an id (string or integer)."));
            }
            else if (!seen.Add(id))
            {
                errors.Add(Error($"tiles[{index}].id", tileId: tile.Id, Message: $"tile id '{tile.Id}' is declared more than once."));
            }

            var (width, height) = (cellWidth, cellHeight);
            if (tile.Size is not null)
            {
                if (tile.Size.Length != 2)
                {
                    errors.Add(Error($"tiles[{index}].size", tileId: tile.Id, Message: "tile size must be [width, height] in pixels."));
                    continue;
                }

                (width, height) = (tile.Size[0], tile.Size[1]);
                if (width <= 0 || height <= 0)
                {
                    errors.Add(Error($"tiles[{index}].size", tileId: tile.Id, Message: "tile size width and height must be positive."));
                    continue;
                }
            }

            ValidateRows(
                tile.Rows, width, height, palette,
                path: $"tiles[{index}].rows",
                cellId: null,
                tileId: tile.Id,
                errors);
        }
    }

    private static void ValidateTilemap(PixelGridDocument document, HashSet<int> cellIds, List<PixelGridError> errors)
    {
        var tilemap = document.Tilemap;
        if (tilemap is null)
        {
            return;
        }

        if (tilemap.Cols <= 0 || tilemap.Rows <= 0)
        {
            errors.Add(Error("tilemap", Message: "tilemap cols and rows must be positive."));
        }

        var tileIds = CanonicalTileIdSet(document.Tiles);
        for (var index = 0; index < tilemap.Cells.Count; index++)
        {
            var placement = tilemap.Cells[index];
            if (placement.X < 0 || (tilemap.Cols > 0 && placement.X >= tilemap.Cols))
            {
                errors.Add(Error($"tilemap.cells[{index}]", tileId: placement.Tile, Message: $"tilemap x {placement.X} is outside the declared {tilemap.Cols} columns."));
            }

            if (placement.Y < 0 || (tilemap.Rows > 0 && placement.Y >= tilemap.Rows))
            {
                errors.Add(Error($"tilemap.cells[{index}]", tileId: placement.Tile, Message: $"tilemap y {placement.Y} is outside the declared {tilemap.Rows} rows."));
            }

            if (placement.Rot90 is < 0 or > 3)
            {
                errors.Add(Error($"tilemap.cells[{index}]", tileId: placement.Tile, Message: $"rot90 must be 0, 1, 2 or 3 (found {placement.Rot90})."));
            }

            var id = CanonicalTileId(placement.Tile);
            if (id.Length == 0)
            {
                errors.Add(Error($"tilemap.cells[{index}]", tileId: placement.Tile, Message: "tilemap placement needs a tile id."));
            }
            else if (!tileIds.Contains(id))
            {
                errors.Add(Error($"tilemap.cells[{index}]", tileId: placement.Tile, Message: $"tilemap placement references tile '{placement.Tile}', which is not declared in tiles."));
            }
        }
    }

    private static void ValidateAnimations(PixelGridDocument document, HashSet<int> cellIds, List<PixelGridError> errors)
    {
        var animations = document.Animations;
        if (animations is null || animations.Count == 0)
        {
            return;
        }

        foreach (var (name, animation) in animations)
        {
            var path = $"animations.{name}";
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add(Error(path, Message: "animation names must not be empty."));
            }

            if ((animation.Range is null) == (animation.Frames is null))
            {
                errors.Add(Error(path, Message: "an animation needs exactly one of range: [start, end] or frames: [ids...]."));
            }

            if (animation.Range is not null)
            {
                if (animation.Range.Length != 2)
                {
                    errors.Add(Error($"{path}.range", Message: "range must be [startCellId, endCellId] (two integers)."));
                }
                else
                {
                    var (start, end) = (animation.Range[0], animation.Range[1]);
                    if (start < 0)
                    {
                        errors.Add(Error($"{path}.range", cellId: start, Message: $"range start cell id {start} must not be negative."));
                    }

                    if (start > end)
                    {
                        errors.Add(Error($"{path}.range", cellId: start, Message: $"range start {start} must be <= end {end}."));
                    }

                    if (cellIds.Count == 0 || start >= cellIds.Count || end >= cellIds.Count)
                    {
                        errors.Add(Error($"{path}.range", cellId: start, Message: $"range [{start}, {end}] references cell ids outside the declared cells (0..{cellIds.Count - 1})."));
                    }
                }
            }

            if (animation.Frames is not null)
            {
                if (animation.Frames.Count == 0)
                {
                    errors.Add(Error($"{path}.frames", Message: "frames must list at least one cell id."));
                }

                foreach (var cellId in animation.Frames)
                {
                    if (!cellIds.Contains(cellId))
                    {
                        errors.Add(Error($"{path}.frames", cellId: cellId, Message: $"animation frame references cell id {cellId}, which is not declared in cells."));
                    }
                }
            }

            if ((animation.Fps is null) == (animation.FrameMs is null))
            {
                errors.Add(Error(path, Message: "an animation needs exactly one of fps (float) or frame_ms (integer)."));
            }

            if (animation.Fps is { } fps && fps <= 0)
            {
                errors.Add(Error($"{path}.fps", Message: $"fps must be greater than zero (found {fps})."));
            }

            if (animation.FrameMs is { } frameMs && frameMs <= 0)
            {
                errors.Add(Error($"{path}.frame_ms", Message: $"frame_ms must be greater than zero (found {frameMs})."));
            }

            if (animation.Loop is not LoopLoop and not LoopPingPong and not LoopOnce)
            {
                errors.Add(Error($"{path}.loop", Message: $"loop must be \"{LoopLoop}\", \"{LoopPingPong}\" or \"{LoopOnce}\" (found '{animation.Loop}')."));
            }
        }
    }

    private static void ValidateRows(
        List<string> rows, int width, int height, Dictionary<string, PixelPaletteColor> palette,
        string path, int? cellId, string? tileId, List<PixelGridError> errors)
    {
        if (width <= 0 || height <= 0)
        {
            // Cell size was already reported as invalid; skip row checks to avoid cascades.
            return;
        }

        if (rows.Count != height)
        {
            errors.Add(new PixelGridError(
                path, Line: null, cellId, tileId, RowIndex: null, ColIndex: null,
                Message: $"expected {height} rows of {width} characters, found {rows.Count} rows."));
        }

        for (var row = 0; row < rows.Count; row++)
        {
            var text = rows[row];
            if (text.Length != width)
            {
                errors.Add(new PixelGridError(
                    $"{path}[{row}]", Line: null, cellId, tileId, RowIndex: row, ColIndex: null,
                    Message: $"row {row} must be exactly {width} characters, found {text.Length}."));
                continue;
            }

            for (var column = 0; column < text.Length; column++)
            {
                if (!palette.ContainsKey(text[column].ToString()))
                {
                    errors.Add(new PixelGridError(
                        $"{path}[{row}]", Line: null, cellId, tileId, RowIndex: row, ColIndex: column,
                        Message: $"unknown palette token '{text[column]}' at row {row}, column {column}."));
                }
            }
        }
    }

    /// <summary>
    /// Canonical tile-id key: ids may be written as strings or integers, so
    /// comparisons and lookups go through this normalizer ("0" and 0 match).
    /// </summary>
    public static string CanonicalTileId(string? id)
        => (id ?? string.Empty).Trim();

    private static HashSet<string> CanonicalTileIdSet(List<PixelTileDto>? tiles)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (tiles is null)
        {
            return ids;
        }

        foreach (var tile in tiles)
        {
            var id = CanonicalTileId(tile.Id);
            if (id.Length > 0)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    private static string TokenPath(string token)
        => token.Length == 1 ? token : $"0x{Convert.ToInt32(token.Length > 0 ? token[0] : ' '):X2}";

    private static PixelGridError Error(string path, int? cellId = null, string? tileId = null, string Message = "")
        => new(path, Line: null, CellId: cellId, TileId: tileId, RowIndex: null, ColIndex: null, Message);
}

