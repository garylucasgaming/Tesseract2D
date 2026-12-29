using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using LiteNetLib.Layers;

namespace Engine.Networking.Transport;

/// <summary>
/// LiteNetLib packet layer implementing XTEA block encryption over the raw UDP datagram.
/// This is the 2.x mechanism for packet encryption: a <see cref="PacketLayerBase"/> handed
/// to the <c>NetManager</c> constructor (LiteNetLib 2.1.5 has no built-in XTEA class — the
/// historical official sample used exactly this layer interface).
/// </summary>
/// <remarks>
/// <para>
/// Both host and client must be constructed with the <b>same</b> key or the connection
/// cannot be established: the layer encrypts the entire datagram (LiteNetLib's header
/// included) in place, and LiteNetLib parses its header only after the layer has
/// decrypted it.
/// </para>
/// <para>
/// <b>Wire format:</b> the plaintext is padded with 1–8 bytes (each padding byte holds the
/// padding length) up to a multiple of the 8-byte XTEA block size, then every block is
/// encrypted independently (XTEA, 32 cycles, 128-bit key). Max growth is exactly one
/// block, which is what <see cref="PacketLayerBase.ExtraPacketSizeForLayer"/> reserves and
/// what LiteNetLib subtracts from the MTU for us. On receive the blocks are decrypted, the
/// padding byte is validated, and the plaintext length is written back via the
/// <c>length</c> parameter — LiteNetLib drops a packet whose size becomes 0, so a wrong
/// key (or a corrupted datagram) surfaces as a dropped packet, not as a crash.
/// </para>
/// <para>
/// Stateless apart from the read-only key, so it is safe to be called concurrently from
/// LiteNetLib's socket/logic threads.
/// </para>
/// </remarks>
public sealed class XteaPacketLayer : PacketLayerBase
{
    private const int KeySize = 16;
    private const int BlockSize = 8;
    private const int Cycles = 32;
    private const uint Delta = 0x9E3779B9;

    private readonly uint[] _key = new uint[4];

    /// <summary>Creates the layer without a key yet; call <see cref="SetKey"/> before use.</summary>
    public XteaPacketLayer()
        : base(BlockSize)
    {
    }

    /// <summary>Creates the layer with a raw 128-bit XTEA key (exactly 16 bytes).</summary>
    public XteaPacketLayer(byte[] key)
        : this()
    {
        SetKey(key);
    }

    /// <summary>
    /// Derives a 128-bit XTEA key from a shared secret string (SHA-256, truncated to
    /// 16 bytes). Deterministic, so both sides get the same key from the same secret.
    /// </summary>
    public static byte[] KeyFromString(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return hash.AsSpan(0, KeySize).ToArray();
    }

    /// <summary>Sets (or replaces) the raw 128-bit XTEA key. Both sides must use the same key.</summary>
    public void SetKey(byte[] key)
    {
        if (key is null || key.Length != KeySize)
            throw new ArgumentException($"XTEA key must be exactly {KeySize} bytes.", nameof(key));
        for (int i = 0; i < 4; i++)
            _key[i] = BinaryPrimitives.ReadUInt32LittleEndian(key.AsSpan(i * 4, 4));
    }

    /// <inheritdoc/>
    public override void ProcessInboundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int length)
    {
        if (length <= 0 || length % BlockSize != 0)
        {
            length = 0;
            return;
        }

        DecryptBlocks(data, length);

        // Padding length was written into every padding byte — the last byte of the
        // ciphertext is therefore also the last plaintext byte.
        int pad = data[length - 1];
        if (pad < 1 || pad > BlockSize)
        {
            length = 0;
            return;
        }

        length -= pad;
    }

    /// <inheritdoc/>
    public override void ProcessOutBoundPacket(ref IPEndPoint endPoint, ref byte[] data, ref int offset, ref int length)
    {
        if (length <= 0)
            return;

        int pad = BlockSize - length % BlockSize;
        int paddedLength = length + pad;
        for (int i = length; i < paddedLength; i++)
            data[offset + i] = (byte)pad;

        EncryptBlocks(data, offset, paddedLength);
        length = paddedLength;
    }

    private void EncryptBlocks(byte[] data, int offset, int length)
    {
        for (int blockStart = offset; blockStart < offset + length; blockStart += BlockSize)
        {
            uint v0 = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(blockStart, 4));
            uint v1 = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(blockStart + 4, 4));

            uint sum = 0;
            for (int i = 0; i < Cycles; i++)
            {
                sum = unchecked(sum + Delta);
                v0 = unchecked(v0 + (((v1 << 4) + _key[0]) ^ (v1 + sum) ^ ((v1 >> 5) + _key[1])));
                v1 = unchecked(v1 + (((v0 << 4) + _key[2]) ^ (v0 + sum) ^ ((v0 >> 5) + _key[3])));
            }

            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(blockStart, 4), v0);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(blockStart + 4, 4), v1);
        }
    }

    private void DecryptBlocks(byte[] data, int length)
    {
        for (int blockStart = 0; blockStart < length; blockStart += BlockSize)
        {
            uint v0 = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(blockStart, 4));
            uint v1 = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(blockStart + 4, 4));

            // XTEA arithmetic intentionally wraps modulo 2^32; the project builds in
            // checked mode, so the wrap is marked here explicitly.
            uint sum = unchecked(Delta * Cycles);
            for (int i = 0; i < Cycles; i++)
            {
                v1 -= ((v0 << 4) + _key[2]) ^ (v0 + sum) ^ ((v0 >> 5) + _key[3]);
                v0 -= ((v1 << 4) + _key[0]) ^ (v1 + sum) ^ ((v1 >> 5) + _key[1]);
                sum = unchecked(sum - Delta);
            }

            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(blockStart, 4), v0);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(blockStart + 4, 4), v1);
        }
    }
}
