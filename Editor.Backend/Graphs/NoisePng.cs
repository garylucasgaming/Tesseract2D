using System;
using System.IO;
using System.IO.Compression;

namespace Editor.Backend.Graphs;

/// <summary>
/// Minimal deterministic 8-bit PNG writer (no interlace, filter 0 scanlines).
/// Editor.Backend carries no image dependency and MonoGame cannot encode PNGs
/// headless, so noise previews (grayscale, color type 0) and the EyeDropper
/// screen-capture preview (truecolor, color type 2) end here: scanlines are
/// raw-deflated through <see cref="DeflateStream"/> into a zlib stream (header
/// + adler32 trailer) and wrapped in the standard IHDR/IDAT/IEND chunks.
/// Identical pixels produce byte-identical output on a given runtime, which is
/// the determinism the preview command promises.
/// </summary>
internal static class NoisePng
{
    public static byte[] EncodeGray8(ReadOnlySpan<byte> gray8, int width, int height)
    {
        if (gray8.Length != width * height)
            throw new ArgumentException($"Expected {width * height} gray bytes, got {gray8.Length}.", nameof(gray8));

        return Encode(pixels: gray8, width, height, colorType: 0, stride: width);
    }

    /// <summary>Truecolor variant (color type 2, three interleaved samples) used
    /// by the EyeDropper screen-capture preview.</summary>
    public static byte[] EncodeRgb24(ReadOnlySpan<byte> rgb24, int width, int height)
    {
        if (rgb24.Length != width * height * 3)
            throw new ArgumentException($"Expected {width * height * 3} rgb bytes, got {rgb24.Length}.", nameof(rgb24));

        return Encode(pixels: rgb24, width, height, colorType: 2, stride: width * 3);
    }

    /// <summary>Truecolor + alpha variant (color type 6, four interleaved
    /// samples) used by the pixel-art exports (cells, tilemap composites and
    /// sprite sheets carry transparent pixels).</summary>
    public static byte[] EncodeRgba32(ReadOnlySpan<byte> rgba32, int width, int height)
    {
        if (rgba32.Length != width * height * 4)
            throw new ArgumentException($"Expected {width * height * 4} rgba bytes, got {rgba32.Length}.", nameof(rgba32));

        return Encode(pixels: rgba32, width, height, colorType: 6, stride: width * 4);
    }

    private static byte[] Encode(ReadOnlySpan<byte> pixels, int width, int height, byte colorType, int stride)
    {
        using var output = new MemoryStream();
        output.Write(Signature);

        // IHDR: width, height, bit depth 8, color type 0 (grayscale),
        // compression 0 (deflate), filter 0 (adaptive off), interlace 0.
        Span<byte> header = stackalloc byte[13];
        WriteBigEndian(header, 0, width);
        WriteBigEndian(header, 4, height);
        header[8] = 8;   // bit depth
        header[9] = colorType;
        header[10] = 0;  // compression
        header[11] = 0;  // filter
        header[12] = 0;  // interlace
        WriteChunk(output, "IHDR"u8, header);

        WriteChunk(output, "IDAT"u8, CompressScanlines(pixels, stride, height));
        WriteChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);

        return output.ToArray();
    }

    private static ReadOnlySpan<byte> Signature => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>
    /// Zlib stream of the filter-0 scanlines: two header bytes, raw deflate,
    /// big-endian adler32 checksum.
    /// </summary>
    private static byte[] CompressScanlines(ReadOnlySpan<byte> pixels, int stride, int height)
    {
        // One filter byte (0 = None) per scanline.
        var raw = new byte[(stride + 1) * height];
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * (stride + 1);
            raw[rowStart] = 0;
            pixels.Slice(y * stride, stride).CopyTo(raw.AsSpan(rowStart + 1));
        }

        using var compressed = new MemoryStream();
        {
            using (var deflate = new DeflateStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                deflate.Write(raw);
            }

            var body = compressed.ToArray();
            var zlib = new byte[body.Length + 6];
            zlib[0] = 0x78; // CMF: deflate, 32k window
            zlib[1] = 0x01; // FLG: no dictionary, fastest check bits
            body.CopyTo(zlib, 2);
            WriteBigEndian(zlib, zlib.Length - 4, Adler32(raw));
            return zlib;
        }
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lengthPrefix = stackalloc byte[4];
        WriteBigEndian(lengthPrefix, 0, data.Length);
        output.Write(lengthPrefix);
        output.Write(type);
        output.Write(data);

        Span<byte> crcPrefix = stackalloc byte[4 + data.Length];
        type.CopyTo(crcPrefix);
        data.CopyTo(crcPrefix[4..]);
        WriteBigEndian(lengthPrefix, 0, Crc32(crcPrefix));
        output.Write(lengthPrefix);
    }

    private static void WriteBigEndian(Span<byte> target, int offset, int value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }

    private static void WriteBigEndian(Span<byte> target, int offset, uint value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }

    private static uint Adler32(ReadOnlySpan<byte> data)
    {
        uint a = 1, b = 0;
        foreach (var item in data)
        {
            a = (a + item) % 65521;
            b = (b + a) % 65521;
        }

        return (b << 16) | a;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (var item in data)
            crc = CrcTable[(crc ^ item) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var n = 0; n < 256; n++)
        {
            uint c = (uint)n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }

        return table;
    }
}
