using System.Text.Json;
using System.Text.Json.Serialization;

namespace T2D.PixelGrid;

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
