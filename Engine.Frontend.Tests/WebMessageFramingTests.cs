using System.Text.Json;
using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the host→web chunking protocol: small messages stay on the single
/// verbatim send, oversized messages are framed into ordered, versioned slices
/// whose parts concatenate back into the original JSON text (the reassembly
/// contract implemented by <c>frontend/src/bridge.js</c>).
/// </summary>
public class WebMessageFramingTests
{
    [Fact]
    public void SmallMessagesAreReturnedVerbatimAsASingleFrame()
    {
        const string message = "{\"type\":\"event\",\"name\":\"ToolOpened\"}";

        var frames = WebMessageFraming.Frame(message);

        var frame = Assert.Single(frames);
        Assert.Same(message, frame);
    }

    [Fact]
    public void NullYieldsNoFrames()
    {
        Assert.Empty(WebMessageFraming.Frame(null));
    }

    [Fact]
    public void OversizedMessagesAreFramedIntoOrderedChunks()
    {
        var message = JsonSerializer.Serialize(new
        {
            type = "command-result",
            requestId = "req-1",
            output = new string('x', WebMessageFraming.ChunkThreshold * 2 + 17),
        });

        var frames = WebMessageFraming.Frame(message);

        Assert.True(frames.Count >= 3);
        var first = AssertIsoObject(frames[0]);
        Assert.Equal("web-message-chunk", AssertIsoString(first, "type"));
        Assert.Equal(1, AssertIsoInt(first, "v"));
        var id = AssertIsoString(first, "id");
        Assert.False(string.IsNullOrWhiteSpace(id));
        Assert.Equal(frames.Count, AssertIsoInt(first, "n"));
        Assert.Equal(0, AssertIsoInt(first, "i"));

        // Every frame shares one id and is positioned in order.
        for (var index = 0; index < frames.Count; index++)
        {
            var envelope = AssertIsoObject(frames[index]);
            Assert.Equal(id, AssertIsoString(envelope, "id"));
            Assert.Equal(index, AssertIsoInt(envelope, "i"));
            Assert.Equal(frames.Count, AssertIsoInt(envelope, "n"));
            Assert.Equal(1, AssertIsoInt(envelope, "v"));
            Assert.True(
                AssertIsoString(envelope, "part").Length <= WebMessageFraming.SliceSize);
        }

        // Reassembly (the bridge.js contract) reproduces the original text.
        var joined = string.Concat(frames.Select(ReadIsoPart));
        Assert.Equal(message, joined);
    }

    [Fact]
    public void BoundaryMessageAtThresholdIsChunked()
    {
        var message = new string('y', WebMessageFraming.ChunkThreshold);

        var frames = WebMessageFraming.Frame(message);

        Assert.True(frames.Count >= 2);
        var joined = string.Concat(frames.Select(ReadIsoPart));
        Assert.Equal(message, joined);
    }

    private static JsonElement AssertIsoObject(string frame)
    {
        using var document = JsonDocument.Parse(frame);
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        return document.RootElement.Clone();
    }

    private static string AssertIsoString(JsonElement element, string name)
    {
        Assert.True(element.TryGetProperty(name, out var property));
        Assert.Equal(JsonValueKind.String, property.ValueKind);
        return property.GetString()!;
    }

    private static int AssertIsoInt(JsonElement element, string name)
    {
        Assert.True(element.TryGetProperty(name, out var property));
        Assert.Equal(JsonValueKind.Number, property.ValueKind);
        return property.GetInt32();
    }

    private static string ReadIsoPart(string frame)
    {
        using var document = JsonDocument.Parse(frame);
        return document.RootElement.GetProperty("part").GetString()!;
    }
}
