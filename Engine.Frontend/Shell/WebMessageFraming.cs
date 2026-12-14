using System.Text.Json;
using System.Text.Json.Serialization;

namespace Engine.Frontend.Shell;

/// <summary>
/// Frames oversized host→web messages for Photino's <c>SendWebMessage</c>.
/// Very large single payloads (hundreds of KB of <c>command.batch</c> results or
/// tilemap picker JSON) fault inside the native WebView2 message post
/// (ERROR_IO_PENDING / SEH — the P0 crash in <c>Photino_SendWebMessage</c>), so
/// messages at or above <see cref="ChunkThreshold"/> are split into ordered
/// slices wrapped in versioned envelopes:
/// <c>{"type":"web-message-chunk","v":1,"id":...,"i":sliceIndex,"n":sliceCount,"part":...}</c>.
/// The receiver (<c>frontend/src/bridge.js</c>) concatenates the parts in order
/// and feeds the reconstructed original JSON text through its normal
/// single-message path. Messages below the threshold are returned untouched, so
/// the common case keeps the exact single-send behavior with zero overhead.
/// </summary>
public static class WebMessageFraming
{
    /// <summary>Messages at or above this length (chars) are chunked.</summary>
    public const int ChunkThreshold = 64 * 1024;

    /// <summary>Maximum payload chars carried by one chunk envelope.</summary>
    public const int SliceSize = 32 * 1024;

    /// <summary>
    /// Returns the delivery frames for <paramref name="message"/>: the original
    /// string itself when it is small (single send, unchanged path), otherwise
    /// one chunk envelope per slice in strict send order.
    /// </summary>
    public static IReadOnlyList<string> Frame(string? message)
    {
        if (message is null)
        {
            return Array.Empty<string>();
        }

        if (message.Length < ChunkThreshold)
        {
            return new[] { message };
        }

        var count = (message.Length + SliceSize - 1) / SliceSize;
        var id = Guid.NewGuid().ToString("N");
        var frames = new string[count];
        for (var index = 0; index < count; index++)
        {
            var start = index * SliceSize;
            var length = Math.Min(SliceSize, message.Length - start);
            frames[index] = JsonSerializer.Serialize(
                new ChunkEnvelope("web-message-chunk", 1, id, index, count, message.Substring(start, length)));
        }

        return frames;
    }

    private sealed record ChunkEnvelope(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("v")] int Version,
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("i")] int Index,
        [property: JsonPropertyName("n")] int Count,
        [property: JsonPropertyName("part")] string Part);
}
