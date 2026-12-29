using System.Text;

namespace Engine.Networking.Discovery;

/// <summary>
/// Shared constants and wire format for LAN discovery. Payloads are versioned
/// and prefixed with an engine-specific magic so unrelated UDP traffic on the
/// discovery port is ignored.
/// </summary>
public static class DiscoveryProtocol
{
    /// <summary>Default UDP port browsers listen on and beacons announce to.</summary>
    public const int DefaultPort = 47777;

    /// <summary>Current announce payload version.</summary>
    public const byte Version = 1;

    /// <summary>How often a beacon re-announces while running.</summary>
    public static readonly TimeSpan DefaultBeaconInterval = TimeSpan.FromSeconds(2);

    /// <summary>How long a browser keeps an entry without a refresh.</summary>
    public static readonly TimeSpan DefaultEntryLifetime = TimeSpan.FromSeconds(6);

    internal static readonly byte[] Magic = Encoding.ASCII.GetBytes("T2DS");

    internal const int MagicLength = 4;
    internal const int MaxGameNameBytes = 128;
    internal const int MaxHostNameBytes = 64;

    internal const int MaxPacketBytes =
        MagicLength + 1 + 1 + MaxGameNameBytes + 1 + MaxHostNameBytes + 2 + 2;
}

/// <summary>Host announcement carried inside a discovery datagram.</summary>
public sealed record DiscoveryAnnounce(
    string GameName,
    string HostPlayerName,
    int PlayerCount,
    int GamePort);

/// <summary>An active host as seen by a <see cref="DiscoveryBrowser"/>.</summary>
/// <param name="Endpoint">Source UDP endpoint of the beacon (the dedupe key).</param>
public sealed record DiscoveryEntry(
    System.Net.IPEndPoint Endpoint,
    string GameName,
    string HostPlayerName,
    int PlayerCount,
    int GamePort,
    DateTime LastSeenUtc);

internal static class DiscoveryPacketCodec
{
    public static byte[] Encode(DiscoveryAnnounce announce)
    {
        using var stream = new MemoryStream(DiscoveryProtocol.MaxPacketBytes);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(DiscoveryProtocol.Magic);
        writer.Write(DiscoveryProtocol.Version);
        WriteString(writer, announce.GameName, DiscoveryProtocol.MaxGameNameBytes);
        WriteString(writer, announce.HostPlayerName, DiscoveryProtocol.MaxHostNameBytes);
        writer.Write((ushort)Math.Clamp(announce.PlayerCount, 0, ushort.MaxValue));
        writer.Write((ushort)Math.Clamp(announce.GamePort, 0, ushort.MaxValue));
        writer.Flush();
        return stream.ToArray();
    }

    public static bool TryDecode(ReadOnlySpan<byte> data, out DiscoveryAnnounce announce)
    {
        announce = null!;

        if (data.Length < DiscoveryProtocol.MagicLength + 1 + 1 + 1 + 2 + 2 ||
            data.Length > DiscoveryProtocol.MaxPacketBytes)
        {
            return false;
        }

        if (!data[..DiscoveryProtocol.MagicLength].SequenceEqual(DiscoveryProtocol.Magic))
            return false;

        int offset = DiscoveryProtocol.MagicLength;
        if (data[offset++] != DiscoveryProtocol.Version)
            return false;

        if (!TryReadString(data, ref offset, DiscoveryProtocol.MaxGameNameBytes, out string gameName))
            return false;
        if (!TryReadString(data, ref offset, DiscoveryProtocol.MaxHostNameBytes, out string hostName))
            return false;

        if (offset + 4 != data.Length)
            return false;

        int playerCount = data[offset] | (data[offset + 1] << 8);
        int gamePort = data[offset + 2] | (data[offset + 3] << 8);
        if (gamePort == 0)
            return false;

        announce = new DiscoveryAnnounce(gameName, hostName, playerCount, gamePort);
        return true;
    }

    private static void WriteString(BinaryWriter writer, string? value, int maxBytes)
    {
        byte[] bytes = EncodeTrimmed(value, maxBytes);
        writer.Write((byte)bytes.Length);
        writer.Write(bytes);
    }

    private static byte[] EncodeTrimmed(string? value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value))
            return Array.Empty<byte>();

        byte[] bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length <= maxBytes)
            return bytes;

        // Cut on a codepoint boundary so the receiver never sees a split sequence.
        int cut = maxBytes;
        int seqStart = cut;
        while (seqStart > 0 && (bytes[seqStart] & 0xC0) == 0x80)
            seqStart--;

        int seqLength = Utf8SequenceLength(bytes[seqStart]);
        if (seqStart + seqLength > cut)
            cut = seqStart;

        byte[] trimmed = new byte[cut];
        Array.Copy(bytes, trimmed, cut);
        return trimmed;
    }

    private static int Utf8SequenceLength(byte leadByte)
    {
        if ((leadByte & 0x80) == 0) return 1;
        if ((leadByte & 0xE0) == 0xC0) return 2;
        if ((leadByte & 0xF0) == 0xE0) return 3;
        return 4;
    }

    private static bool TryReadString(ReadOnlySpan<byte> data, ref int offset, int maxBytes, out string value)
    {
        value = string.Empty;
        if (offset >= data.Length)
            return false;

        int length = data[offset++];
        if (length > maxBytes || offset + length > data.Length)
            return false;

        value = Encoding.UTF8.GetString(data.Slice(offset, length));
        offset += length;
        return true;
    }
}
