using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Runtime;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// EyeDropper fallback command contract, exercised against a fake screen
/// capture (no real screen, no GDI): preview encoding/downscaling, normalized
/// coordinate math, the one-shot TTL cache (new capture replaces, sample
/// consumes, TTL expires), and the non-Windows structured failure.
/// </summary>
public sealed class EyeDropperCommandsTests
{
    private readonly CommandCatalog _catalog = new();
    private readonly EventBus _eventBus = new();
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack = new();
    private readonly CommandDispatcher _dispatcher;
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UnixEpoch);
    private readonly FakeScreenCapture _capture = new();

    public EyeDropperCommandsTests()
    {
        _dirtyState = new DirtyState(_eventBus);
        EyeDropperCommands.Register(_catalog, new EyeDropperCaptureService(_capture, _time));
        _dispatcher = new CommandDispatcher(_catalog, _eventBus, _dirtyState, _undoStack);
    }

    [Fact]
    public async Task CaptureReturnsFullResolutionDimensionsAndPngPreview()
    {
        var result = await Dispatch("eyedropper.capture", new { });

        Assert.True(result.Success);
        Assert.Empty(result.Events);
        Assert.False(string.IsNullOrWhiteSpace(result.Output.GetProperty("captureId").GetString()));
        Assert.Equal(3, result.Output.GetProperty("width").GetInt32());
        Assert.Equal(3, result.Output.GetProperty("height").GetInt32());

        var preview = result.Output.GetProperty("previewPngBase64").GetString();
        Assert.False(string.IsNullOrWhiteSpace(preview));
        Assert.Equal(0x89, Convert.FromBase64String(preview!)[0]);
    }

    [Fact]
    public async Task CaptureDownscalesWideScreenshotsToThePreviewCap()
    {
        _capture.Snapshot = new FakeBitmap(2000, 1000);

        var result = await Dispatch("eyedropper.capture", new { });

        Assert.True(result.Success);
        Assert.Equal(2000, result.Output.GetProperty("width").GetInt32());
        Assert.Equal(1000, result.Output.GetProperty("height").GetInt32());
        Assert.Equal((960, 480), PngDimensions(result.Output.GetProperty("previewPngBase64").GetString()!));
    }

    [Fact]
    public async Task SampleAtMapsNormalizedCoordinatesOntoTheFullResolutionBitmap()
    {
        // Each sample consumes its snapshot (one-shot), so every coordinate
        // gets a fresh capture.
        Assert.Equal("#000011", await Sample(0.0, 0.0));
        Assert.Equal("#505011", await Sample(0.5, 0.5));
        Assert.Equal("#A0A011", await Sample(1.0, 1.0));
    }

    [Fact]
    public async Task SampleAtClampsOutOfRangeNormalizedCoordinates()
    {
        Assert.Equal("#A00011", await Sample(1.5, -0.5));
    }

    /// <summary>Captures then samples: the color string of a successful sample
    /// dispatch, or the failure message. FakeBitmap colors are R = x * 80,
    /// G = y * 80, B = 0x11.</summary>
    private async Task<string> Sample(double nx, double ny)
    {
        var capture = await Dispatch("eyedropper.capture", new { });
        var captureId = capture.Output.GetProperty("captureId").GetString()!;
        var sample = await Dispatch("eyedropper.sampleAt", new { captureId, nx, ny });
        Assert.True(sample.Success, sample.Message ?? "sample failed");
        return sample.Output.GetProperty("color").GetString()!;
    }

    [Fact]
    public async Task SecondSampleWithTheSameCaptureIdFailsStructured()
    {
        var capture = await Dispatch("eyedropper.capture", new { });
        var captureId = capture.Output.GetProperty("captureId").GetString()!;
        await Dispatch("eyedropper.sampleAt", new { captureId, nx = 0.0, ny = 0.0 });

        var repeat = await Dispatch("eyedropper.sampleAt", new { captureId, nx = 0.5, ny = 0.5 });

        Assert.False(repeat.Success);
        Assert.Equal(CommandErrors.CommandFailed, repeat.Error);
        Assert.Contains("already sampled", repeat.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NewCaptureReplacesThePreviousSnapshot()
    {
        var first = await Dispatch("eyedropper.capture", new { });
        var staleId = first.Output.GetProperty("captureId").GetString()!;
        _capture.Snapshot = new FakeBitmap(5, 5);
        await Dispatch("eyedropper.capture", new { });

        var staleSample = await Dispatch("eyedropper.sampleAt", new { captureId = staleId, nx = 0.0, ny = 0.0 });

        Assert.False(staleSample.Success);
        Assert.Equal(CommandErrors.CommandFailed, staleSample.Error);
        Assert.Contains("expired", staleSample.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SnapshotExpiresAfterTheCacheTtl()
    {
        var capture = await Dispatch("eyedropper.capture", new { });
        var captureId = capture.Output.GetProperty("captureId").GetString()!;

        _time.Advance(TimeSpan.FromSeconds(31));
        var expired = await Dispatch("eyedropper.sampleAt", new { captureId, nx = 0.0, ny = 0.0 });

        Assert.False(expired.Success);
        Assert.Equal(CommandErrors.CommandFailed, expired.Error);
        Assert.Contains("expired", expired.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SnapshotIsStillSampleableWithinTheCacheTtl()
    {
        var capture = await Dispatch("eyedropper.capture", new { });
        var captureId = capture.Output.GetProperty("captureId").GetString()!;

        _time.Advance(TimeSpan.FromSeconds(30));
        var fresh = await Dispatch("eyedropper.sampleAt", new { captureId, nx = 0.0, ny = 0.0 });

        Assert.True(fresh.Success);
    }

    [Fact]
    public async Task SampleAtWithUnknownCaptureIdFailsStructured()
    {
        var result = await Dispatch("eyedropper.sampleAt", new { captureId = "nope", nx = 0.0, ny = 0.0 });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Contains("expired", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SampleAtValidatesRequiredAndNumericInput()
    {
        var missing = await Dispatch("eyedropper.sampleAt", new { captureId = "x" });
        var notANumber = await Dispatch("eyedropper.sampleAt", new { captureId = "x", nx = "left", ny = 0.0 });

        Assert.False(missing.Success);
        Assert.Equal(CommandErrors.InvalidInput, missing.Error);
        Assert.False(notANumber.Success);
        Assert.Equal(CommandErrors.CommandFailed, notANumber.Error);
        Assert.Contains("'nx' must be a number", notANumber.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CaptureFailsStructuredOnNonWindows()
    {
        var unsupported = new FakeScreenCapture(supported: false);
        var catalog = new CommandCatalog();
        EyeDropperCommands.Register(catalog, new EyeDropperCaptureService(unsupported, _time));
        var dispatcher = new CommandDispatcher(catalog, _eventBus, _dirtyState, _undoStack);

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "eyedropper.capture", JsonSerializer.SerializeToElement(new { })));

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Contains("only supported on Windows", result.Message, StringComparison.Ordinal);
    }

    private Task<CommandResult> Dispatch(string id, object input)
        => _dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static (int Width, int Height) PngDimensions(string base64)
    {
        var bytes = Convert.FromBase64String(base64);
        Assert.Equal(0x89, bytes[0]);
        Assert.Equal((byte)'P', bytes[1]);
        var width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        var height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
        return (width, height);
    }

    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void Advance(TimeSpan delta) => _now += delta;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class FakeScreenCapture : IScreenCapture
    {
        private Func<IScreenCaptureBitmap> _snapshot;

        public FakeScreenCapture(bool supported = true, Func<IScreenCaptureBitmap>? snapshot = null)
        {
            IsSupported = supported;
            _snapshot = snapshot ?? (() => new FakeBitmap(3, 3));
        }

        public bool IsSupported { get; }

        public IScreenCaptureBitmap Snapshot
        {
            set => _snapshot = () => value;
        }

        public IScreenCaptureBitmap Capture() => _snapshot();
    }

    /// <summary>Deterministic pixel function so sampling assertions are exact:
    /// R = x * 80, G = y * 80, B = 0x11.</summary>
    private sealed class FakeBitmap(int width, int height) : IScreenCaptureBitmap
    {
        public int Width { get; } = width;

        public int Height { get; } = height;

        public ScreenPixel PixelAt(int x, int y)
            => new((byte)(x * 80), (byte)(y * 80), 0x11);
    }
}
