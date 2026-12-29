using System;
using Microsoft.Xna.Framework;

namespace Engine.Networking.Replication;

/// <summary>
/// Reader for replication packets written by <see cref="SnapshotWriter"/>
/// (encodings per <see cref="ReplicationProtocol"/>). Every read is bounds
/// checked and reported as a <c>false</c> return instead of throwing, so a
/// truncated or hostile payload can never crash the game loop — the caller
/// (NetworkComponentSystem.HandleSnapshotBytes) discards the packet.
/// </summary>
public sealed class SnapshotReader
{
    private readonly byte[] _data;
    private readonly int _length;
    private int _position;

    public SnapshotReader(byte[] data)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _length = data.Length;
    }

    /// <summary>Bytes consumed so far.</summary>
    public int Position => _position;

    /// <summary>True while unread bytes remain.</summary>
    public bool HasRemaining => _position < _length;

    private bool TryTake(int count)
    {
        if(_length - _position < count)
            return false;
        return true;
    }

    public bool TryReadByte(out byte value)
    {
        value = 0;
        if(!TryTake(1))
            return false;
        value = _data[_position++];
        return true;
    }

    /// <summary>Reads an unsigned LEB128 varint (at most 5 bytes).</summary>
    public bool TryReadVarint(out uint value)
    {
        value = 0;
        int shift = 0;
        for(int i = 0; i < 5; i++)
        {
            if(!TryReadByte(out byte b))
                return false;
            value |= (uint)(b & 0x7F) << shift;
            if((b & 0x80u) == 0)
                return true;
            shift += 7;
        }
        // A 6th continuation byte means the sender wrote a >32-bit varint.
        return false;
    }

    public bool TryReadBool(out bool value)
    {
        value = false;
        if(!TryReadByte(out byte b))
            return false;
        value = b != 0;
        return true;
    }

    /// <summary>Reads a raw little-endian IEEE-754 float32.</summary>
    public bool TryReadFloat32(out float value)
    {
        value = 0f;
        if(!TryTake(4))
            return false;
        uint bits = (uint)(_data[_position]
                          | (_data[_position + 1] << 8)
                          | (_data[_position + 2] << 16)
                          | (_data[_position + 3] << 24));
        _position += 4;
        value = BitConverter.UInt32BitsToSingle(bits);
        return true;
    }

    /// <summary>Reads a raw little-endian IEEE-754 float64.</summary>
    public bool TryReadFloat64(out double value)
    {
        value = 0d;
        if(!TryTake(8))
            return false;
        ulong bits = 0;
        for(int i = 0; i < 8; i++)
            bits |= (ulong)_data[_position + i] << (i * 8);
        _position += 8;
        value = BitConverter.UInt64BitsToDouble(bits);
        return true;
    }

    /// <summary>Reads a zigzag + varint encoded signed int32.</summary>
    public bool TryReadInt32(out int value)
    {
        value = 0;
        if(!TryReadVarint(out uint zigzag))
            return false;
        value = (int)(zigzag >> 1) ^ -(int)(zigzag & 1u);
        return true;
    }

    /// <summary>
    /// Reads a Q16.16 fixed-point value back into a float (inverse of
    /// <see cref="SnapshotWriter.WriteFixedPoint"/>).
    /// </summary>
    public bool TryReadFixedPoint(out float value)
    {
        value = 0f;
        if(!TryTake(4))
            return false;
        int quantized = _data[_position]
                        | (_data[_position + 1] << 8)
                        | (_data[_position + 2] << 16)
                        | (_data[_position + 3] << 24);
        _position += 4;
        value = quantized / ReplicationProtocol.FixedPointScale;
        return true;
    }

    /// <summary>Reads a uvarint-length UTF-8 string (null-safe; never allocates more than the packet holds).</summary>
    public bool TryReadString(out string? value)
    {
        value = null;
        if(!TryReadVarint(out uint byteCount))
            return false;
        if(byteCount > (uint)(_length - _position))
            return false;
        value = Encoding_Utf8.GetString(_data, _position, (int)byteCount);
        _position += (int)byteCount;
        return true;
    }

    private static readonly System.Text.Encoding Encoding_Utf8 = System.Text.Encoding.UTF8;

    public bool TryReadVector2(out Vector2 value)
    {
        value = default;
        if(!TryReadFixedPoint(out float x) || !TryReadFixedPoint(out float y))
            return false;
        value = new Vector2(x, y);
        return true;
    }

    public bool TryReadVector3(out Vector3 value)
    {
        value = default;
        if(!TryReadFixedPoint(out float x) || !TryReadFixedPoint(out float y) || !TryReadFixedPoint(out float z))
            return false;
        value = new Vector3(x, y, z);
        return true;
    }

    public bool TryReadVector4(out Vector4 value)
    {
        value = default;
        if(!TryReadFixedPoint(out float x) || !TryReadFixedPoint(out float y)
           || !TryReadFixedPoint(out float z) || !TryReadFixedPoint(out float w))
            return false;
        value = new Vector4(x, y, z, w);
        return true;
    }

    public bool TryReadColor(out Color value)
    {
        value = default;
        if(!TryTake(4))
            return false;
        value = new Color(_data[_position], _data[_position + 1], _data[_position + 2], _data[_position + 3]);
        _position += 4;
        return true;
    }
}
