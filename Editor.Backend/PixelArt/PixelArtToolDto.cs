using System.Text.Json;
using System.Text.Json.Serialization;
using T2D.PixelGrid;

namespace Editor.Backend.PixelArt;

/// <summary>
/// JSON bridge DTOs for the pixel-art editor tool commands
/// (<c>PixelArtToolService</c>). The canonical <c>pixelgrid.v1</c> format
/// model (<see cref="PixelGridDocument"/> and friends) lives in the
/// dependency-light <c>T2D.PixelGrid</c> library; these records are the
/// editor-service layer on top of it.
/// </summary>

/// <summary>Result of <c>pixelart.list</c>: one project's pixel-art document summaries.</summary>
public sealed record PixelArtListDto(string RootPath, IReadOnlyList<PixelArtSummaryDto> Documents);

/// <summary>
/// One pixel-art document found under the PixelArt assets folder.
/// <see cref="Error"/> carries the parse reason when the file could not be read.
/// </summary>
public sealed record PixelArtSummaryDto(
    string Path,
    string Name,
    int CellWidth,
    int CellHeight,
    int CellCount,
    int TileCount,
    bool Ok,
    int ErrorCount,
    string? Error);

/// <summary>Result of <c>pixelart.get</c>/<c>pixelart.create</c>: the document plus its validation errors.</summary>
public sealed record PixelArtDetailDto(
    string Path,
    PixelGridDocument Document,
    IReadOnlyList<PixelGridError> Errors);

/// <summary>Result of <c>pixelart.save</c>: writes only happen when <see cref="Ok"/> is true.</summary>
public sealed record PixelArtSaveResultDto(bool Ok, string? Path, IReadOnlyList<PixelGridError> Errors);

/// <summary>Result of <c>pixelart.validate</c> on an unsaved document.</summary>
public sealed record PixelArtValidationResultDto(bool Ok, IReadOnlyList<PixelGridError> Errors);

/// <summary>Result of <c>pixelart.exportPng</c>: the written PNG and its dimensions.</summary>
public sealed record PixelArtExportResultDto(bool Ok, string? Path, int Width, int Height, IReadOnlyList<PixelGridError> Errors);

/// <summary>Result of <c>pixelart.validateFile</c>: strict validation of one on-disk file.</summary>
public sealed record PixelArtValidateFileResultDto(bool Ok, string Path, IReadOnlyList<PixelGridError> Errors);

/// <summary>One palette file in <see cref="PixelArtPaletteListDto"/>.</summary>
public sealed record PixelArtPaletteFileDto(string Name, string RelativePath);

/// <summary>Result of <c>pixelart.listPalettes</c>: the project root and every palette file.</summary>
public sealed record PixelArtPaletteListDto(string RootPath, IReadOnlyList<PixelArtPaletteFileDto> Palettes);

/// <summary>
/// Result of <c>pixelart.importPalette</c>: the palette name, its normalized
/// <c>#RRGGBB</c> colors in first-appearance order, and the origin descriptor
/// (<c>lospec:&lt;slug&gt;</c> or the project-relative file path).
/// </summary>
public sealed record PixelArtPaletteImportResultDto(string Name, IReadOnlyList<string> Colors, string Source);

/// <summary>Result of <c>pixelart.savePalette</c>: the written Lospec <c>.hex</c> file.</summary>
public sealed record PixelArtPaletteSaveResultDto(bool Ok, string Path, int ColorCount);

/// <summary>
/// One palette entry in <see cref="PixelArtInfoDto"/>: the single-character
/// token and its <c>#RRGGBB</c> hex, or JSON null for transparent.
/// </summary>
public sealed record PixelArtPaletteEntryDto(string Token, string? Hex);

/// <summary>One declared cell in <see cref="PixelArtInfoDto"/> with its rendered dimensions.</summary>
public sealed record PixelArtCellSummaryDto(int Id, int Width, int Height);

/// <summary>One tile-bank entry in <see cref="PixelArtInfoDto"/> with its effective size.</summary>
public sealed record PixelArtTileSummaryDto(string Id, int Width, int Height);

/// <summary>Tilemap dimensions and placement count in <see cref="PixelArtInfoDto"/>.</summary>
public sealed record PixelArtTilemapSummaryDto(int Cols, int Rows, int PlacementCount);

/// <summary>
/// One animation clip in <see cref="PixelArtInfoDto"/>: range/frames mode,
/// expanded frame count, timing (fps or frameMs), and loop mode.
/// </summary>
public sealed record PixelArtAnimationSummaryDto(
    string Name,
    string Mode,
    int FrameCount,
    double? Fps,
    int? FrameMs,
    string? Loop);

/// <summary>
/// Compact structural summary of one <c>pixelgrid.v1</c> document
/// (<c>pixelart.info</c>, also returned by every patch command so agents do
/// not need a second round-trip). <see cref="Errors"/> is the document's
/// current validation state: empty means valid.
/// </summary>
public sealed record PixelArtInfoDto(
    string Path,
    string Name,
    string Format,
    int CellWidth,
    int CellHeight,
    int[]? GridSize,
    string PaletteNote,
    IReadOnlyList<PixelArtPaletteEntryDto> Palette,
    IReadOnlyList<PixelArtCellSummaryDto> Cells,
    IReadOnlyList<PixelArtTileSummaryDto> Tiles,
    PixelArtTilemapSummaryDto? Tilemap,
    IReadOnlyList<PixelArtAnimationSummaryDto> Animations,
    IReadOnlyList<PixelGridError> Errors);

/// <summary>
/// Result of one <c>pixelart.patch*</c> command. <see cref="Ok"/> is false
/// only when the mutation itself was rejected (nothing written, no event);
/// <see cref="Errors"/> then carries the structured mutation errors. On
/// success <see cref="Info"/> is the re-validated structural summary of the
/// saved document and <see cref="Errors"/> any remaining validation errors
/// elsewhere in the document (surfaced without rolling the patch back).
/// </summary>
public sealed record PixelArtPatchResultDto(
    bool Ok,
    string? Path,
    PixelArtInfoDto? Info,
    IReadOnlyList<PixelGridError> Errors);
