using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using T2D.PixelGrid;

namespace Editor.Backend.PixelArt;

/// <summary>
/// Palette file parsing/serialization for the Lospec-style import/export
/// commands. Accepted text formats: Lospec <c>.hex</c> (one
/// <c>#RRGGBB</c>/<c>RRGGBB</c> per line, <c>#</c>-comments allowed), GIMP
/// <c>.gpl</c> (<c>GIMP Palette</c> header + <c>R G B\tName</c> lines), JASC
/// <c>.pal</c> (<c>JASC-PAL</c> header + <c>R G B</c> lines) and JSON shapes
/// (<c>{ "colors": ["#hex", ...] }</c> or a Lospec <c>colors</c> payload).
/// Duplicate hexes collapse (first appearance order wins); entries are never
/// re-ordered or re-colored.
/// </summary>
public static class PixelArtPaletteIO
{
    /// <summary>Normalized <c>#RRGGBB</c> colors in first-appearance order.</summary>
    public static List<string> ParseText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (trimmed.StartsWith("GIMP Palette", StringComparison.OrdinalIgnoreCase))
        {
            return ParseChannelLines(SkipGimpHeader(trimmed));
        }

        if (trimmed.StartsWith("JASC-PAL", StringComparison.OrdinalIgnoreCase))
        {
            return ParseChannelLines(SkipJascHeader(trimmed));
        }

        if (trimmed.StartsWith("{", StringComparison.Ordinal))
        {
            return ParseJson(trimmed);
        }

        // Default: Lospec .hex — one #RRGGBB/RRGGBB per line, '#' comments.
        return ParseHexLines(trimmed);
    }

    /// <summary>
    /// Parses a Lospec palette-list JSON payload (<c>{ "colors": [...] }</c>).
    /// Kept separate from <see cref="ParseText"/> because the HTTP body arrives
    /// pre-validated as JSON but may carry non-hex noise (e.g. tag arrays).
    /// </summary>
    public static List<string> ParseLospecJson(string json)
        => ParseJson(json);

    /// <summary>Serializes colors to the Lospec <c>.hex</c> format: one hex per line.</summary>
    public static string ToHexFile(IReadOnlyList<string> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        var builder = new StringBuilder();
        foreach (var color in colors)
        {
            builder.AppendLine(color);
        }

        return builder.ToString();
    }

    private static List<string> ParseHexLines(string text)
    {
        var colors = new List<string>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            // Lospec .hex: one "#RRGGBB"/"RRGGBB" token per line, optionally
            // followed by a comment; a line starting with '#' that carries no
            // hex token is a comment.
            var token = line.Split(' ', '\t', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
            if (TryNormalizeHex(token, out var hex))
            {
                AddUnique(colors, hex);
                continue;
            }

            if (line.StartsWith('#'))
            {
                continue;
            }

            throw new InvalidOperationException($"Palette line '{line}' is not a #RRGGBB hex value or # comment.");
        }

        return RequireNonEmpty(colors, "hex");
    }

    private static List<string> ParseChannelLines(IEnumerable<string> lines)
    {
        var colors = new List<string>();
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            // GIMP rows are 'R G B<Tab>Name'; JASC rows are 'R G B'. Names can
            // contain spaces, so channels come from the pre-tab text when a
            // tab exists and from the first whitespace tokens otherwise.
            var head = line.Split('\t')[0];
            var channels = head.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (channels.Length < 3)
            {
                channels = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }

            if (channels.Length < 3
                || !TryParseChannel(channels[0], out var red)
                || !TryParseChannel(channels[1], out var green)
                || !TryParseChannel(channels[2], out var blue))
            {
                throw new InvalidOperationException($"Palette line '{line}' is not a valid 'R G B' channel row.");
            }

            AddUnique(colors, $"#{red:X2}{green:X2}{blue:X2}");
        }

        return RequireNonEmpty(colors.ToList(), "channel");
    }

    /// <summary>
    /// A GIMP palette body: everything after the header line except
    /// <c>Name:</c>/<c>Columns:</c> metadata, comments and blank lines.
    /// </summary>
    private static IEnumerable<string> SkipGimpHeader(string text)
        => text.Split('\n')
            .Skip(1)
            .Where(line => line.Trim().Length > 0 && !IsGimpMetadata(line));

    private static IEnumerable<string> SkipJascHeader(string text)
        // JASC-PAL header: the magic line, then a version line ("0100") and a
        // color-count line before the channel rows.
        => text.Split('\n').Skip(3).Where(line => line.Trim().Length > 0);

    private static bool IsGimpMetadata(string line)
        => line.StartsWith("Name:", StringComparison.OrdinalIgnoreCase)
           || line.StartsWith("Columns:", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseChannel(string text, out int channel)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out channel)
           && channel is >= 0 and <= 255;

    private static List<string> ParseJson(string json)
    {
        List<string> colors;
        try
        {
            using var document = JsonDocument.Parse(json);
            colors = ParseJsonColors(document.RootElement);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"Palette JSON could not be parsed: {exception.Message}", exception);
        }

        return RequireNonEmpty(colors, "json");
    }

    private static List<string> ParseJsonColors(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("colors", out var colorsElement)
            || colorsElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Palette JSON must be an object with a 'colors' array.");
        }

        var colors = new List<string>();
        foreach (var entry in colorsElement.EnumerateArray())
        {
            var raw = entry.ValueKind == JsonValueKind.String
                ? entry.GetString()
                : entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("hex", out var hexElement) && hexElement.ValueKind == JsonValueKind.String
                    ? hexElement.GetString()
                    : null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (!TryNormalizeHex(raw, out var hex))
            {
                throw new InvalidOperationException($"Palette color '{raw}' is not a #RRGGBB or RRGGBB hex value.");
            }

            AddUnique(colors, hex);
        }

        return colors;
    }

    private static List<string> RequireNonEmpty(List<string> colors, string format)
    {
        if (colors.Count == 0)
        {
            throw new InvalidOperationException($"The {format} palette contains no colors.");
        }

        return colors;
    }

    private static void AddUnique(List<string> colors, string hex)
    {
        if (!colors.Contains(hex, StringComparer.OrdinalIgnoreCase))
        {
            colors.Add(hex);
        }
    }

    /// <summary>Accepts <c>#RRGGBB</c>/<c>RRGGBB</c> and emits the canonical <c>#RRGGBB</c> form.</summary>
    public static bool TryNormalizeHex(string? raw, out string hex)
    {
        hex = string.Empty;
        var candidate = raw?.Trim();
        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        if (candidate.StartsWith('#'))
        {
            candidate = candidate[1..];
        }

        if (candidate.Length != 6)
        {
            return false;
        }

        if (!int.TryParse(candidate, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        hex = $"#{value:X6}";
        return true;
    }
}

/// <summary>
/// Strict minimal PNG decode for palette extraction: 8-bit, non-interlaced,
/// color type 0/2/6, all five filter rows, one concatenated IDAT stream.
/// Editor.Backend carries no image dependency, so this mirrors
/// <see cref="NoisePng"/>'s encoder (the tool's own exports round-trip).
/// Anything else (palette color type, bit depths other than 8, interlace,
/// multi-frame compression) is rejected with a clear message rather than
/// mis-decoded.
/// </summary>
public static class PixelArtPngPalette
{
    public static List<string> ExtractUniqueOpaqueColors(byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);

        var (width, height, rgba) = DecodeRgba(png);

        // Fully transparent pixels are skipped; near-transparent pixels are
        // treated as opaque because the palette value still matters.
        var colors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < rgba.Length; index += 4)
        {
            if (rgba[index + 3] == 0)
            {
                continue;
            }

            var hex = $"#{rgba[index]:X2}{rgba[index + 1]:X2}{rgba[index + 2]:X2}";
            if (seen.Add(hex))
            {
                colors.Add(hex);
            }
        }

        if (colors.Count == 0)
        {
            throw new InvalidOperationException("The PNG contains no opaque pixels to sample colors from.");
        }

        return colors;
    }

    internal static (int Width, int Height, byte[] Rgba) DecodeRgba(byte[] png)
    {
        if (png.Length < 8 || !IsSignature(png))
        {
            throw new InvalidOperationException("Palette PNG import failed: the file is not a PNG.");
        }

        var offset = 8;
        var width = 0;
        var height = 0;
        byte colorType = 0;
        var idat = new List<byte>();
        while (offset + 8 <= png.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset, 4));
            if (length < 0 || offset + 12 + length > png.Length)
            {
                throw new InvalidOperationException("Palette PNG import failed: truncated PNG chunk.");
            }

            var type = Encoding.ASCII.GetString(png, offset + 4, 4);
            var data = png.AsSpan(offset + 8, length);
            switch (type)
            {
                case "IHDR":
                    if (length < 13)
                    {
                        throw new InvalidOperationException("Palette PNG import failed: short IHDR.");
                    }

                    width = BinaryPrimitives.ReadInt32BigEndian(data);
                    height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                    if (width <= 0 || height <= 0)
                    {
                        throw new InvalidOperationException("Palette PNG import failed: empty image.");
                    }

                    if (data[8] != 8)
                    {
                        throw new NotSupportedException("Palette PNG import failed: only 8-bit PNGs are supported.");
                    }

                    colorType = data[9];
                    if (colorType is not (0 or 2 or 6))
                    {
                        throw new NotSupportedException($"Palette PNG import failed: PNG color type {colorType} is not supported.");
                    }

                    if (data[12] != 0)
                    {
                        throw new NotSupportedException("Palette PNG import failed: interlaced PNGs are not supported.");
                    }

                    break;
                case "PLTE":
                    throw new NotSupportedException("Palette PNG import failed: indexed (palette) PNGs are not supported.");
                case "IDAT":
                    idat.AddRange(data.ToArray());
                    break;
                case "IEND":
                    offset = png.Length;
                    continue;
            }

            offset += 12 + length;
        }

        if (width == 0 || height == 0)
        {
            throw new InvalidOperationException("Palette PNG import failed: missing IHDR.");
        }

        if (idat.Count == 0)
        {
            throw new InvalidOperationException("Palette PNG import failed: missing IDAT.");
        }

        var channels = colorType switch
        {
            0 => 1,
            2 => 3,
            _ => 4,
        };
        var scanlines = UnfilterZlib(idat.ToArray(), width * channels, height);
        return (width, height, ExpandToRgba(scanlines, width, height, channels));
    }

    private static bool IsSignature(byte[] png)
        => png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47
           && png[4] == 0x0D && png[5] == 0x0A && png[6] == 0x1A && png[7] == 0x0A;

    private static byte[] UnfilterZlib(byte[] zlib, int stride, int height)
    {
        byte[] raw;
        try
        {
            // Zlib wrapper: 2-byte header + adler32 trailer around raw deflate.
            using var input = new MemoryStream(zlib, 2, zlib.Length - 6);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            deflate.CopyTo(output);
            raw = output.ToArray();
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidOperationException($"Palette PNG import failed: bad IDAT stream ({exception.Message}).", exception);
        }

        if (raw.Length < (stride + 1) * height)
        {
            throw new InvalidOperationException("Palette PNG import failed: IDAT decodes to fewer scanlines than IHDR declares.");
        }

        var scanlines = new byte[stride * height];
        for (var row = 0; row < height; row++)
        {
            var filter = raw[row * (stride + 1)];
            if (filter > 4)
            {
                throw new InvalidOperationException($"Palette PNG import failed: unknown scanline filter {filter}.");
            }

            var line = raw.AsSpan(row * (stride + 1) + 1, stride);
            var target = scanlines.AsSpan(row * stride, stride);
            for (var index = 0; index < stride; index++)
            {
                var left = index >= 4 ? target[index - 4] : (byte)0;
                var up = row > 0 ? scanlines[(row - 1) * stride + index] : (byte)0;
                var upLeft = row > 0 && index >= 4 ? scanlines[(row - 1) * stride + index - 4] : (byte)0;
                target[index] = filter switch
                {
                    0 => line[index],
                    1 => (byte)(line[index] + left),
                    2 => (byte)(line[index] + up),
                    3 => (byte)(line[index] + ((left + up) / 2)),
                    _ => Paeth(left, up, upLeft, line[index]),
                };
            }
        }

        return scanlines;
    }

    private static byte Paeth(int left, int up, int upLeft, int delta)
    {
        var predictor = left + up - upLeft;
        var distanceLeft = Math.Abs(predictor - left);
        var distanceUp = Math.Abs(predictor - up);
        var distanceUpLeft = Math.Abs(predictor - upLeft);
        var chosen = distanceLeft <= distanceUp && distanceLeft <= distanceUpLeft
            ? left
            : distanceUp <= distanceUpLeft ? up : upLeft;
        return (byte)(delta + chosen);
    }

    private static byte[] ExpandToRgba(byte[] scanlines, int width, int height, int channels)
    {
        var rgba = new byte[width * height * 4];
        for (var pixel = 0; pixel < width * height; pixel++)
        {
            var source = pixel * channels;
            rgba[pixel * 4] = scanlines[source];
            rgba[pixel * 4 + 1] = channels switch
            {
                1 => scanlines[source], // grayscale: replicate the gray value
                2 => scanlines[source], // gray + alpha
                _ => scanlines[source + 1],
            };
            rgba[pixel * 4 + 2] = channels switch
            {
                1 => scanlines[source],
                2 => scanlines[source],
                _ => scanlines[source + 2],
            };
            rgba[pixel * 4 + 3] = channels switch
            {
                1 => byte.MaxValue,        // grayscale has no alpha
                3 => byte.MaxValue,        // truecolor has no alpha
                _ => scanlines[source + 3],
            };
        }

        return rgba;
    }
}

/// <summary>
/// The single outbound-HTTP seam of the palette import: tests replace
/// <see cref="Fetcher"/> so no network is ever touched. The production fetcher
/// is a plain <see cref="HttpClient"/> with a short timeout (the webview is
/// CSP-blocked, so Lospec requests must be backend-side).
/// </summary>
public static class PixelArtPaletteHttp
{
    private static readonly object Gate = new();
    private static Func<string, Task<string>>? _fetcher;

    public static Func<string, Task<string>> Fetcher
    {
        get
        {
            lock (Gate)
            {
                return _fetcher ??= FetchAsync;
            }
        }
        internal set
        {
            lock (Gate)
            {
                _fetcher = value;
            }
        }
    }

    /// <summary>Restores the production fetcher (tests call this in Dispose).</summary>
    internal static void ResetFetcher()
    {
        lock (Gate)
        {
            _fetcher = null;
        }
    }

    private static readonly HttpClient Client = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static async Task<string> FetchAsync(string url)
    {
        using var response = await Client.GetAsync(url).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Lospec request failed: HTTP {(int)response.StatusCode} {(response.StatusCode)} for '{url}'.");
        }

        return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
    }
}
