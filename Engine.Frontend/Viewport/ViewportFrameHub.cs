using System.Drawing.Imaging;
using System.Text.Json;

namespace Engine.Frontend.Viewport;

/// <summary>
/// Captures MonoGame viewport frames on the game thread and streams them to the
/// main editor webview as JPEG over the existing framed Photino bridge. Two
/// consumers exist: the composited WebView viewport (<c>viewport-frame</c>) and
/// the frozen snapshot shown under occluding DOM overlays (<c>viewport-snapshot</c>).
/// </summary>
public sealed class ViewportFrameHub : IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly Task _pumpTask;
    private Action<string>? _send;
    private bool _streamingEnabled;
    private bool _snapshotRequested;
    private byte[]? _pendingStream;
    private byte[]? _pendingSnapshot;
    private bool _disposed;

    public ViewportFrameHub()
    {
        _pumpTask = Task.Run(PumpLoopAsync);
    }

    public void BindSender(Action<string> send)
    {
        ArgumentNullException.ThrowIfNull(send);
        _send = send;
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

    public void RequestSnapshot()
    {
        lock (_gate)
            _snapshotRequested = true;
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

            var send = _send;
            if (send is null)
                continue;

            if (snapshot is not null)
                Send(send, "viewport-snapshot", snapshot);
            if (stream is not null)
                Send(send, "viewport-frame", stream);
        }
    }

    private static void Send(Action<string> send, string type, byte[] jpeg)
    {
        try
        {
            send(JsonSerializer.Serialize(new
            {
                type,
                jpegBase64 = Convert.ToBase64String(jpeg),
            }));
        }
        catch (Exception)
        {
            // Shell webview may be closing; the next frame retries.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _send = null;
        _signal.Dispose();
    }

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

        var pixels = new Microsoft.Xna.Framework.Color[width * height];
        device.GetBackBufferData(pixels);

        var stride = width * 4;
        var bytes = new byte[stride * height];
        for (var i = 0; i < pixels.Length; i++)
        {
            var color = pixels[i];
            var offset = i * 4;
            bytes[offset] = color.B;
            bytes[offset + 1] = color.G;
            bytes[offset + 2] = color.R;
            bytes[offset + 3] = 0xFF;
        }

        using var bitmap = new System.Drawing.Bitmap(width, height, PixelFormat.Format32bppArgb);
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

        using var output = new MemoryStream();
        var encoder = ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(codec => string.Equals(codec.FormatDescription, "JPEG", StringComparison.OrdinalIgnoreCase));
        if (encoder is null)
        {
            bitmap.Save(output, ImageFormat.Jpeg);
        }
        else
        {
            using var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            bitmap.Save(output, encoder, parameters);
        }

        return output.ToArray();
    }
}
