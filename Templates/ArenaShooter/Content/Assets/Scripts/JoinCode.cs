#nullable enable
using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Engine.Core.Utilities;

/// <summary>
/// Human-shareable join codes for the ArenaShooter lobby (template-side, no
/// engine dependency). Two payload formats share one unambiguous alphabet,
/// prefix, grouping and forgiving normalizer:
/// <list type="bullet">
/// <item><b>IP mode (v1, unchanged):</b> <c>ARENA-XXXXX-XXXXX-C</c> — 10 data
/// characters pack IPv4 (4 bytes) + UDP port (2 bytes), followed by a
/// checksum character. An optional legacy key tag appends another character
/// (<c>ARENA-XXXXX-XXXXX-C-K</c>), which is only a hash and cannot reconstruct
/// the key.</item>
/// <item><b>NAT punch mode (v2):</b> <c>ARENA-XXXXX-XXXXX-XXXX</c> — a 14-char
/// payload: mode marker <c>P</c>, a 12-character punch key (the hosting
/// session's connection key, which both sides feed to the puncher), and a
/// 1-character checksum over marker+key. The punch server address is NOT in
/// the code — both machines read it from their project manifest.</item>
/// </list>
/// Alphabet (32 chars) drops 0/1/I/O so hand-typed codes survive the usual
/// confusions (L is kept; typed 1/I normalize to the displayed L, while 0/O are
/// rejected because neither exists in the alphabet). Decoding ignores case,
/// whitespace/newlines, missing or extra hyphens, the ARENA- prefix,
/// surrounding punctuation and a leading Code:/Room code: label. IP-mode codes
/// are 11-12 payload characters; punch-mode codes are exactly 14 and start
/// with the marker, so v1 codes keep decoding exactly as before.
/// </summary>
public static class JoinCode
{
    /// <summary>Prefix all encoded codes carry (stripped on decode).</summary>
    public const string Prefix = "ARENA";

    /// <summary>Unambiguous display alphabet: 32 chars, drops 0/1/I/O (L, U, V and W are present).</summary>
    public const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    /// <summary>Separator inserted every five characters for readability.</summary>
    public const char Dash = '-';

    /// <summary>Length of the punch key embedded in a NAT-punch join code.</summary>
    public const int PunchKeyLength = 12;

    /// <summary>Mode marker that starts a NAT-punch payload (unambiguous at 14 chars).</summary>
    public const char PunchModeMarker = 'P';

    private const int DataCharCount = 10;   // 48 payload bits at 5 bits/char
    private const int PayloadBytes = 6;     // IPv4 (4) + port (2)
    private const int MinPayloadLength = DataCharCount + 1; // data + checksum
    private const int MaxLegacyPayloadLength = DataCharCount + 2; // data + checksum + key tag
    private const int PunchPayloadLength = 1 + PunchKeyLength + 1; // marker + key + checksum
    private const int MaxPayloadLength = PunchPayloadLength; // 14

    /// <param name="Address">IPv4 address for IP mode; empty for punch mode.</param>
    /// <param name="Port">UDP port for IP mode; 0 for punch mode.</param>
    /// <param name="HasKeyTag">Legacy IP-mode code carried a 1-char key hash tag.</param>
    /// <param name="ChecksumOk">Whether the trailing checksum character matched.</param>
    /// <param name="IsPunch">True when the code encodes a NAT-punch session key.</param>
    /// <param name="ConnectionKey">The embedded punch key for punch mode; null otherwise.</param>
    public readonly record struct DecodedCode(
        string Address,
        int Port,
        bool HasKeyTag,
        bool ChecksumOk,
        bool IsPunch = false,
        string? ConnectionKey = null);

    /// <summary>Why <see cref="TryDecode"/> rejected an input; <see cref="None"/> is a valid code.</summary>
    public enum DecodeError
    {
        None = 0,
        Empty,
        TooShort,
        TooLong,
        InvalidCharacters,
        InvalidPort,
        ChecksumMismatch,
    }

    /// <summary>
    /// Encodes <paramref name="address"/>:<paramref name="port"/> into a
    /// shareable code. When <paramref name="connectionKey"/> is non-empty a
    /// 1-character hash tag of the key is appended (same side must pass the
    /// same key — the tag only proves the key matches, it never transmits it).
    /// </summary>
    public static string Encode(string address, int port, string? connectionKey = null)
    {
        if(!IPAddress.TryParse((address ?? string.Empty).Trim(), out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException($"JoinCode.Encode needs an IPv4 address, got '{address}'.");
        if(port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));

        Span<byte> payload = stackalloc byte[PayloadBytes];
        ip.GetAddressBytes().AsSpan().CopyTo(payload);
        payload[4] = (byte)(port >> 8);
        payload[5] = (byte)port;

        // 48 bits -> 10 x 5-bit groups (the leading group only carries 3 data bits).
        var chars = new char[DataCharCount];
        var groups = new int[DataCharCount];
        ulong packed = 0;
        for(var i = 0; i < PayloadBytes; i++)
            packed = (packed << 8) | payload[i];
        for(var i = DataCharCount - 1; i >= 0; i--)
        {
            groups[i] = (int)(packed & 31UL);
            chars[i] = Alphabet[groups[i]];
            packed >>= 5;
        }

        var code = $"{Prefix}{Dash}{new string(chars, 0, 5)}{Dash}{new string(chars, 5, 5)}{Dash}{Alphabet[ChecksumOf(groups, connectionKey)]}";
        if(!string.IsNullOrWhiteSpace(connectionKey))
            code += $"{Dash}{Alphabet[KeyTag(connectionKey)]}";
        return code;
    }

    /// <summary>
    /// Generates a fresh random punch key for one hosting session (12 characters
    /// from the unambiguous alphabet, so it can be embedded verbatim in a
    /// punch-mode join code and used as the MultiplayerLauncher connection key /
    /// punch token).
    /// </summary>
    public static string GeneratePunchKey()
    {
        Span<char> chars = stackalloc char[PunchKeyLength];
        for(var i = 0; i < chars.Length; i++)
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars);
    }

    /// <summary>
    /// Encodes a NAT-punch join code: <c>ARENA-XXXXX-XXXXX-XXXX</c> where the
    /// 14-char payload is <c>P</c> (mode marker) + the 12-char
    /// <paramref name="connectionKey"/> + a checksum over marker+key. The key
    /// is transmitted in the code (it is the room secret the host generated);
    /// the punch server address is not.
    /// </summary>
    public static string EncodePunch(string connectionKey)
    {
        var key = (connectionKey ?? string.Empty).Trim().ToUpperInvariant();
        if(key.Length != PunchKeyLength)
            throw new ArgumentException(
                $"A punch connection key must be exactly {PunchKeyLength} characters from the join-code alphabet, got '{connectionKey}'.",
                nameof(connectionKey));
        foreach(var c in key)
        {
            if(Alphabet.IndexOf(c) < 0)
                throw new ArgumentException(
                    $"Punch connection key contains a character outside the join-code alphabet: '{c}'.",
                    nameof(connectionKey));
        }

        Span<int> groups = stackalloc int[PunchPayloadLength];
        groups[0] = Alphabet.IndexOf(PunchModeMarker);
        for(var i = 0; i < PunchKeyLength; i++)
            groups[1 + i] = Alphabet.IndexOf(key[i]);
        groups[PunchPayloadLength - 1] = ChecksumOfGroups(groups[..(PunchPayloadLength - 1)]);

        var chars = new char[PunchPayloadLength];
        for(var i = 0; i < chars.Length; i++)
            chars[i] = Alphabet[groups[i]];

        return $"{Prefix}{Dash}{new string(chars, 0, 5)}{Dash}{new string(chars, 5, 5)}{Dash}{new string(chars, 10, 4)}";
    }

    /// <summary>
    /// Decodes a typed or pasted code. Tolerant of case, whitespace/newlines,
    /// missing/extra hyphens, a missing prefix, surrounding punctuation and a
    /// leading <c>Code:</c>/<c>Room code:</c> label; validates the checksum
    /// character when present. Returns null when the text is not structurally
    /// a code (the caller may then treat the text as a plain address). A real
    /// one-character corruption returns a code with ChecksumOk false so callers
    /// can distinguish a checksum mismatch from garbled input. A key-tagged
    /// code decodes the address with <see cref="DecodedCode.HasKeyTag"/> set.
    /// </summary>
    public static DecodedCode? Decode(string? text)
    {
        if(TryDecode(text, out var decoded, out var error))
            return decoded;
        return error == DecodeError.ChecksumMismatch ? decoded : null;
    }

    /// <summary>
    /// Normalizes and decodes a code, reporting a precise
    /// <see cref="DecodeError"/> so the lobby can show an actionable status.
    /// Returns true when the code is valid (a key-tagged code is considered
    /// recognized because its checksum depends on a key the decoder lacks).
    /// On <see cref="DecodeError.ChecksumMismatch"/> <paramref name="decoded"/>
    /// still carries the parsed address/port with ChecksumOk false.
    /// </summary>
    public static bool TryDecode(string? text, out DecodedCode decoded, out DecodeError error)
    {
        decoded = default;
        var body = Normalize(text, out error);
        if(body == null)
            return false;

        var groups = new int[body.Length];
        for(var i = 0; i < body.Length; i++)
        {
            var index = Alphabet.IndexOf(body[i]);
            if(index < 0)
            {
                error = DecodeError.InvalidCharacters;
                return false;
            }
            groups[i] = index;
        }

        // Punch mode (v2): 14-char payload starting with the mode marker.
        // No v1 code is longer than 12 payload chars, so this is unambiguous.
        if(body.Length > MaxLegacyPayloadLength)
        {
            if(body.Length == PunchPayloadLength && body[0] == PunchModeMarker)
            {
                var checksumOkPunch = groups[PunchPayloadLength - 1] == ChecksumOfGroups(groups.AsSpan(0, PunchPayloadLength - 1));
                var key = body.Substring(1, PunchKeyLength);
                decoded = new DecodedCode(string.Empty, 0, false, checksumOkPunch, IsPunch: true, ConnectionKey: key);
                error = checksumOkPunch ? DecodeError.None : DecodeError.ChecksumMismatch;
                return checksumOkPunch;
            }

            error = DecodeError.TooLong;
            return false;
        }

        ulong packed = 0;
        for(var i = 0; i < DataCharCount; i++)
            packed = (packed << 5) | (uint)groups[i];

        Span<byte> payload = stackalloc byte[PayloadBytes];
        for(var i = 0; i < PayloadBytes; i++)
            payload[i] = (byte)(packed >> (8 * (PayloadBytes - 1 - i)));

        var port = (payload[4] << 8) | payload[5];
        if(port < 1)
        {
            error = DecodeError.InvalidPort;
            return false;
        }

        var checksumOk = groups[DataCharCount] == ChecksumOf(groups.AsSpan(0, DataCharCount), null);
        var hasKeyTag = body.Length > DataCharCount + 1;
        var address = $"{payload[0]}.{payload[1]}.{payload[2]}.{payload[3]}";
        decoded = new DecodedCode(address, port, hasKeyTag, checksumOk);

        // A key-tagged code's checksum includes the shared key the decoder does
        // not have; the lobby reports the key-locked case instead of claiming
        // the checksum is corrupt.
        if(hasKeyTag)
        {
            error = DecodeError.None;
            return true;
        }

        if(!checksumOk)
        {
            error = DecodeError.ChecksumMismatch;
            return false;
        }

        error = DecodeError.None;
        return true;
    }

    /// <summary>
    /// Canonicalizes typed/pasted text into an uppercase payload of 11-14
    /// alphabet characters (prefix, labels and separators removed), reporting a
    /// precise structural failure. IP-mode payloads are 11-12 chars; punch-mode
    /// payloads are 14 chars starting with the mode marker.
    /// </summary>
    private static string? Normalize(string? text, out DecodeError error)
    {
        error = DecodeError.None;
        if(string.IsNullOrWhiteSpace(text))
        {
            error = DecodeError.Empty;
            return null;
        }

        // Peel surrounding punctuation/quotes and a leading pasted label
        // ("Code:", "Room code:") over a few passes so nested forms settle.
        var cleaned = text.Trim();
        for(var pass = 0; pass < 3; pass++)
        {
            var next = TrimSurroundingPunctuation(cleaned);
            next = StripLeadingLabel(next);
            next = TrimSurroundingPunctuation(next);
            if(next == cleaned)
                break;
            cleaned = next;
        }

        var compact = new StringBuilder(cleaned.Length);
        foreach(var ch in cleaned)
        {
            if(char.IsWhiteSpace(ch) || IsSeparator(ch))
                continue;

            var upper = char.ToUpperInvariant(ch);
            // 1/I never appear in Alphabet, so a typed 1/I can only mean the
            // displayed look-alike L. 0/O are also absent from Alphabet, but
            // they have no single canonical alphabet look-alike, so reject them
            // as garbled instead of silently swapping.
            if(upper is '1' or 'I')
                upper = 'L';

            if(Alphabet.IndexOf(upper) < 0)
            {
                error = DecodeError.InvalidCharacters;
                return null;
            }
            compact.Append(upper);
        }

        if(compact.Length == 0)
        {
            error = DecodeError.Empty;
            return null;
        }

        var body = compact.ToString();
        if(body.StartsWith(Prefix, StringComparison.Ordinal))
        {
            var stripped = body[Prefix.Length..];
            // Keep the whole string as a payload only when it is itself a
            // plausible length (a bare payload could start with "ARENA");
            // otherwise drop the prefix so a code cut off after ARENA- reports
            // "too short" instead of "too long".
            var wholePlausible = body.Length is >= MinPayloadLength and <= MaxPayloadLength;
            if(!wholePlausible || stripped.Length is >= MinPayloadLength and <= MaxPayloadLength)
                body = stripped;
        }

        if(body.Length < MinPayloadLength)
        {
            error = DecodeError.TooShort;
            return null;
        }
        if(body.Length > MaxPayloadLength)
        {
            error = DecodeError.TooLong;
            return null;
        }
        return body;
    }

    private static bool IsSeparator(char c)
        => c is '-' or '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u2212' or '_';

    private static bool IsSurroundingPunctuation(char c)
        => !char.IsLetterOrDigit(c) && !IsSeparator(c);

    private static string TrimSurroundingPunctuation(string text)
    {
        var start = 0;
        var end = text.Length;
        while(start < end && IsSurroundingPunctuation(text[start]))
            start++;
        while(end > start && IsSurroundingPunctuation(text[end - 1]))
            end--;
        return text[start..end];
    }

    private static string StripLeadingLabel(string text)
    {
        var span = text.AsSpan();
        ReadOnlySpan<string> labels = ["ROOM CODE", "JOIN CODE", "HOST CODE", "CODE"];
        foreach(var label in labels)
        {
            if(!span.StartsWith(label, StringComparison.OrdinalIgnoreCase))
                continue;
            var rest = span[label.Length..];
            if(rest.Length == 0)
                continue;
            var first = rest[0];
            if(first is ':' or '=' || char.IsWhiteSpace(first))
            {
                rest = rest.TrimStart();
                if(rest.Length > 0 && rest[0] is ':' or '=')
                    rest = rest[1..];
                return rest.TrimStart().ToString();
            }
        }
        return text;
    }

    /// <summary>
    /// Additive 5-bit checksum over the 10 data groups (and the key tag when a
    /// key is used). Summing the 5-bit group values (rather than raw payload
    /// bytes) makes every single-character change alter the checksum: a byte
    /// sum mod 32 would discard the high 3 bits of each byte.
    /// </summary>
    private static int ChecksumOf(ReadOnlySpan<int> dataGroups, string? connectionKey)
    {
        var sum = ChecksumOfGroups(dataGroups);
        if(!string.IsNullOrWhiteSpace(connectionKey))
            sum += KeyTag(connectionKey) * 7;
        return sum % Alphabet.Length;
    }

    private static int ChecksumOfGroups(ReadOnlySpan<int> groups)
    {
        var sum = 0;
        foreach(var group in groups)
            sum += group;
        return sum % Alphabet.Length;
    }

    /// <summary>1-character FNV-1a hash nibble of the shared connection key.</summary>
    private static int KeyTag(string connectionKey)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach(var c in connectionKey.Trim())
                hash = (hash ^ c) * 16777619;
            return (int)((hash >> 7) % Alphabet.Length);
        }
    }

    /// <summary>
    /// The LAN address other players can reach this machine on (best effort:
    /// a connected UDP socket's local address, else the first up, non-loopback
    /// IPv4 interface, else loopback so the lobby always shows something).
    /// </summary>
    public static string ResolveLocalAddress()
    {
        try
        {
            using var probe = new UdpClient();
            probe.Connect(IPAddress.Parse("8.8.8.8"), 65535);
            if(probe.Client.LocalEndPoint is IPEndPoint endpoint && !IPAddress.IsLoopback(endpoint.Address))
                return endpoint.Address.ToString();
        }
        catch(Exception)
        {
            // fall through to interface enumeration
        }

        try
        {
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if(nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach(var address in nic.GetIPProperties().UnicastAddresses)
                {
                    if(address.Address.AddressFamily == AddressFamily.InterNetwork
                       && !IPAddress.IsLoopback(address.Address))
                        return address.Address.ToString();
                }
            }
        }
        catch(Exception exception)
        {
            Log.Warning($"[JoinCode] Local address discovery failed: {exception.Message}");
        }

        return IPAddress.Loopback.ToString();
    }
}
