using System;
using System.Buffers.Binary;
using System.IO;

namespace Engine.Tests;

/// <summary>
/// Minimal PNG codec for the pixel-golden harness: writes uncompressed
/// ("stored") PNG files and reads back only that same self-generated format.
/// No external image dependency is needed for the goldens this way — the files
/// are real PNGs (RGBA8, no interlace) that any viewer can open, while the
/// reader only has to undo zlib stored blocks and filter byte 0.
/// </summary>
internal static class PngStoreCodec
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static void Write(string path, int width, int height, ReadOnlySpan<byte> rgba)
    {
        if(rgba.Length != width * height * 4)
            throw new ArgumentException($"Expected {width * height * 4} RGBA bytes, got {rgba.Length}.", nameof(rgba));

        // Scanlines with filter byte 0 (None) — the payload of every IDAT block.
        var scanlines = new byte[height * (1 + width * 4)];
        for(var y = 0; y < height; y++)
        {
            scanlines[y * (1 + width * 4)] = 0; // filter: None
            rgba.Slice(y * width * 4, width * 4)
                .CopyTo(scanlines.AsSpan(y * (1 + width * 4) + 1));
        }

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        stream.Write(Signature);
        WriteChunk(stream, "IHDR", ChunkData(width, height));
        WriteChunk(stream, "IDAT", ZlibStored(scanlines));
        WriteChunk(stream, "IEND", ReadOnlySpan<byte>.Empty);
    }

    public static (int Width, int Height, byte[] Rgba) Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        var signature = new byte[Signature.Length];
        if(stream.Read(signature) != signature.Length || !signature.AsSpan().SequenceEqual(Signature))
            throw new InvalidDataException($"'{path}' is not a PNG file.");

        int width = 0, height = 0;
        var idat = new MemoryStream();

        while(true)
        {
            var header = new byte[8];
            if(stream.Read(header) != header.Length)
                throw new InvalidDataException($"'{path}': truncated chunk header.");

            var length = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = System.Text.Encoding.ASCII.GetString(header, 4, 4);
            var data = new byte[length];
            if(stream.Read(data) != data.Length)
                throw new InvalidDataException($"'{path}': truncated chunk data.");

            var crc = new byte[4];
            if(stream.Read(crc) != crc.Length)
                throw new InvalidDataException($"'{path}': truncated chunk CRC.");

            if(type == "IHDR")
            {
                // Byte 8..: bit depth, color type, compression, filter, interlace.
                if(data.Length < 13 || data[8] != 8 || data[9] != 6 || data[10] != 0
                    || data[11] != 0 || data[12] != 0)
                    throw new InvalidDataException(
                        $"'{path}': expected 8-bit RGBA, no interlace (golden written by {nameof(PngStoreCodec)}).");

                width = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(0, 4));
                height = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(4, 4));
            }
            else if(type == "IDAT")
            {
                idat.Write(data);
            }
            else if(type == "IEND")
            {
                break;
            }
        }

        if(width <= 0 || height <= 0)
            throw new InvalidDataException($"'{path}': missing or invalid IHDR.");

        var scanlines = ZlibStoredUnwrap(idat.ToArray(), path);
        var stride = 1 + width * 4;
        if(scanlines.Length != height * stride)
            throw new InvalidDataException($"'{path}': expected {height * stride} scanline bytes, got {scanlines.Length}.");

        var rgba = new byte[width * height * 4];
        for(var y = 0; y < height; y++)
        {
            if(scanlines[y * stride] != 0)
                throw new InvalidDataException($"'{path}': scanline {y} uses unsupported filter {scanlines[y * stride]}.");
            scanlines.AsSpan(y * stride + 1, width * 4).CopyTo(rgba.AsSpan(y * width * 4));
        }

        return (width, height, rgba);
    }

    private static byte[] ChunkData(int width, int height)
    {
        var data = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(data, width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), height);
        data[8] = 8;  // bit depth
        data[9] = 6;  // color type: RGBA
        data[10] = 0; // compression: deflate
        data[11] = 0; // filter
        data[12] = 0; // no interlace
        return data;
    }

    /// <summary>Wraps scanlines in a zlib stream whose deflate payload is stored blocks only.</summary>
    private static byte[] ZlibStored(byte[] raw)
    {
        // 0x78 0x01: CM=8 deflate, level 1 — (0x78<<8|0x01) % 31 == 0.
        using var outStream = new MemoryStream();
        outStream.WriteByte(0x78);
        outStream.WriteByte(0x01);

        var offset = 0;
        while(true)
        {
            var remaining = raw.Length - offset;
            var blockLength = Math.Min(remaining, 65535);
            var isFinal = offset + blockLength >= raw.Length ? (byte)1 : (byte)0;

            outStream.WriteByte(isFinal);
            outStream.WriteByte((byte)(blockLength & 0xFF));
            outStream.WriteByte((byte)(blockLength >> 8));
            outStream.WriteByte((byte)(~blockLength & 0xFF));
            outStream.WriteByte((byte)((~blockLength >> 8) & 0xFF));
            outStream.Write(raw, offset, blockLength);

            offset += blockLength;
            if(isFinal == 1)
                break;
        }

        var adler = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(adler, Adler32(raw));
        outStream.Write(adler);
        return outStream.ToArray();
    }

    /// <summary>Unwraps a zlib stream that only contains stored blocks (self-generated goldens).</summary>
    private static byte[] ZlibStoredUnwrap(byte[] zlib, string path)
    {
        if(zlib.Length < 6 || zlib[0] != 0x78)
            throw new InvalidDataException($"'{path}': IDAT is not a zlib stream written by {nameof(PngStoreCodec)}.");

        using var inStream = new MemoryStream(zlib);
        inStream.Position = 2; // zlib header
        using var outStream = new MemoryStream();

        while(true)
        {
            int header = inStream.ReadByte();
            if(header < 0)
                throw new InvalidDataException($"'{path}': truncated deflate stream.");

            var isFinal = (header & 0x01) != 0;
            var blockType = (header >> 1) & 0x03;
            if(blockType != 0)
                throw new InvalidDataException(
                    $"'{path}': IDAT contains non-stored deflate blocks (only {nameof(PngStoreCodec)} output is readable).");

            var lenBytes = new byte[4];
            if(inStream.Read(lenBytes) != lenBytes.Length)
                throw new InvalidDataException($"'{path}': truncated stored block header.");

            var len = BinaryPrimitives.ReadUInt16LittleEndian(lenBytes);
            var nlen = BinaryPrimitives.ReadUInt16LittleEndian(lenBytes.AsSpan(2));
            if((ushort)(~len) != nlen)
                throw new InvalidDataException($"'{path}': stored block length check failed.");

            var block = new byte[len];
            if(inStream.Read(block) != len)
                throw new InvalidDataException($"'{path}': truncated stored block.");

            outStream.Write(block);
            if(isFinal)
                break;
        }

        var raw = outStream.ToArray();
        var adlerBytes = new byte[4];
        inStream.Position = inStream.Length - 4;
        if(inStream.Read(adlerBytes) != adlerBytes.Length)
            throw new InvalidDataException($"'{path}': missing adler32 trailer.");

        var expected = BinaryPrimitives.ReadUInt32BigEndian(adlerBytes);
        if(Adler32(raw) != expected)
            throw new InvalidDataException($"'{path}': adler32 mismatch.");

        return raw;
    }

    private static uint Adler32(byte[] data)
    {
        const uint mod = 65521;
        uint a = 1, b = 0;
        foreach(var value in data)
        {
            a = (a + value) % mod;
            b = (b + a) % mod;
        }
        return (b << 16) | a;
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        var header = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)data.Length);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(header.AsSpan(4));
        stream.Write(header);

        stream.Write(data);

        var crcInput = new byte[4 + data.Length];
        header.AsSpan(4, 4).CopyTo(crcInput);
        data.CopyTo(crcInput.AsSpan(4));
        var crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(crcInput));
        stream.Write(crc);
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach(var value in data)
        {
            crc ^= value;
            for(var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0u);
        }
        return ~crc;
    }
}
