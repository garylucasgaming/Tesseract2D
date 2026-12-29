using System.Text.Json;
using T2D.PixelGrid;

namespace T2D.Cli;

/// <summary>
/// <c>t2d pixelart ...</c>: the OFFLINE pixel-art surface. These verbs read
/// <c>pixelgrid.v1</c> documents (<c>.pxgrid.yaml</c>) directly from disk with
/// plain FILESYSTEM paths — no editor, no named pipe, no project-relative
/// addressing (that distinction belongs to the editor-backed MCP pixelart
/// tools in Mcp/ToolBridge.cs). All output is machine-readable JSON on stdout;
/// diagnostics go to stderr.
/// </summary>
internal static class PixelArtCommands
{
    /// <summary>Dispatches <c>t2d pixelart &lt;subcommand&gt; [args]</c>; returns the process exit code.</summary>
    public static int Run(string[] args)
    {
        var subcommand = args[0];
        var rest = args.Skip(1).ToArray();

        return subcommand switch
        {
            "validate" when rest.Length == 1 => Validate(rest[0]),
            "info" when rest.Length == 1 => Info(rest[0]),
            "export" when rest.Length >= 1 => Export(rest[0], rest.Skip(1).ToArray()),
            "patch" when rest.Length >= 1 => Patch(rest[0], rest.Skip(1).ToArray()),
            _ => BadUsage($"unknown or malformed 't2d pixelart' invocation: 'pixelart {string.Join(' ', args)}'"),
        };
    }

    private static int Validate(string file)
    {
        if (LoadClean(file) is not { } loaded)
        {
            return ExitCodes.CommandFailed;
        }

        WriteJson(Summary(file, loaded.Document));
        return ExitCodes.Success;
    }

    private static int Info(string file)
    {
        if (LoadClean(file) is not { } loaded)
        {
            return ExitCodes.CommandFailed;
        }

        var document = loaded.Document;
        var cellSize = document.CellSize ?? [];
        WriteJson(new
        {
            ok = true,
            path = file,
            document.Name,
            cellSize,
            gridSize = document.GridSize,
            palette = (document.Palette ?? new Dictionary<string, PixelPaletteColor>())
                .Select(entry => new { token = entry.Key, hex = entry.Value.Hex, transparent = entry.Value.IsTransparent }),
            cells = (document.Cells ?? []).Select(cell => new { id = cell.Id, rows = cell.Rows.Count }),
            tiles = (document.Tiles ?? []).Select(tile => new { id = tile.Id, size = tile.Size ?? cellSize }),
            tilemap = document.Tilemap is null
                ? null
                : (object?)new { document.Tilemap.Cols, document.Tilemap.Rows, placements = document.Tilemap.Cells.Count },
            animations = (document.Animations ?? new Dictionary<string, PixelAnimationDto>())
                .Select(clip => new
                {
                    name = clip.Key,
                    range = clip.Value.Range,
                    frames = clip.Value.Frames,
                    fps = clip.Value.Fps,
                    frameMs = clip.Value.FrameMs,
                    loop = clip.Value.Loop,
                    frameCount = PixelGridRenderer.ExpandAnimation(clip.Value).Count,
                }),
        });
        return ExitCodes.Success;
    }

    private static int Export(string file, string[] flags)
    {
        var outPath = GetFlag(flags, "--out");
        if (outPath is null)
        {
            return BadUsage("export requires --out <png>.");
        }

        var cellId = GetFlag(flags, "--cell");
        var tileId = GetFlag(flags, "--tile");
        var hasTilemap = flags.Contains("--tilemap");
        var hasSheet = flags.Contains("--sheet");
        var selectors = new[] { cellId is not null, tileId is not null, hasTilemap, hasSheet }.Count(selected => selected);
        if (selectors != 1)
        {
            return BadUsage("export needs exactly one target selector: --cell <id>, --tile <id>, --tilemap, or --sheet.");
        }

        if (LoadClean(file) is not { } loaded)
        {
            return ExitCodes.CommandFailed;
        }

        var document = loaded.Document;
        var strip = hasSheet ? ParseStrip(GetFlag(flags, "--strip") ?? "horizontal") : PixelSheetStrip.Horizontal;
        if (hasSheet && strip is null)
        {
            return BadUsage("--strip must be horizontal, vertical, or grid.");
        }

        int? gridColumns = null;
        if (GetFlag(flags, "--grid-columns") is { } columnsText)
        {
            if (hasSheet is false)
            {
                return BadUsage("--grid-columns is only valid with --sheet.");
            }

            if (!int.TryParse(columnsText, out var columns) || columns < 1)
            {
                return BadUsage("--grid-columns must be a positive integer.");
            }

            gridColumns = columns;
        }

        try
        {
            if (cellId is not null)
            {
                if (!int.TryParse(cellId, out var id))
                {
                    return BadUsage($"--cell expects an integer id (found '{cellId}').");
                }

                if (document.Cells?.Any(cell => cell.Id == id) != true)
                {
                    return WriteError(file, $"unknown cell id {id}; known ids: {DescribeCellIds(document)}.");
                }

                var (cellWidth, cellHeight, cellRgba) = PixelGridRenderer.RenderCell(document, id);
                return WritePng(outPath, cellWidth, cellHeight, cellRgba);
            }

            if (tileId is not null)
            {
                var canonical = PixelGridValidator.CanonicalTileId(tileId);
                if (document.Tiles?.Any(tile => PixelGridValidator.CanonicalTileId(tile.Id) == canonical) != true)
                {
                    return WriteError(file, $"unknown tile id '{tileId}'; known ids: {DescribeTileIds(document)}.");
                }

                var (tileWidth, tileHeight, tileRgba) = PixelGridRenderer.RenderTile(document, tileId);
                return WritePng(outPath, tileWidth, tileHeight, tileRgba);
            }

            if (hasTilemap)
            {
                if (document.Tilemap is null)
                {
                    return WriteError(file, "the document has no tilemap section.");
                }

                var (mapWidth, mapHeight, mapRgba) = PixelGridRenderer.RenderTilemap(document);
                return WritePng(outPath, mapWidth, mapHeight, mapRgba);
            }

            var (sheetWidth, sheetHeight, sheetRgba) = PixelGridRenderer.RenderSheet(document, strip!.Value, gridColumns);
            return WritePng(outPath, sheetWidth, sheetHeight, sheetRgba);
        }
        catch (Exception exception)
        {
            return WriteError(file, exception.Message);
        }
    }

    private static int Patch(string file, string[] flags)
    {
        var cellText = GetFlag(flags, "--cell");
        if (cellText is null || !int.TryParse(cellText, out var cellId))
        {
            return BadUsage("patch requires --cell <integer id>.");
        }

        var rowsPath = GetFlag(flags, "--rows");
        if (rowsPath is null)
        {
            return BadUsage("patch requires --rows <rowsFile | - ('-' reads one ASCII row per line from stdin).");
        }

        List<string> rows;
        try
        {
            rows = rowsPath == "-"
                ? ReadStdinRows()
                : [.. File.ReadAllLines(rowsPath)];
        }
        catch (Exception exception)
        {
            return WriteError(file, $"could not read rows from '{rowsPath}': {exception.Message}");
        }

        if (rows.Count == 0)
        {
            return WriteError(file, "no rows were provided.");
        }

        // 1) The source file must parse and validate cleanly before anything changes.
        if (LoadClean(file) is not { } loaded)
        {
            return ExitCodes.CommandFailed;
        }

        var document = loaded.Document;
        var cell = document.Cells?.FirstOrDefault(candidate => candidate.Id == cellId);
        if (cell is null)
        {
            return WriteError(file, $"unknown cell id {cellId}; known ids: {DescribeCellIds(document)}.");
        }

        // 2) Replace the rows, then re-validate the whole patched document.
        cell.Rows = [.. rows];
        var errors = PixelGridValidator.Validate(document);
        if (errors.Count > 0)
        {
            return WriteValidationErrors(file, errors);
        }

        // 3) Round-trip through disk: save to scratch copies first and only move
        //    the patched YAML over the original when the file round-trips cleanly
        //    (reload → re-validate → serialize twice → byte-identical).
        var scratch = Path.Combine(Path.GetTempPath(), $"t2d-pixelart-{Guid.NewGuid():N}.pxgrid.yaml");
        var reloaded = scratch.Replace(".pxgrid", ".re.pxgrid", StringComparison.Ordinal);
        try
        {
            PixelGridSerializer.Save(document, scratch);
            var roundTripped = PixelGridSerializer.Load(scratch);
            var roundTripErrors = PixelGridValidator.Validate(roundTripped);
            if (roundTripErrors.Count > 0)
            {
                return WriteValidationErrors(file, roundTripErrors);
            }

            PixelGridSerializer.Save(roundTripped, reloaded);
            if (!File.ReadAllText(scratch).Equals(File.ReadAllText(reloaded), StringComparison.Ordinal))
            {
                return WriteError(file, "the patched document does not round-trip cleanly; the file was left untouched.");
            }

            File.Move(scratch, file, overwrite: true);
        }
        catch (Exception exception)
        {
            return WriteError(file, exception.Message);
        }
        finally
        {
            foreach (var temp in new[] { scratch, reloaded })
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }

        WriteJson(new { ok = true, path = file, cellId, rows = cell.Rows.Count });
        return ExitCodes.Success;
    }

    // ---- helpers -----------------------------------------------------------

    /// <summary>Loads a document and prints structured validation errors when it is not clean; null on failure.</summary>
    private static (PixelGridDocument Document, IReadOnlyList<PixelGridError> Errors)? LoadClean(string file)
    {
        try
        {
            var (document, errors) = PixelGridSerializer.LoadDocument(file, strict: false);
            if (errors.Count > 0)
            {
                WriteValidationErrors(file, errors);
                return null;
            }

            return (document, errors);
        }
        catch (Exception exception)
        {
            WriteError(file, exception.Message);
            return null;
        }
    }

    private static List<string> ReadStdinRows()
    {
        var text = Console.In.ReadToEnd().Replace("\r\n", "\n").Replace('\r', '\n');
        var rows = text.Split('\n').ToList();
        // A trailing newline is not a row; a genuinely empty row would fail the
        // width check anyway, so dropping trailing blanks is safe.
        while (rows.Count > 0 && rows[^1].Length == 0)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        return rows;
    }

    private static PixelSheetStrip? ParseStrip(string text) => text.ToLowerInvariant() switch
    {
        "horizontal" => PixelSheetStrip.Horizontal,
        "vertical" => PixelSheetStrip.Vertical,
        "grid" => PixelSheetStrip.Grid,
        _ => null,
    };

    private static object Summary(string file, PixelGridDocument document) => new
    {
        ok = true,
        path = file,
        name = document.Name,
        format = document.Format,
        cellSize = document.CellSize,
        gridSize = document.GridSize,
        cells = document.Cells?.Count ?? 0,
        tiles = document.Tiles?.Count ?? 0,
        tilemapPlacements = document.Tilemap?.Cells.Count ?? 0,
        animations = document.Animations?.Count ?? 0,
    };

    private static string DescribeCellIds(PixelGridDocument document)
        => document.Cells is { Count: > 0 } ? string.Join(", ", document.Cells.Select(cell => cell.Id)) : "(none)";

    private static string DescribeTileIds(PixelGridDocument document)
        => document.Tiles is { Count: > 0 } ? string.Join(", ", document.Tiles.Select(tile => tile.Id ?? "(unnamed)")) : "(none)";

    private static string? GetFlag(string[] args, string flag)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == flag && index + 1 < args.Length)
            {
                return args[index + 1];
            }

            if (args[index].StartsWith(flag + "=", StringComparison.Ordinal))
            {
                return args[index][(flag.Length + 1)..];
            }
        }

        return null;
    }

    private static int WritePng(string outPath, int width, int height, byte[] rgba)
    {
        var png = NoisePng.EncodeRgba32(rgba, width, height);
        var directory = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(outPath, png);
        WriteJson(new { ok = true, path = outPath, width, height });
        return ExitCodes.Success;
    }

    private static int WriteValidationErrors(string file, IReadOnlyList<PixelGridError> errors)
        => WriteErrorBody(file, new { ok = false, path = file, errors });

    private static int WriteError(string file, string message)
        => WriteErrorBody(file, new { ok = false, path = file, error = message });

    private static int WriteErrorBody(string file, object body)
    {
        WriteJson(body);
        Console.Error.WriteLine($"[pixelart] FAIL — {file}");
        return ExitCodes.CommandFailed;
    }

    private static int BadUsage(string message)
    {
        Console.Error.WriteLine($"[t2d] FAIL — {message}");
        Console.Error.WriteLine(PixelArtUsage());
        return ExitCodes.BadArgs;
    }

    private static void WriteJson(object value)
        => Console.WriteLine(JsonSerializer.Serialize(value, Json.Indented));

    /// <summary>Usage block for the pixelart verbs; also printed by <c>t2d --help</c>.</summary>
    public static string PixelArtUsage() => """
        pixelart — offline pixelgrid.v1 surface (no editor needed; plain FILESYSTEM
        paths, not the editor's project-relative addresses).

        Subcommands:
          pixelart validate <file>
                                     load + validate a .pxgrid.yaml file; prints a
                                     summary, or the structured error list
          pixelart info <file>       structural summary: palette tokens, cell ids,
                                     tile ids + sizes, tilemap dims, animations
          pixelart export <file> --out <png>
                                     render exactly one selection to a PNG file:
                                     --cell <id> | --tile <id> | --tilemap |
                                     --sheet [--strip horizontal|vertical|grid]
                                     [--grid-columns n]
          pixelart patch <file> --cell <id> --rows <rowsFile | ->
                                     replace one cell's ASCII token rows from a
                                     text file or stdin ('-'); refuses to write
                                     unless the patched document validates and
                                     round-trips cleanly
        """;
}
