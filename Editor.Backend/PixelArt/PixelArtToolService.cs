using System.Text.Json;
using Editor.Backend.Graphs;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using T2D.PixelGrid;

namespace Editor.Backend.PixelArt;

/// <summary>
/// Backs the pixel-art editor tool. All filesystem access, document
/// load/save/validation, and PNG rendering live here; commands only validate
/// input and serialize DTOs. Documents are authored under the project's
/// <c>Content/Assets/PixelArt/</c> folder as <c>pixelgrid.v1</c> YAML files and
/// are never applied to the live scene; PNG exports land under
/// <c>Content/Assets/Textures/</c> where the DynamicBuilder picks them up.
/// </summary>
public sealed class PixelArtToolService
{
    private readonly Editor.Backend.Scenes.EditorSceneSession _session;

    public PixelArtToolService(Editor.Backend.Scenes.EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    /// <summary>Lists every <c>*.yaml</c> document under the project's PixelArt folder.</summary>
    public PixelArtListDto List()
    {
        var rootPath = _session.RequireProjectRootPath();
        var documentsRootPath = RequireDocumentsRootPath();
        var entries = new List<PixelArtSummaryDto>();

        if (Directory.Exists(documentsRootPath) && new DirectoryInfo(documentsRootPath).LinkTarget is null)
        {
            foreach (var fullPath in Directory.EnumerateFiles(documentsRootPath, "*.yaml", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var file = new FileInfo(fullPath);
                if (file.LinkTarget is not null)
                {
                    continue;
                }

                entries.Add(ToSummary(rootPath, file));
            }
        }

        return new PixelArtListDto(rootPath, entries);
    }

    /// <summary>Loads one project-relative pixel-art document with its validation errors.</summary>
    public PixelArtDetailDto Get(string relativePath)
    {
        var fullPath = ResolveDocumentFile(relativePath, mustExist: true);
        var (document, errors) = PixelGridSerializer.LoadDocument(fullPath, strict: false);
        return new PixelArtDetailDto(RelativePath(fullPath), document, errors);
    }

    /// <summary>
    /// Creates a new empty document (all cells transparent) under the PixelArt
    /// folder, deriving the file name from the sanitized name with a numeric
    /// collision suffix.
    /// </summary>
    public PixelArtDetailDto Create(PixelArtCreateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var name = RequireName(request.Name);
        var cellWidth = RequirePositive(request.CellWidth, nameof(request.CellWidth));
        var cellHeight = RequirePositive(request.CellHeight, nameof(request.CellHeight));
        var cols = RequirePositive(request.Cols, nameof(request.Cols));
        var rows = RequirePositive(request.Rows, nameof(request.Rows));

        var document = new PixelGridDocument
        {
            Name = name,
            CellSize = new[] { cellWidth, cellHeight },
            GridSize = new[] { cols, rows },
            Palette = new Dictionary<string, PixelPaletteColor>
            {
                [PixelGridRendererDefaultToken] = default, // "." reserved for transparent
            },
            Cells = new List<PixelCellDto>(),
        };
        for (var id = 0; id < cols * rows; id++)
        {
            document.Cells!.Add(new PixelCellDto
            {
                Id = id,
                Rows = Enumerable.Range(0, cellHeight)
                    .Select(_ => new string(PixelGridRendererDefaultToken[0], cellWidth))
                    .ToList(),
            });
        }

        var fullPath = ResolveNewDocumentFile(SanitizeFileName(name));
        PixelGridSerializer.Save(document, fullPath);

        var errors = PixelGridValidator.Validate(document);
        return new PixelArtDetailDto(RelativePath(fullPath), document, errors);
    }

    /// <summary>
    /// Validates and writes one document. Invalid documents are rejected with a
    /// <see cref="PixelGridValidationException"/> and nothing is written,
    /// emitted, or snapped: unknown palette tokens and off-palette colors never
    /// become pixels. (Throwing keeps the dispatcher from emitting
    /// <c>ProjectFilesChanged</c> for a rejected save.)
    /// </summary>
    public PixelArtSaveResultDto Save(string relativePath, PixelGridDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var errors = PixelGridValidator.Validate(document);
        if (errors.Count > 0)
        {
            throw new PixelGridValidationException(errors);
        }

        var fullPath = relativePath is null
            ? ResolveNewDocumentFile(SanitizeFileName(RequireName(document.Name)))
            : ResolveDocumentFile(relativePath, mustExist: false);

        PixelGridSerializer.Save(document, fullPath);
        return new PixelArtSaveResultDto(Ok: true, RelativePath(fullPath), errors);
    }

    /// <summary>Validates an unsaved document for the editor's live validation gutter.</summary>
    public PixelArtValidationResultDto Validate(PixelGridDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var errors = PixelGridValidator.Validate(document);
        return new PixelArtValidationResultDto(Ok: errors.Count == 0, errors);
    }

    /// <summary>
    /// Renders a cell, the tilemap composite, or a packed sheet to PNG under the
    /// project's Textures folder. Source documents must validate cleanly —
    /// broken token grids are rejected, not guessed at.
    /// </summary>
    public PixelArtExportResultDto ExportPng(PixelArtExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sourcePath = RequireSource(request.SourceRelativePath);
        var fullPath = ResolveDocumentFile(sourcePath, mustExist: true);
        var (document, errors) = PixelGridSerializer.LoadDocument(fullPath, strict: false);
        if (errors.Count > 0)
        {
            return new PixelArtExportResultDto(Ok: false, Path: null, Width: 0, Height: 0, errors);
        }

        var kind = (request.Kind ?? string.Empty).Trim().ToLowerInvariant();
        int width;
        int height;
        byte[] rgba;
        switch (kind)
        {
            case "cell":
                if (request.CellId is not { } cellId)
                {
                    throw new ArgumentException("pixelart.exportPng kind 'cell' needs a cellId.", nameof(request));
                }

                (width, height, rgba) = PixelGridRenderer.RenderCell(document, cellId);
                break;
            case "tilemap":
                (width, height, rgba) = PixelGridRenderer.RenderTilemap(document);
                break;
            case "sheet":
                (width, height, rgba) = PixelGridRenderer.RenderSheet(
                    document, ParseStrip(request.Strip), request.GridColumns);
                break;
            default:
                throw new ArgumentException($"Unknown export kind '{request.Kind}' (expected cell, tilemap or sheet).", nameof(request));
        }

        var targetRelativePath = RequireTarget(request.TargetRelativePath);
        var targetFullPath = ResolveTextureFile(targetRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(targetFullPath)!);
        File.WriteAllBytes(targetFullPath, NoisePng.EncodeRgba32(rgba, width, height));

        return new PixelArtExportResultDto(Ok: true, RelativePath(targetFullPath), width, height, Array.Empty<PixelGridError>());
    }

    /// <summary>
    /// Agent-facing compact structural summary of one on-disk document: one
    /// call reports name, format, sizes, palette, cell/tile ids with
    /// dimensions, tilemap, animation clips, and the current validation
    /// errors (empty = valid).
    /// </summary>
    public PixelArtInfoDto Info(string relativePath)
    {
        var fullPath = ResolveDocumentFile(relativePath, mustExist: true);
        var (document, errors) = PixelGridSerializer.LoadDocument(fullPath, strict: false);
        return BuildInfo(RelativePath(fullPath), document, errors);
    }

    /// <summary>
    /// Replaces one cell's token rows (or appends a new cell id with
    /// <c>createIfMissing</c>). Invalid rows are rejected with structured
    /// errors and nothing is written; a clean patch is saved atomically and
    /// the whole document is re-validated, with any remaining errors
    /// surfaced in the response without rolling the patch back.
    /// </summary>
    public PixelArtPatchResultDto PatchCell(PixelArtCellPatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.CellId is not { } cellId)
        {
            return Rejected("cellId", "cellId is required.");
        }

        var (fullPath, document) = LoadForPatch(request.RelativePath);
        var (cellWidth, cellHeight) = CellDimensions(document);
        if (cellWidth <= 0 || cellHeight <= 0)
        {
            return Rejected("cell_size", "The document has no valid cell_size; cell rows cannot be validated.");
        }

        if (request.Rows is null)
        {
            return Rejected("rows", $"patchCell needs a rows array of {cellHeight} strings of {cellWidth} characters.");
        }

        var cell = document.Cells?.FirstOrDefault(candidate => candidate.Id == cellId);
        if (cell is null)
        {
            if (!request.CreateIfMissing)
            {
                return Rejected($"cells[{cellId}]", $"cell id {cellId} is not declared (pass createIfMissing: true to append it).");
            }

            cell = new PixelCellDto { Id = cellId, Rows = request.Rows };
            document.Cells ??= new List<PixelCellDto>();
            document.Cells.Add(cell);
        }
        else
        {
            cell.Rows = request.Rows;
        }

        return ValidateAndSave(fullPath, document, error
            => error.CellId == cellId && error.Path.StartsWith("cells[", StringComparison.Ordinal));
    }

    /// <summary>
    /// Replaces one tile bank entry's token rows (or appends a new tile with
    /// <c>createIfMissing</c>; size defaults to <c>cell_size</c>). Same
    /// validate-then-save-atomically semantics as <see cref="PatchCell"/>.
    /// </summary>
    public PixelArtPatchResultDto PatchTile(PixelArtTilePatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var tileId = PixelGridValidator.CanonicalTileId(request.TileId);
        if (tileId.Length == 0)
        {
            return Rejected("tileId", "tileId is required.");
        }

        var (fullPath, document) = LoadForPatch(request.RelativePath);
        var (cellWidth, cellHeight) = CellDimensions(document);
        if (cellWidth <= 0 || cellHeight <= 0)
        {
            return Rejected("cell_size", "The document has no valid cell_size; tile rows cannot be validated.");
        }

        if (request.Rows is null)
        {
            return Rejected("rows", $"patchTile needs a rows array matching the tile size ({cellHeight} strings of {cellWidth} characters when the size defaults to cell_size).");
        }

        var tile = FindTile(document, tileId);
        if (tile is null)
        {
            if (!request.CreateIfMissing)
            {
                return Rejected($"tiles[{tileId}]", $"tile '{tileId}' is not declared in the tile bank (pass createIfMissing: true to append it).");
            }

            tile = new PixelTileDto { Id = request.TileId, Size = request.Size, Rows = request.Rows };
            document.Tiles ??= new List<PixelTileDto>();
            document.Tiles.Add(tile);
        }
        else
        {
            tile.Rows = request.Rows;
            if (request.Size is not null)
            {
                tile.Size = request.Size;
            }
        }

        return ValidateAndSave(fullPath, document, error
            => error.TileId is { } errorTileId && PixelGridValidator.CanonicalTileId(errorTileId) == tileId);
    }

    /// <summary>
    /// Creates or atomically replaces one animation clip. Omitted fields keep
    /// the existing definition's values; a new clip with no loop mode
    /// defaults to "loop". Range/frames and fps/frame_ms are mutually
    /// exclusive alternatives: providing one switches the mode (supplying
    /// both in one patch is rejected), so replacing a range clip with a
    /// frame list works in a single call. Cell references and the
    /// range/frames/timing rules are re-checked by the full validator before
    /// anything is written.
    /// </summary>
    public PixelArtPatchResultDto PatchAnimation(PixelArtAnimationPatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return Rejected("name", "An animation name is required.");
        }

        var (fullPath, document) = LoadForPatch(request.RelativePath);
        var name = request.Name;
        if (request.Range is not null && request.Frames is not null)
        {
            return Rejected($"animations.{name}", "Provide either range or frames for one animation, not both.");
        }

        if (request.Fps is not null && request.FrameMs is not null)
        {
            return Rejected($"animations.{name}", "Provide either fps or frameMs for one animation, not both.");
        }

        PixelAnimationDto definition;
        if (document.Animations is not null && document.Animations.TryGetValue(name, out var existing))
        {
            definition = new PixelAnimationDto
            {
                Range = existing.Range,
                Frames = existing.Frames,
                Fps = existing.Fps,
                FrameMs = existing.FrameMs,
                Loop = existing.Loop,
            };
        }
        else
        {
            definition = new PixelAnimationDto { Loop = request.Loop ?? "loop" };
        }

        // Range/frames and fps/frame_ms are mode switches: setting one side
        // clears the other so a replace can move a clip between modes.
        if (request.Range is not null)
        {
            definition.Range = request.Range;
            definition.Frames = null;
        }
        else if (request.Frames is not null)
        {
            definition.Frames = request.Frames;
            definition.Range = null;
        }

        if (request.Fps is not null)
        {
            definition.Fps = request.Fps;
            definition.FrameMs = null;
        }
        else if (request.FrameMs is not null)
        {
            definition.FrameMs = request.FrameMs;
            definition.Fps = null;
        }

        if (request.Loop is not null)
        {
            definition.Loop = request.Loop;
        }

        document.Animations ??= new Dictionary<string, PixelAnimationDto>();
        document.Animations[name] = definition;

        var prefix = $"animations.{name}";
        return ValidateAndSave(fullPath, document, error
            => error.Path == prefix || error.Path.StartsWith($"{prefix}.", StringComparison.Ordinal));
    }

    /// <summary>
    /// Deterministic palette edit: <c>add</c> (token + hex or null),
    /// <c>set</c> (token → new hex), or <c>remove</c> (fails while any cell or
    /// tile row still uses the token, naming where). Hex values are never
    /// invented: an entry is added or changed only with an explicit
    /// <c>#RRGGBB</c> value or explicit null for transparent.
    /// </summary>
    public PixelArtPatchResultDto PatchPalette(PixelArtPalettePatchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operations = new[] { request.Add is not null, request.Set is not null, !string.IsNullOrWhiteSpace(request.Remove) }
            .Count(selected => selected);
        if (operations != 1)
        {
            return Rejected("palette", "patchPalette needs exactly one of add, set or remove.");
        }

        var (fullPath, document) = LoadForPatch(request.RelativePath);
        document.Palette ??= new Dictionary<string, PixelPaletteColor>();
        var palette = document.Palette;

        string token;
        if (request.Add is not null)
        {
            token = request.Add.Token ?? string.Empty;
            if (!IsPaletteToken(token))
            {
                return Rejected($"palette.{TokenPath(token)}", $"palette key '{token}' must be a single printable non-whitespace ASCII character.");
            }

            if (palette.ContainsKey(token))
            {
                return Rejected($"palette.{TokenPath(token)}", $"palette token '{token}' already exists (use set to change its hex).");
            }

            palette[token] = new PixelPaletteColor { Hex = NormalizeHex(request.Add.Hex) };
        }
        else if (request.Set is not null)
        {
            token = request.Set.Token ?? string.Empty;
            if (!palette.ContainsKey(token))
            {
                return Rejected($"palette.{TokenPath(token)}", $"palette token '{token}' is not in the palette (use add to create it).");
            }

            palette[token] = new PixelPaletteColor { Hex = NormalizeHex(request.Set.Hex) };
        }
        else
        {
            token = request.Remove!.Trim();
            if (!palette.TryGetValue(token, out var removedColor))
            {
                return Rejected($"palette.{TokenPath(token)}", $"palette token '{token}' is not in the palette.");
            }

            palette.Remove(token);
            var (usingCells, usingTiles) = FindTokenUsages(document, token);
            if (usingCells.Count > 0 || usingTiles.Count > 0)
            {
                // Restored: removal is blocked while the token is referenced.
                palette[token] = removedColor;
                var parts = new List<string>();
                if (usingCells.Count > 0)
                {
                    parts.Add($"cells [{string.Join(", ", usingCells)}]");
                }

                if (usingTiles.Count > 0)
                {
                    parts.Add($"tiles [{string.Join(", ", usingTiles)}]");
                }

                return Rejected(
                    $"palette.{TokenPath(token)}",
                    $"palette token '{token}' is still used by {string.Join(" and ", parts)}; replace or clear those rows first.");
            }
        }

        return ValidateAndSave(fullPath, document, error => error.Path.StartsWith("palette.", StringComparison.Ordinal));
    }

    /// <summary>
    /// Re-renders one frame/preview PNG into the Textures folder so an agent
    /// can visually inspect its edit: a cell, a tile, one animation frame, or
    /// the tilemap composite. The default target name is
    /// <c>&lt;name&gt;_preview_&lt;selector&gt;.png</c> so previews never
    /// overwrite sheet exports. Sources must validate cleanly — broken
    /// documents are rejected with the structured errors, not guessed at.
    /// </summary>
    public PixelArtExportResultDto RenderPreview(PixelArtPreviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sourcePath = RequireSource(request.RelativePath);
        var fullPath = ResolveDocumentFile(sourcePath, mustExist: true);
        var (document, errors) = PixelGridSerializer.LoadDocument(fullPath, strict: false);
        if (errors.Count > 0)
        {
            return new PixelArtExportResultDto(Ok: false, Path: null, Width: 0, Height: 0, errors);
        }

        var selectors = new[] { request.CellId is not null, request.TileId is not null, request.Animation is not null, request.Tilemap }
            .Count(selected => selected);
        if (selectors != 1)
        {
            throw new ArgumentException("pixelart.renderPreview needs exactly one of cellId, tileId, animation or tilemap.", nameof(request));
        }

        int width;
        int height;
        byte[] rgba;
        string previewSuffix;
        if (request.CellId is { } cellId)
        {
            (width, height, rgba) = PixelGridRenderer.RenderCell(document, cellId);
            previewSuffix = $"_preview_c{cellId}";
        }
        else if (request.TileId is { } tileId)
        {
            (width, height, rgba) = PixelGridRenderer.RenderTile(document, tileId);
            previewSuffix = $"_preview_t{SanitizeFileName(PixelGridValidator.CanonicalTileId(tileId))}";
        }
        else if (request.Animation is { } animation)
        {
            if (string.IsNullOrWhiteSpace(animation.Name))
            {
                throw new ArgumentException("pixelart.renderPreview animation needs a name.", nameof(request));
            }

            if (document.Animations?.TryGetValue(animation.Name, out var definition) is not true)
            {
                throw new ArgumentException($"Animation '{animation.Name}' is not declared in '{sourcePath}'.", nameof(request));
            }

            var frames = PixelGridRenderer.ExpandAnimation(definition);
            var frameIndex = animation.FrameIndex ?? 0;
            if (frameIndex < 0 || frameIndex >= frames.Count)
            {
                throw new ArgumentException($"Animation '{animation.Name}' has {frames.Count} frame(s); frameIndex {frameIndex} is out of range.", nameof(request));
            }

            (width, height, rgba) = PixelGridRenderer.RenderCell(document, frames[frameIndex]);
            previewSuffix = $"_preview_a{SanitizeFileName(animation.Name)}_f{frameIndex}";
        }
        else
        {
            (width, height, rgba) = PixelGridRenderer.RenderTilemap(document);
            previewSuffix = "_preview_tilemap";
        }

        var targetRelativePath = string.IsNullOrWhiteSpace(request.TargetRelativePath)
            ? $"{SanitizeFileName(document.Name)}{previewSuffix}"
            : RequireTarget(request.TargetRelativePath);
        var targetFullPath = ResolveTextureFile(targetRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(targetFullPath)!);
        File.WriteAllBytes(targetFullPath, NoisePng.EncodeRgba32(rgba, width, height));

        return new PixelArtExportResultDto(Ok: true, RelativePath(targetFullPath), width, height, Array.Empty<PixelGridError>());
    }

    /// <summary>Strict validation of one on-disk file (distinct from <c>pixelart.validate</c>, which checks an unsaved payload).</summary>
    public PixelArtValidateFileResultDto ValidateFile(string relativePath)
    {
        var fullPath = ResolveDocumentFile(relativePath, mustExist: true);
        var (document, errors) = PixelGridSerializer.LoadDocument(fullPath, strict: false);
        return new PixelArtValidateFileResultDto(Ok: errors.Count == 0, RelativePath(fullPath), errors);
    }

    /// <summary>
    /// Lospec-style palette import/export. Palette files live under the
    /// project's <c>Content/Assets/PixelArt/Palettes/</c> folder (created on
    /// demand), as Lospec <c>.hex</c>, GIMP <c>.gpl</c>, JASC <c>.pal</c>,
    /// <c>.json</c> or <c>.png</c> files.
    /// </summary>

    /// <summary>Lists every palette file under the project's Palettes folder (created on demand).</summary>
    public PixelArtPaletteListDto ListPalettes()
    {
        var rootPath = _session.RequireProjectRootPath();
        var palettesRootPath = RequirePalettesRootPath();
        Directory.CreateDirectory(palettesRootPath);
        var entries = new List<PixelArtPaletteFileDto>();

        if (new DirectoryInfo(palettesRootPath).LinkTarget is null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var extension in PaletteListExtensions)
            {
                foreach (var fullPath in Directory.EnumerateFiles(palettesRootPath, $"*{extension}", SearchOption.AllDirectories)
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    var file = new FileInfo(fullPath);
                    if (file.LinkTarget is not null || !seen.Add(file.FullName))
                    {
                        continue;
                    }

                    entries.Add(new PixelArtPaletteFileDto(
                        Path.GetFileNameWithoutExtension(file.Name),
                        RelativePath(file.FullName)));
                }
            }
        }

        return new PixelArtPaletteListDto(rootPath, entries);
    }

    /// <summary>
    /// Imports a palette from a Lospec palette-list slug (fetched backend-side;
    /// the webview is CSP-blocked), a project palette file, or a project PNG
    /// (unique opaque colors in first-appearance order). Validation failures
    /// throw, so nothing is written and no event fires.
    /// </summary>
    public PixelArtPaletteImportResultDto ImportPalette(PixelArtPaletteImportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var source = request.Source ?? throw new ArgumentException("pixelart.importPalette needs a source (lospec, file or png).", nameof(request));
        return (source.Kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "lospec" => ImportLospecPalette(source.Slug),
            "file" => ImportFilePalette(source.RelativePath),
            "png" => ImportPngPalette(source.RelativePath),
            _ => throw new ArgumentException($"Unknown palette source kind '{source.Kind}' (expected lospec, file or png).", nameof(request)),
        };
    }

    /// <summary>
    /// Writes a palette as a Lospec <c>.hex</c> file under the Palettes folder
    /// (one hex per line). The name is sanitized (no path separators); every
    /// color must be a valid <c>#RRGGBB</c>/<c>RRGGBB</c> value.
    /// </summary>
    public PixelArtPaletteSaveResultDto SavePalette(PixelArtPaletteSaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var name = RequireName(request.Name);
        var colors = request.Colors;
        if (colors is null || colors.Count == 0)
        {
            throw new ArgumentException("savePalette needs at least one color.", nameof(request));
        }

        var normalized = new List<string>(colors.Count);
        foreach (var raw in colors)
        {
            if (!PixelArtPaletteIO.TryNormalizeHex(raw, out var hex))
            {
                throw new InvalidOperationException($"Palette color '{raw}' is not a #RRGGBB or RRGGBB hex value.");
            }

            normalized.Add(hex);
        }

        var palettesRootPath = RequirePalettesRootPath();
        Directory.CreateDirectory(palettesRootPath);
        var fullPath = Path.Combine(palettesRootPath, $"{SanitizePaletteFileName(name)}.hex");
        File.WriteAllText(fullPath, PixelArtPaletteIO.ToHexFile(normalized));
        return new PixelArtPaletteSaveResultDto(Ok: true, RelativePath(fullPath), normalized.Count);
    }

    private PixelArtPaletteImportResultDto ImportLospecPalette(string? slug)
    {
        var clean = (slug ?? string.Empty).Trim().Trim('/');
        if (clean.Length == 0)
        {
            throw new ArgumentException("A Lospec palette slug is required.", nameof(slug));
        }

        if (!clean.All(character => char.IsAsciiLetterOrDigit(character) || character == '-'))
        {
            throw new ArgumentException($"'{clean}' is not a valid Lospec palette slug (letters, digits and dashes only).", nameof(slug));
        }

        // Sync-over-async is intentional: command handlers are synchronous and
        // the HTTP client carries a short timeout; tests inject a fake fetcher.
        var json = PixelArtPaletteHttp.Fetcher($"https://lospec.com/palette-list/{Uri.EscapeDataString(clean)}.json")
            .GetAwaiter().GetResult();
        var colors = PixelArtPaletteIO.ParseLospecJson(json);
        return new PixelArtPaletteImportResultDto(LospecName(json, clean), colors, $"lospec:{clean}");
    }

    private PixelArtPaletteImportResultDto ImportFilePalette(string? relativePath)
    {
        var fullPath = ResolvePaletteFile(relativePath, ".hex", mustExist: true);
        var colors = PixelArtPaletteIO.ParseText(File.ReadAllText(fullPath));
        var name = Path.GetFileNameWithoutExtension(fullPath);
        return new PixelArtPaletteImportResultDto(name, colors, RelativePath(fullPath));
    }

    private PixelArtPaletteImportResultDto ImportPngPalette(string? relativePath)
    {
        var fullPath = ResolvePaletteFile(relativePath, ".png", mustExist: true);
        var colors = PixelArtPngPalette.ExtractUniqueOpaqueColors(File.ReadAllBytes(fullPath));
        var name = Path.GetFileNameWithoutExtension(fullPath);
        return new PixelArtPaletteImportResultDto(name, colors, RelativePath(fullPath));
    }

    private string LospecName(string json, string fallbackSlug)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("name", out var nameElement)
                && nameElement.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(nameElement.GetString()))
            {
                return nameElement.GetString()!;
            }
        }
        catch (JsonException)
        {
            // The name is cosmetic; the colors were parsed by ParseLospecJson.
        }

        return fallbackSlug;
    }

    /// <summary>
    /// Resolves one palette file path. Both full project-relative paths and
    /// Palettes-folder-relative paths are accepted; a missing extension
    /// defaults to <paramref name="defaultExtension"/>. The resolved path must
    /// stay inside the Palettes folder (no escapes, no reparse points).
    /// </summary>
    private string ResolvePaletteFile(string? relativePath, string defaultExtension, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("A palette file path is required.", nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/').Trim();
        if (!PaletteResolveExtensions.Any(extension => normalized.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
        {
            normalized += defaultExtension;
        }

        var palettesRootPath = Path.GetFullPath(RequirePalettesRootPath());
        normalized = StripFolderPrefix(normalized, palettesRootPath);
        var fullPath = Path.GetFullPath(Path.Combine(palettesRootPath, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(palettesRootPath) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Palette path '{relativePath}' resolves outside the Palettes folder.");
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Palette path '{relativePath}' is a reparse point.");
        }

        if (mustExist && !file.Exists)
        {
            throw new FileNotFoundException($"Palette file not found: '{relativePath}'.", fullPath);
        }

        return fullPath;
    }

    private string RequirePalettesRootPath()
        => Path.Combine(_session.RequireAssetsRootPath(), "PixelArt", "Palettes");

    private static string SanitizePaletteFileName(string rawName)
    {
        var cleaned = new string(rawName
            .Trim()
            .Select(character => Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character)
            .ToArray())
            .Trim();

        if (cleaned.EndsWith(".hex", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^".hex".Length].Trim();
        }

        return cleaned.Length == 0 ? "Palette" : cleaned;
    }

    /// <summary>The palette note included in every <see cref="PixelArtInfoDto"/>.</summary>
    private const string InfoPaletteNote = "null hex = transparent (alpha 0); '.' is the reserved transparent token.";

    private (string FullPath, PixelGridDocument Document) LoadForPatch(string? relativePath)
    {
        var fullPath = ResolveDocumentFile(relativePath, mustExist: true);
        var (document, _) = PixelGridSerializer.LoadDocument(fullPath, strict: false);
        return (fullPath, document);
    }

    private PixelArtPatchResultDto ValidateAndSave(
        string fullPath, PixelGridDocument document, Func<PixelGridError, bool> mutationError)
    {
        var errors = PixelGridValidator.Validate(document);
        var target = errors.Where(mutationError).ToArray();
        if (target.Length > 0)
        {
            // The mutation itself is palette-clean-ineligible: nothing is
            // written, no event fires, and the structured errors come back.
            return new PixelArtPatchResultDto(Ok: false, Path: null, Info: null, Errors: target);
        }

        PixelGridSerializer.Save(document, fullPath);
        var path = RelativePath(fullPath);
        return new PixelArtPatchResultDto(Ok: true, path, BuildInfo(path, document, errors), errors);
    }

    private static PixelArtPatchResultDto Rejected(string path, string message)
        => new(Ok: false, Path: null, Info: null, Errors: new[]
        {
            new PixelGridError(path, Line: null, CellId: null, TileId: null, RowIndex: null, ColIndex: null, message),
        });

    private PixelArtInfoDto BuildInfo(string relativePath, PixelGridDocument document, IReadOnlyList<PixelGridError> errors)
    {
        var (cellWidth, cellHeight) = CellDimensions(document);
        var palette = document.Palette ?? new Dictionary<string, PixelPaletteColor>();
        var cells = (document.Cells ?? new List<PixelCellDto>())
            .Select(cell => new PixelArtCellSummaryDto(cell.Id, cellWidth, cellHeight))
            .ToList();
        var tiles = (document.Tiles ?? new List<PixelTileDto>())
            .Select(tile =>
            {
                var (width, height) = (cellWidth, cellHeight);
                if (tile.Size is { Length: 2 } size && size[0] > 0 && size[1] > 0)
                {
                    (width, height) = (size[0], size[1]);
                }

                return new PixelArtTileSummaryDto(tile.Id ?? string.Empty, width, height);
            })
            .ToList();
        var tilemap = document.Tilemap is null
            ? null
            : new PixelArtTilemapSummaryDto(document.Tilemap.Cols, document.Tilemap.Rows, document.Tilemap.Cells.Count);
        var animations = (document.Animations ?? new Dictionary<string, PixelAnimationDto>())
            .Select(pair => new PixelArtAnimationSummaryDto(
                pair.Key,
                pair.Value.Range is null ? "frames" : "range",
                PixelGridRenderer.ExpandAnimation(pair.Value).Count,
                pair.Value.Fps,
                pair.Value.FrameMs,
                pair.Value.Loop))
            .ToList();
        var paletteEntries = palette
            .Select(pair => new PixelArtPaletteEntryDto(pair.Key, pair.Value.Hex))
            .ToList();

        return new PixelArtInfoDto(
            relativePath,
            document.Name,
            document.Format,
            cellWidth,
            cellHeight,
            document.GridSize,
            InfoPaletteNote,
            paletteEntries,
            cells,
            tiles,
            tilemap,
            animations,
            errors);
    }

    private static (int Width, int Height) CellDimensions(PixelGridDocument document)
        => document.CellSize is { Length: 2 } size && size[0] > 0 && size[1] > 0
            ? (size[0], size[1])
            : (0, 0);

    private static PixelTileDto? FindTile(PixelGridDocument document, string canonicalTileId)
        => document.Tiles?.FirstOrDefault(tile => PixelGridValidator.CanonicalTileId(tile.Id) == canonicalTileId);

    private static bool IsPaletteToken(string token)
        => token.Length == 1 && token[0] > ' ' && token[0] <= '~';

    /// <summary>Hex is taken verbatim or null for transparent; it is never normalized or invented (anti-mixel guard).</summary>
    private static string? NormalizeHex(string? hex)
        => string.IsNullOrWhiteSpace(hex) ? null : hex.Trim();

    private static string TokenPath(string token)
        => token.Length == 1 ? token : $"0x{Convert.ToInt32(token.Length > 0 ? token[0] : ' '):X2}";

    /// <summary>Finds every cell id and tile id whose rows still contain <paramref name="token"/>.</summary>
    private static (List<int> CellIds, List<string> TileIds) FindTokenUsages(PixelGridDocument document, string token)
    {
        var cellIds = (document.Cells ?? new List<PixelCellDto>())
            .Where(cell => cell.Rows.Any(row => row.Contains(token, StringComparison.Ordinal)))
            .Select(cell => cell.Id)
            .ToList();
        var tileIds = (document.Tiles ?? new List<PixelTileDto>())
            .Where(tile => tile.Rows.Any(row => row.Contains(token, StringComparison.Ordinal)))
            .Select(tile => PixelGridValidator.CanonicalTileId(tile.Id))
            .ToList();
        return (cellIds, tileIds);
    }

    private PixelArtSummaryDto ToSummary(string rootPath, FileInfo file)
    {
        var relativePath = Path.GetRelativePath(rootPath, file.FullName).Replace('\\', '/');
        try
        {
            var (document, errors) = PixelGridSerializer.LoadDocument(file.FullName, strict: false);
            return new PixelArtSummaryDto(
                relativePath,
                document.Name,
                document.CellSize?[0] ?? 0,
                document.CellSize?[1] ?? 0,
                document.Cells?.Count ?? 0,
                document.Tiles?.Count ?? 0,
                errors.Count == 0,
                errors.Count,
                null);
        }
        catch (Exception exception)
        {
            return new PixelArtSummaryDto(
                relativePath,
                Path.GetFileNameWithoutExtension(file.Name),
                0,
                0,
                0,
                0,
                Ok: false,
                ErrorCount: 1,
                exception.Message);
        }
    }

    private string RequireDocumentsRootPath()
        => Path.Combine(_session.RequireAssetsRootPath(), "PixelArt");

    private string RelativePath(string fullPath)
        => Path.GetRelativePath(_session.RequireProjectRootPath(), fullPath).Replace('\\', '/');

    /// <summary>
    /// Resolves one document path. Both forms are accepted: a full
    /// project-relative path (<c>Content/Assets/PixelArt/Slime.pxgrid.yaml</c>,
    /// the form <c>pixelart.list</c> returns) or a path relative to the
    /// PixelArt folder. Missing extensions default to <c>.pxgrid.yaml</c>; the
    /// resolved path must stay inside the PixelArt folder (no escapes, no
    /// reparse points).
    /// </summary>
    private string ResolveDocumentFile(string? relativePath, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("A pixel-art document path is required.", nameof(relativePath));
        }

        var normalized = relativePath.Replace('\\', '/').Trim();
        var hasDocumentExtension = PixelGridSerializer.DocumentExtensions
            .Any(extension => normalized.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
        if (!hasDocumentExtension)
        {
            normalized += ".pxgrid.yaml";
        }

        var documentsRootPath = Path.GetFullPath(RequireDocumentsRootPath());
        normalized = StripFolderPrefix(normalized, documentsRootPath);
        var fullPath = Path.GetFullPath(Path.Combine(documentsRootPath, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(documentsRootPath) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Pixel-art document path '{relativePath}' resolves outside the PixelArt folder.");
        }

        var file = new FileInfo(fullPath);
        if (file.LinkTarget is not null)
        {
            throw new InvalidOperationException($"Pixel-art document path '{relativePath}' is a reparse point.");
        }

        if (mustExist && !file.Exists)
        {
            throw new FileNotFoundException($"Pixel-art document not found: '{relativePath}'.", fullPath);
        }

        return fullPath;
    }

    /// <summary>Strips a folder's project-relative prefix from an already-absolute-relative asset path.</summary>
    private string StripFolderPrefix(string normalized, string folderFullPath)
    {
        var folderRelative = Path.GetRelativePath(_session.RequireProjectRootPath(), folderFullPath)
            .Replace('\\', '/')
            .TrimEnd('/');
        return normalized.StartsWith($"{folderRelative}/", StringComparison.OrdinalIgnoreCase)
            ? normalized[(folderRelative.Length + 1)..]
            : normalized;
    }

    private string ResolveNewDocumentFile(string fileName)
    {
        var documentsRootPath = RequireDocumentsRootPath();
        Directory.CreateDirectory(documentsRootPath);

        var candidate = Path.Combine(documentsRootPath, $"{fileName}.pxgrid.yaml");
        var index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(documentsRootPath, $"{fileName} ({index}).pxgrid.yaml");
            index++;
        }

        return candidate;
    }

    /// <summary>
    /// Resolves one export target under the project's Textures folder; accepts
    /// a full project-relative path or a Textures-relative one, and appends
    /// <c>.png</c> when missing.
    /// </summary>
    private string ResolveTextureFile(string targetRelativePath)
    {
        var texturesRootPath = Path.GetFullPath(Path.Combine(_session.RequireAssetsRootPath(), "Textures"));
        var normalized = targetRelativePath.Replace('\\', '/').Trim();
        if (!normalized.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            normalized += ".png";
        }

        normalized = StripFolderPrefix(normalized, texturesRootPath);
        var fullPath = Path.GetFullPath(Path.Combine(texturesRootPath, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = Path.TrimEndingDirectorySeparator(texturesRootPath) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"PNG target '{targetRelativePath}' resolves outside the Textures folder.");
        }

        return fullPath;
    }

    private static PixelSheetStrip ParseStrip(string? strip)
        => (strip ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "" or "horizontal" => PixelSheetStrip.Horizontal,
            "vertical" => PixelSheetStrip.Vertical,
            "grid" => PixelSheetStrip.Grid,
            _ => throw new ArgumentException($"Unknown strip '{strip}' (expected horizontal, vertical or grid).", nameof(strip)),
        };

    private static string RequireSource(string? sourceRelativePath)
    {
        if (string.IsNullOrWhiteSpace(sourceRelativePath))
        {
            throw new ArgumentException("A source document path is required.", nameof(sourceRelativePath));
        }

        return sourceRelativePath.Trim();
    }

    private static string RequireTarget(string? targetRelativePath)
    {
        if (string.IsNullOrWhiteSpace(targetRelativePath))
        {
            throw new ArgumentException("A PNG target path is required.", nameof(targetRelativePath));
        }

        return targetRelativePath.Trim();
    }

    private static string RequireName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A document name is required.", nameof(name));
        }

        return name.Trim();
    }

    private static int RequirePositive(int value, string field)
    {
        if (value <= 0)
        {
            throw new ArgumentException($"'{field}' must be greater than zero.", field);
        }

        return value;
    }

    private static string SanitizeFileName(string rawName)
    {
        var cleaned = new string(rawName
            .Trim()
            .Select(character => Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character)
            .ToArray())
            .Trim();

        if (cleaned.EndsWith(".pxgrid.yaml", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^".pxgrid.yaml".Length].Trim();
        }

        return cleaned.Length == 0 ? "PixelArt" : cleaned;
    }

    /// <summary>The reserved transparent token used for empty cells.</summary>
    private const string PixelGridRendererDefaultToken = ".";

    /// <summary>Palette file extensions listed by <c>pixelart.listPalettes</c>.</summary>
    private static readonly string[] PaletteListExtensions = { ".hex", ".gpl", ".pal", ".json" };

    /// <summary>Palette file extensions <c>pixelart.importPalette</c> can resolve (text formats + PNG).</summary>
    private static readonly string[] PaletteResolveExtensions = { ".hex", ".gpl", ".pal", ".json", ".png" };

    /// <summary>Command input for <c>pixelart.create</c>.</summary>
    public sealed class PixelArtCreateRequest
    {
        public string? Name { get; set; }
        public int CellWidth { get; set; }
        public int CellHeight { get; set; }
        public int Cols { get; set; }
        public int Rows { get; set; }
    }

    /// <summary>Command input for <c>pixelart.exportPng</c>.</summary>
    public sealed class PixelArtExportRequest
    {
        public string? SourceRelativePath { get; set; }
        public string? Kind { get; set; }
        public int? CellId { get; set; }
        public string? Strip { get; set; }
        public int? GridColumns { get; set; }
        public string? TargetRelativePath { get; set; }
    }

    /// <summary>Command input for <c>pixelart.patchCell</c>.</summary>
    public sealed class PixelArtCellPatchRequest
    {
        public string? RelativePath { get; set; }
        public int? CellId { get; set; }
        public List<string>? Rows { get; set; }
        public bool CreateIfMissing { get; set; }
    }

    /// <summary>Command input for <c>pixelart.patchTile</c>.</summary>
    public sealed class PixelArtTilePatchRequest
    {
        public string? RelativePath { get; set; }
        public string? TileId { get; set; }
        public List<string>? Rows { get; set; }
        public int[]? Size { get; set; }
        public bool CreateIfMissing { get; set; }
    }

    /// <summary>Command input for <c>pixelart.patchAnimation</c>; omitted fields keep the existing clip's values.</summary>
    public sealed class PixelArtAnimationPatchRequest
    {
        public string? RelativePath { get; set; }
        public string? Name { get; set; }
        public int[]? Range { get; set; }
        public List<int>? Frames { get; set; }
        public double? Fps { get; set; }
        public int? FrameMs { get; set; }
        public string? Loop { get; set; }
    }

    /// <summary>Command input for <c>pixelart.patchPalette</c>; exactly one of add/set/remove.</summary>
    public sealed class PixelArtPalettePatchRequest
    {
        public string? RelativePath { get; set; }
        public PaletteAddRequest? Add { get; set; }
        public PaletteSetRequest? Set { get; set; }
        public string? Remove { get; set; }

        public sealed class PaletteAddRequest
        {
            public string? Token { get; set; }
            public string? Hex { get; set; }
        }

        public sealed class PaletteSetRequest
        {
            public string? Token { get; set; }
            public string? Hex { get; set; }
        }
    }

    /// <summary>Command input for <c>pixelart.renderPreview</c>; exactly one selector.</summary>
    public sealed class PixelArtPreviewRequest
    {
        public string? RelativePath { get; set; }
        public int? CellId { get; set; }
        public string? TileId { get; set; }
        public PreviewAnimationRequest? Animation { get; set; }
        public bool Tilemap { get; set; }
        public string? TargetRelativePath { get; set; }

        public sealed class PreviewAnimationRequest
        {
            public string? Name { get; set; }
            public int? FrameIndex { get; set; }
        }
    }

    /// <summary>Command input for <c>pixelart.importPalette</c>: exactly one source (lospec slug, file or png).</summary>
    public sealed class PixelArtPaletteImportRequest
    {
        public PaletteImportSourceRequest? Source { get; set; }

        public sealed class PaletteImportSourceRequest
        {
            public string? Kind { get; set; }
            public string? Slug { get; set; }
            public string? RelativePath { get; set; }
        }
    }

    /// <summary>Command input for <c>pixelart.savePalette</c>.</summary>
    public sealed class PixelArtPaletteSaveRequest
    {
        public string? Name { get; set; }
        public List<string>? Colors { get; set; }
    }
}
