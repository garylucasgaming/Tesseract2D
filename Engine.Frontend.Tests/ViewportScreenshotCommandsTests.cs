using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using Editor.Backend.Commands;
using Engine.Frontend.Host;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Tests for the AI-bridge <c>viewport.screenshot</c> command plumbing: the
/// input schema/parse contract, the injectable capture path, and the result
/// DTO shape (scale, thumbnail, honest failures, default-call compatibility).
/// </summary>
public sealed class ViewportScreenshotCommandsTests
{
    private static byte[] SolidPng(int width, int height)
    {
        using var bitmap = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Lime);
        }

        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    private static CommandCatalog CreateCatalog(ViewportScreenshotDto capture)
    {
        var catalog = new CommandCatalog();
        ViewportScreenshotCommands.Register(catalog, _ => capture);
        return catalog;
    }

    private static JsonElement Dispatch(CommandCatalog catalog, object input)
    {
        Assert.True(catalog.TryGet("viewport.screenshot", out _, out var handler), "viewport.screenshot must be registered");
        return handler(JsonSerializer.SerializeToElement(input), null!);
    }

    [Fact]
    public async Task Schema_DeclaresTheOptionalScaleThumbnailAndFirstFrameProperties()
    {
        var catalog = CreateCatalog(new ViewportScreenshotDto(64, 32, SolidPng(64, 32), null));

        var metadata = (await catalog.DescribeAsync()).Single(command => command.Id == "viewport.screenshot");
        var schema = JsonDocument.Parse(metadata.InputSchema.GetRawText()).RootElement;

        var scale = schema.GetProperty("properties").GetProperty("scale");
        Assert.Equal("number", scale.GetProperty("type").GetString());
        Assert.Equal(ViewportScreenshotCommands.MinScale, scale.GetProperty("minimum").GetDouble());
        Assert.Equal(ViewportScreenshotCommands.MaxScale, scale.GetProperty("maximum").GetDouble());

        var includeThumbnail = schema.GetProperty("properties").GetProperty("includeThumbnail");
        Assert.Equal("boolean", includeThumbnail.GetProperty("type").GetString());

        var waitForFirstFrame = schema.GetProperty("properties").GetProperty("waitForFirstFrame");
        Assert.Equal("boolean", waitForFirstFrame.GetProperty("type").GetString());
    }

    [Fact]
    public void Dispatch_WithoutOptions_KeepsTodayBehavior()
    {
        var captureBytes = SolidPng(64, 32);
        var catalog = CreateCatalog(new ViewportScreenshotDto(64, 32, captureBytes, null));

        var output = Dispatch(catalog, new { });

        Assert.True(output.GetProperty("ok").GetBoolean());
        Assert.Equal(64, output.GetProperty("width").GetInt32());
        Assert.Equal(32, output.GetProperty("height").GetInt32());
        Assert.Equal(captureBytes.Length, output.GetProperty("byteLength").GetInt32());
        Assert.False(string.IsNullOrEmpty(output.GetProperty("path").GetString()));
        Assert.False(output.TryGetProperty("thumbnailBase64", out _), "thumbnail must ride the result only when requested");
        Assert.Equal(JsonValueKind.Null, output.GetProperty("issue").ValueKind);
    }

    [Fact]
    public void Dispatch_WithScale_WritesAScaledFileAndReportsItsActualShape()
    {
        var catalog = CreateCatalog(new ViewportScreenshotDto(64, 32, SolidPng(64, 32), null));

        var output = Dispatch(catalog, new { scale = 0.5 });

        Assert.True(output.GetProperty("ok").GetBoolean());
        Assert.Null(output.GetProperty("issue").GetString());
        Assert.Equal(32, output.GetProperty("width").GetInt32());
        Assert.Equal(16, output.GetProperty("height").GetInt32());
        var filePath = Assert.IsType<string>(output.GetProperty("path").GetString());
        Assert.Equal(output.GetProperty("byteLength").GetInt32(), File.ReadAllBytes(filePath).Length);
        Assert.False(output.TryGetProperty("thumbnailBase64", out _));
    }

    [Fact]
    public void Dispatch_WithIncludeThumbnail_CarriesADecodableSmallThumbnail()
    {
        var catalog = CreateCatalog(new ViewportScreenshotDto(512, 512, SolidPng(512, 512), null));

        var output = Dispatch(catalog, new { includeThumbnail = true });

        Assert.True(output.GetProperty("ok").GetBoolean());
        Assert.Null(output.GetProperty("issue").GetString());
        var thumbnail = Convert.FromBase64String(output.GetProperty("thumbnailBase64").GetString()!);
        using var stream = new MemoryStream(thumbnail);
        using var bitmap = new Bitmap(stream);
        Assert.True(Math.Max(bitmap.Width, bitmap.Height) <= ViewportScreenshotCommands.MaxThumbnailSide);
    }

    [Fact]
    public void Dispatch_WithThumbnailAndScale_UsesTheScaledImageForBoth()
    {
        var catalog = CreateCatalog(new ViewportScreenshotDto(64, 32, SolidPng(64, 32), null));

        var output = Dispatch(catalog, new { scale = 0.5, includeThumbnail = true });

        Assert.True(output.GetProperty("ok").GetBoolean());
        Assert.Equal(32, output.GetProperty("width").GetInt32());
        Assert.Equal(16, output.GetProperty("height").GetInt32());
        Assert.True(output.GetProperty("byteLength").GetInt32() > 0);
        Assert.True(output.TryGetProperty("thumbnailBase64", out _));
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(0)]
    [InlineData(2)]
    public void Dispatch_WithOutOfRangeScale_FailsBeforeCapturing(double scale)
    {
        var captureCalled = false;
        var catalog = new CommandCatalog();
        ViewportScreenshotCommands.Register(
            catalog,
            _ =>
            {
                captureCalled = true;
                return new ViewportScreenshotDto(64, 32, SolidPng(64, 32), null);
            });

        var output = Dispatch(catalog, new { scale });

        Assert.False(output.GetProperty("ok").GetBoolean());
        Assert.Equal("scale-out-of-range", output.GetProperty("issue").GetString());
        Assert.Null(output.GetProperty("path").GetString());
        Assert.False(captureCalled, "invalid input must fail before touching the viewport capture");
        Assert.False(output.TryGetProperty("thumbnailBase64", out _));
    }

    [Fact]
    public void Dispatch_WithMalformedInput_FailsWithInvalidInput()
    {
        var catalog = CreateCatalog(new ViewportScreenshotDto(64, 32, SolidPng(64, 32), null));

        var output = Dispatch(catalog, new { scale = "half" });

        Assert.False(output.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid-input", output.GetProperty("issue").GetString());
    }

    [Fact]
    public void Dispatch_WhenCaptureFails_ReportsTheCaptureIssue()
    {
        var catalog = CreateCatalog(new ViewportScreenshotDto(0, 0, Array.Empty<byte>(), "preview-timeout"));

        var output = Dispatch(catalog, new { });

        Assert.False(output.GetProperty("ok").GetBoolean());
        Assert.Equal("preview-timeout", output.GetProperty("issue").GetString());
        Assert.Null(output.GetProperty("path").GetString());
    }

    [Fact]
    public void ParseInput_NonObjectInputKeepsDefaults()
    {
        Assert.Equal(
            (ViewportScreenshotCommands.MaxScale, false, false, (string?)null),
            ViewportScreenshotCommands.ParseInput(JsonSerializer.SerializeToElement(true)));
    }

    [Fact]
    public void ParseInput_EmptyObjectKeepsDefaultsIncludingFirstFrameOff()
    {
        Assert.Equal(
            (ViewportScreenshotCommands.MaxScale, false, false, (string?)null),
            ViewportScreenshotCommands.ParseInput(JsonSerializer.SerializeToElement(new { })));
    }

    [Fact]
    public void ParseInput_WaitForFirstFrameParsesThrough()
    {
        var (scale, includeThumbnail, waitForFirstFrame, issue) =
            ViewportScreenshotCommands.ParseInput(JsonSerializer.SerializeToElement(new { waitForFirstFrame = true }));

        Assert.Equal(ViewportScreenshotCommands.MaxScale, scale);
        Assert.False(includeThumbnail);
        Assert.True(waitForFirstFrame);
        Assert.Null(issue);
    }

    [Fact]
    public void Dispatch_WithWaitForFirstFrame_PassesTheFlagToTheCapture()
    {
        bool? received = null;
        var catalog = new CommandCatalog();
        ViewportScreenshotCommands.Register(catalog, waitForFirstFrame =>
        {
            received = waitForFirstFrame;
            return new ViewportScreenshotDto(64, 32, SolidPng(64, 32), null);
        });

        var output = Dispatch(catalog, new { waitForFirstFrame = true });

        Assert.True(output.GetProperty("ok").GetBoolean());
        Assert.True(received);
    }

    [Fact]
    public void Dispatch_WithoutOptions_CaptureSeesFirstFrameFlagOff()
    {
        bool? received = null;
        var catalog = new CommandCatalog();
        ViewportScreenshotCommands.Register(catalog, waitForFirstFrame =>
        {
            received = waitForFirstFrame;
            return new ViewportScreenshotDto(64, 32, SolidPng(64, 32), null);
        });

        var output = Dispatch(catalog, new { });

        Assert.True(output.GetProperty("ok").GetBoolean());
        Assert.False(received);
    }
}
