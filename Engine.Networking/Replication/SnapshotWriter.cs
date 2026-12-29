using System;
using System.Text;
using Microsoft.Xna.Framework;

namespace Engine.Networking.Replication;

/// <summary>
/// Compact binary writer for replication packets. See
/// <see cref="ReplicationProtocol"/> for the exact encoding of each primitive
/// (endianness, varints, the Q16.16 fixed-point vector quantization). One
/// writer instance can be reused per tick via <see cref="Reset"/> to keep the
/// backing buffer allocated.
/// </summary>
public sealed class SnapshotWriter
{
    private byte[] _buffer = new byte[512];
    private int _count;

    /// <summary>Number of valid bytes currently in the buffer.</summary>
    public int Length => _count;

    /// <summary>Clears the written bytes; the backing buffer is kept.</summary>
    public void Reset() => _count = 0;

    /// <summary>A copy of the written bytes.</summary>
    public byte[] ToArray()
    {
        var result = new byte[_count];
        Array.Copy(_buffer, result, _count);
        return result;
    }

    /// <summary>The written bytes as a segment over the (reusable) backing buffer.</summary>
    public ArraySegment<byte> Segment => new(_buffer, 0, _count);

    private void Ensure(int extra)
    {
        if(_count + extra <= _buffer.Length)
            return;

        int next = _buffer.Length * 2;
        while(next < _count + extra)
            next *= 2;

        var grown = new byte[next];
        Array.Copy(_buffer, grown, _count);
        _buffer = grown;
    }

    public void WriteByte(byte value)
    {
        Ensure(1);
        _buffer[_count++] = value;
    }

    /// <summary>Writes an unsigned LEB128 varint (1–5 bytes).</summary>
    public void WriteVarint(uint value)
    {
        Ensure(5);
        while(value >= 0x80u)
        {
            _buffer[_count++] = (byte)((value & 0x7Fu) | 0x80u);
            value >>= 7;
        }
        _buffer[_count++] = (byte)value;
    }

    /// <summary>
    /// Writes a varint padded to exactly <paramref name="width"/> bytes so the
    /// slot can be patched in place later (see <see cref="PatchVarintFixed"/>).
    /// Encodes 0..2^(7*width)-1.
    /// </summary>
    public void WriteVarintFixed(uint value, int width)
    {
        Ensure(width);
        for(int i = 0; i < width; i++)
        {
            bool last = i == width - 1;
            byte chunk = (byte)(value & 0x7Fu);
            value >>= 7;
            _buffer[_count++] = last ? chunk : (byte)(chunk | 0x80u);
        }
    }

    /// <summary>Overwrites a varint slot previously written with the same width.</summary>
    public void PatchVarintFixed(int index, uint value, int width)
    {
        if(index + width > _count)
            throw new ArgumentOutOfRangeException(nameof(index), "Patch target lies outside the written bytes.");
        for(int i = 0; i < width; i++)
        {
            bool last = i == width - 1;
            byte chunk = (byte)(value & 0x7Fu);
            value >>= 7;
            _buffer[index + i] = last ? chunk : (byte)(chunk | 0x80u);
        }
    }

    /// <summary>Overwrites one already-written byte (varint patching).</summary>
    public void OverwriteByte(int index, byte value)
    {
        if(index >= _count)
            throw new ArgumentOutOfRangeException(nameof(index), "Patch target lies outside the written bytes.");
        _buffer[index] = value;
    }

    /// <summary>Rolls the write position back to an earlier point (used to drop an object entry that produced no bytes).</summary>
    public void RewindTo(int position)
    {
        if(position < 0 || position > _count)
            throw new ArgumentOutOfRangeException(nameof(position));
        _count = position;
    }

    public void WriteBool(bool value) => WriteByte(value ? (byte)1 : (byte)0);

    /// <summary>Writes a raw little-endian IEEE-754 float32.</summary>
    public void WriteFloat32(float value)
    {
        Ensure(4);
        uint bits = BitConverter.SingleToUInt32Bits(value);
        _buffer[_count] = (byte)bits;
        _buffer[_count + 1] = (byte)(bits >> 8);
        _buffer[_count + 2] = (byte)(bits >> 16);
        _buffer[_count + 3] = (byte)(bits >> 24);
        _count += 4;
    }

    /// <summary>Writes a raw little-endian IEEE-754 float64.</summary>
    public void WriteFloat64(double value)
    {
        Ensure(8);
        ulong bits = BitConverter.DoubleToUInt64Bits(value);
        for(int i = 0; i < 8; i++)
            _buffer[_count + i] = (byte)(bits >> (i * 8));
        _count += 8;
    }

    /// <summary>Writes a signed int32 as zigzag + varint (compact for small magnitudes).</summary>
    public void WriteInt32(int value)
    {
        // Zigzag: (n << 1) ^ (n >> 31) maps -1→1, 1→2, -2→3 … onto uints.
        uint zigzag = ((uint)value << 1) ^ (uint)(value >> 31);
        WriteVarint(zigzag);
    }

    /// <summary>
    /// Quantizes a float into the Q16.16 fixed-point encoding (clamped into
    /// <see cref="ReplicationProtocol.FixedPointMin"/>..<see cref="ReplicationProtocol.FixedPointMax"/>),
    /// written as a little-endian int32.
    /// </summary>
    public void WriteFixedPoint(float value)
    {
        float scaled = Math.Clamp(value, ReplicationProtocol.FixedPointMin, ReplicationProtocol.FixedPointMax)
                       * ReplicationProtocol.FixedPointScale;
        int quantized = (int)MathF.Round(scaled);
        Ensure(4);
        _buffer[_count] = (byte)quantized;
        _buffer[_count + 1] = (byte)(quantized >> 8);
        _buffer[_count + 2] = (byte)(quantized >> 16);
        _buffer[_count + 3] = (byte)(quantized >> 24);
        _count += 4;
    }

    /// <summary>Writes a uvarint byte length followed by UTF-8 bytes.</summary>
    public void WriteString(string? value)
    {
        if(value == null)
        {
            WriteVarint(0);
            return;
        }

        int byteCount = Encoding.UTF8.GetByteCount(value);
        WriteVarint((uint)byteCount);
        Ensure(byteCount);
        Encoding.UTF8.GetBytes(value, 0, value.Length, _buffer, _count);
        _count += byteCount;
    }

    /// <summary>Writes both axes quantized to Q16.16 (8 bytes).</summary>
    public void WriteVector2(Vector2 value)
    {
        WriteFixedPoint(value.X);
        WriteFixedPoint(value.Y);
    }

    /// <summary>Writes all three axes quantized to Q16.16 (12 bytes).</summary>
    public void WriteVector3(Vector3 value)
    {
        WriteFixedPoint(value.X);
        WriteFixedPoint(value.Y);
        WriteFixedPoint(value.Z);
    }

    /// <summary>Writes all four axes quantized to Q16.16 (16 bytes).</summary>
    public void WriteVector4(Vector4 value)
    {
        WriteFixedPoint(value.X);
        WriteFixedPoint(value.Y);
        WriteFixedPoint(value.Z);
        WriteFixedPoint(value.W);
    }

    /// <summary>Writes a color as 4 raw bytes (R, G, B, A).</summary>
    public void WriteColor(Color value)
    {
        Ensure(4);
        _buffer[_count] = value.R;
        _buffer[_count + 1] = value.G;
        _buffer[_count + 2] = value.B;
        _buffer[_count + 3] = value.A;
        _count += 4;
    }
}
