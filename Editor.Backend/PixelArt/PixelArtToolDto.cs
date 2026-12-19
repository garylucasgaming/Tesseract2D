using System.Text.Json;
using System.Text.Json.Serialization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Editor.Backend.PixelArt;

/// <summary>
/// One palette entry: a single-character token mapped to a <c>#RRGGBB</c> hex
/// color, or <see cref="Hex">Hex: null</see> for transparent. Stored as a
/// non-nullable struct so the YAML serializer always emits the entry (null
/// <see cref="Hex"/> means transparent and must never be dropped) and the JSON
/// bridge serializes it as the plain hex string or <c>null</c>.
/// </summary>
[JsonConverter(typeof(PixelPaletteColorJsonConverter))]
public struct PixelPaletteColor
{
    /// <summary><c>#RRGGBB</c> hex string; <c>null</c> means transparent.</summary>
    public string? Hex;

    public readonly bool IsTransparent => Hex is null;
}

/// <summary>JSON bridge shape for <see cref="PixelPaletteColor"/>: the hex string or JSON null for transparent.</summary>
public sealed class PixelPaletteColorJsonConverter : JsonConverter<PixelPaletteColor>
{
    public override PixelPaletteColor Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return default;
        }

        var hex = reader.GetString();
        return new PixelPaletteColor { Hex = hex };
    }

    public override void Write(Utf8JsonWriter writer, PixelPaletteColor value, JsonSerializerOptions options)
    {
        if (value.Hex is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(value.Hex);
        }
    }
}

/// <summary>
/// Canonical <c>pixelgrid.v1</c> document: YAML metadata plus pure ASCII token
/// grids. YamlMember aliases produce the lowercase snake_case keys from the
/// format spec (<c>cell_size</c>, <c>flip_x</c>, <c>frame_ms</c>, ...); the same
/// class is also the camelCase JSON bridge DTO the React editor consumes
/// (cellSize, flipX, frameMs, ...), so the canonical model and the bridge never
/// drift apart. Tile ids are strings that accept either form (<c>id: 0</c> or
/// <c>id: moss_top</c>) — YamlDotNet hands both over as scalar text.
/// </summary>
public sealed class PixelGridDocument
{
    [YamlDotNet.Serialization.YamlMember(Alias = "format")]
    public string Format { get; set; } = PixelGridSerializer.Format;

    [YamlDotNet.Serialization.YamlMember(Alias = "name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>[width, height] in pixels.</summary>
    [YamlDotNet.Serialization.YamlMember(Alias = "cell_size")]
    public int[]? CellSize { get; set; }

    /// <summary>[cols, rows] in cells; optional when <see cref="Cells"/> lists explicit ids.</summary>
    [YamlDotNet.Serialization.YamlMember(Alias = "grid_size")]
    public int[]? GridSize { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "palette")]
    public Dictionary<string, PixelPaletteColor>? Palette { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "tiles")]
    public List<PixelTileDto>? Tiles { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "tilemap")]
    public PixelTilemapDto? Tilemap { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "cells")]
    public List<PixelCellDto>? Cells { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "animations")]
    public Dictionary<string, PixelAnimationDto>? Animations { get; set; }
}

/// <summary>One reusable tile from the tile bank; <see cref="Size"/> defaults to <c>cell_size</c>.</summary>
public sealed class PixelTileDto
{
    [YamlDotNet.Serialization.YamlMember(Alias = "id")]
    public string? Id { get; set; }

    /// <summary>[width, height] in pixels; null = <c>cell_size</c>.</summary>
    [YamlDotNet.Serialization.YamlMember(Alias = "size")]
    public int[]? Size { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "rows")]
    public List<string> Rows { get; set; } = new();
}

/// <summary>One direct cell / sprite frame.</summary>
public sealed class PixelCellDto
{
    [YamlDotNet.Serialization.YamlMember(Alias = "id")]
    public int Id { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "rows")]
    public List<string> Rows { get; set; } = new();
}

/// <summary>Tilemap placements referencing the tile bank.</summary>
public sealed class PixelTilemapDto
{
    [YamlDotNet.Serialization.YamlMember(Alias = "cols")]
    public int Cols { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "rows")]
    public int Rows { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "cells")]
    public List<PixelTilePlacementDto> Cells { get; set; } = new();
}

/// <summary>One tilemap placement; <see cref="Rot90"/> is 0..3 clockwise steps.</summary>
public sealed class PixelTilePlacementDto
{
    [YamlDotNet.Serialization.YamlMember(Alias = "x")]
    public int X { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "y")]
    public int Y { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "tile")]
    public string? Tile { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "flip_x")]
    public bool FlipX { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "flip_y")]
    public bool FlipY { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "rot90")]
    public int Rot90 { get; set; }
}

/// <summary>One animation clip: <see cref="Range"/> OR <see cref="Frames"/>, plus timing and loop mode.</summary>
public sealed class PixelAnimationDto
{
    /// <summary>[startCellId, endCellId] inclusive.</summary>
    [YamlDotNet.Serialization.YamlMember(Alias = "range")]
    public int[]? Range { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "frames")]
    public List<int>? Frames { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "fps")]
    public double? Fps { get; set; }

    [YamlDotNet.Serialization.YamlMember(Alias = "frame_ms")]
    public int? FrameMs { get; set; }

    /// <summary>"loop" | "ping_pong" | "once".</summary>
    [YamlDotNet.Serialization.YamlMember(Alias = "loop")]
    public string? Loop { get; set; }
}

/// <summary>One structured validation error, camelCase-serialized to the frontend.</summary>
public sealed record PixelGridError(
    string Path,
    int? Line,
    int? CellId,
    string? TileId,
    int? RowIndex,
    int? ColIndex,
    string Message);

/// <summary>Thrown by strict loads when a document fails validation.</summary>
public sealed class PixelGridValidationException : Exception
{
    public PixelGridValidationException(IReadOnlyList<PixelGridError> errors)
        : base($"{errors.Count} validation error(s): {errors[0].Message}")
    {
        Errors = errors;
    }

    public IReadOnlyList<PixelGridError> Errors { get; }
}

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
