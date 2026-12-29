using System.Drawing.Imaging;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Captures MonoGame viewport frames on the game thread and hands them to the
/// loopback <see cref="Shell.ViewportFrameServer"/>, which streams JPEG over
/// HTTP to the main editor webview (Photino SendWebMessage leaks every payload
/// buffer natively, so frame transport no longer goes through it). The server
/// serves the single latest frame to both consumers: the composited WebView
/// viewport (<c>/stream</c>) and the frozen snapshot under occluding DOM
/// overlays (<c>/snapshot</c>).
/// </summary>
public sealed class ViewportFrameHub : IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Task _pumpTask;
    private Shell.ViewportFrameServer? _server;
    private bool _streamingEnabled;
    private bool _snapshotRequested;
    private byte[]? _pendingStream;
    private byte[]? _pendingSnapshot;
    private bool _disposed;

    public ViewportFrameHub()
    {
        _pumpTask = Task.Run(PumpLoopAsync);
    }

    public void BindServer(Shell.ViewportFrameServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        _server = server;
    }

    public bool StreamingEnabled
    {
        get
        {
            lock (_gate)
                return _streamingEnabled;
        }
    }

    public void SetStreaming(bool enabled)
    {
        lock (_gate)
        {
            _streamingEnabled = enabled;
            if (!enabled)
            {
                _pendingStream = null;
                _snapshotRequested = false;
                _pendingSnapshot = null;
            }
        }
    }

    /// <summary>
    /// Retired transport hook: snapshots are served from the frame server's
    /// latest frame, so nothing needs to trigger a capture bypass anymore.
    /// Kept as a no-op for the (now unreachable) shell message handler.
    /// </summary>
    public void RequestSnapshot()
    {
    }

    /// <summary>
    /// Whether the game thread should capture/encode this draw. A pending
    /// snapshot always wins over the stream throttle.
    /// </summary>
    public bool WantsFrame(out bool snapshot)
    {
        lock (_gate)
        {
            snapshot = _snapshotRequested;
            return snapshot || _streamingEnabled;
        }
    }

    /// <summary>Queues an encoded frame for the webview. Called on the game thread.</summary>
    public void Publish(byte[] jpeg, bool snapshot)
    {
        if (jpeg.Length == 0 || _disposed)
            return;

        lock (_gate)
        {
            if (snapshot)
            {
                _snapshotRequested = false;
                _pendingSnapshot = jpeg;
            }
            else if (_streamingEnabled)
            {
                _pendingStream = jpeg;
            }
            else
            {
                return;
            }
        }

        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private async Task PumpLoopAsync()
    {
        while (!_disposed)
        {
            try
            {
                await _signal.WaitAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            byte[]? snapshot;
            byte[]? stream;
            lock (_gate)
            {
                snapshot = _pendingSnapshot;
                _pendingSnapshot = null;
                stream = _pendingStream;
                _pendingStream = null;
            }

            // The server keeps one latest frame; both the MJPEG stream and the
            // occlusion snapshot read from it, so any drained frame is pushed
            // (a pending snapshot wins as "most requested").
            var frame = snapshot ?? stream;
            if (frame is null)
                continue;

            var server = _server;
            if (server is null)
                continue;

            try
            {
                server.PushFrame(frame);
            }
            catch (Exception)
            {
                // Shell teardown races; the next frame retries.
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _server = null;
        _signal.Dispose();
    }

    // Steady-state capture scratch buffers. Thread-safety: CaptureBackBufferJpeg is
    // called only from the game thread (FrontendGame.Update/Draw), so a single
    // cache is safe. Buffers are reallocated only when dimensions or quality change.
    private static Microsoft.Xna.Framework.Color[]? _capturePixels;
    private static byte[]? _captureBytes;
    private static System.Drawing.Bitmap? _captureBitmap;
    private static MemoryStream? _captureStream;
    private static EncoderParameters? _captureParameters;
    private static long _captureParametersQuality;
    private static ImageCodecInfo? _jpegEncoder;
    private static bool _jpegEncoderResolved;

    /// <summary>
    /// Encodes the MonoGame back buffer as a JPEG frame for the WebView. Runs on
    /// the viewport thread (the GL owner) right after the scene render.
    /// </summary>
    public static byte[]? CaptureBackBufferJpeg(Microsoft.Xna.Framework.Graphics.GraphicsDevice device, long quality = 65)
    {
        var width = device.PresentationParameters.BackBufferWidth;
        var height = device.PresentationParameters.BackBufferHeight;
        if (width <= 0 || height <= 0)
            return null;

        if (_capturePixels is null || _capturePixels.Length != width * height)
            _capturePixels = new Microsoft.Xna.Framework.Color[width * height];
        var pixels = _capturePixels;
        device.GetBackBufferData(pixels);

        var stride = width * 4;
        var byteCount = stride * height;
        if (_captureBytes is null || _captureBytes.Length != byteCount)
            _captureBytes = new byte[byteCount];
        var bytes = _captureBytes;
        for (var i = 0; i < pixels.Length; i++)
        {
            var color = pixels[i];
            var offset = i * 4;
            bytes[offset] = color.B;
            bytes[offset + 1] = color.G;
            bytes[offset + 2] = color.R;
            bytes[offset + 3] = 0xFF;
        }

        if (_captureBitmap is null || _captureBitmap.Width != width || _captureBitmap.Height != height)
        {
            _captureBitmap?.Dispose();
            _captureBitmap = new System.Drawing.Bitmap(width, height, PixelFormat.Format32bppArgb);
        }
        var bitmap = _captureBitmap;
        var data = bitmap.LockBits(
            new System.Drawing.Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            if (data.Stride == stride)
            {
                System.Runtime.InteropServices.Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(
                        bytes,
                        y * stride,
                        data.Scan0 + (y * data.Stride),
                        stride);
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        if (_captureStream is null)
            _captureStream = new MemoryStream();
        var output = _captureStream;
        output.SetLength(0);
        output.Position = 0;

        if (!_jpegEncoderResolved)
        {
            _jpegEncoder = ImageCodecInfo.GetImageEncoders()
                .FirstOrDefault(codec => string.Equals(codec.FormatDescription, "JPEG", StringComparison.OrdinalIgnoreCase));
            _jpegEncoderResolved = true;
        }
        var encoder = _jpegEncoder;
        if (encoder is null)
        {
            bitmap.Save(output, ImageFormat.Jpeg);
        }
        else
        {
            if (_captureParameters is null || _captureParametersQuality != quality)
            {
                _captureParameters?.Dispose();
                _captureParameters = new EncoderParameters(1);
                _captureParameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                _captureParametersQuality = quality;
            }
            bitmap.Save(output, encoder, _captureParameters);
        }

        // The only per-capture allocation: the server keeps the latest frame
        // reference, so the returned array must be independent of the scratch stream.
        return output.ToArray();
    }
}
