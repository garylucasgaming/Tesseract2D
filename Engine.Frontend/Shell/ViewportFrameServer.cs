using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Engine.Frontend.Shell;

/// <summary>
/// Loopback-only HTTP frame server for the viewport (Photino SendWebMessage
/// leaks every payload buffer natively — tryphotino/photino.Native #165 — so
/// JPEG frames now travel over a local socket and the browser consumes them
/// with a plain <c>&lt;img&gt;</c>):
///   GET /stream    → multipart/x-mixed-replace MJPEG stream (composited view)
///   GET /snapshot  → latest frame as image/jpeg (occlusion overlay freeze)
/// No auth: bound to 127.0.0.1 only, the same documented trust stance as the
/// AI bridge. Set T2D_VIEWPORT_FRAME_PORT to pin the port (several editor
/// instances); otherwise an ephemeral port is used and announced to the shell
/// in one small Photino message.
/// </summary>
public sealed class ViewportFrameServer : IDisposable
{
    public const string PortEnvironmentVariable = "T2D_VIEWPORT_FRAME_PORT";
    private const string Boundary = "frame";
    private const int MaxConcurrentStreams = 4;
    private const int MaxRequestLineBytes = 8 * 1024;

    private static readonly byte[] StreamHead = Encoding.ASCII.GetBytes(
        "HTTP/1.1 200 OK\r\n" +
        "Cache-Control: no-store\r\n" +
        "Content-Type: multipart/x-mixed-replace; boundary=" + Boundary + "\r\n" +
        "Connection: close\r\n" +
        "\r\n");

    private readonly object _gate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<StreamClient> _streamClients = new();
    private TcpListener? _listener;
    private Task? _acceptLoop;
    private volatile byte[]? _latestFrame;
    private bool _disposed;

    /// <summary>The resolved loopback port (0 until <see cref="Start"/> binds).</summary>
    public int Port { get; private set; }

    /// <summary>Starts the listener and background accept loop. Idempotent.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_listener is not null)
                return;

            var listener = TryBind(out var bound);
            if (listener is null)
                return;

            _listener = listener;
            Port = bound;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, _shutdown.Token));

            Engine.Core.Utilities.Log.Info(
                $"[Viewport] Frame server listening on 127.0.0.1:{bound}.",
                source: "ViewportFrameServer",
                category: "Viewport");
        }
    }

    /// <summary>
    /// Starts the listener on the configured port (env override) or an
    /// ephemeral one; a pinned port that is taken falls back to ephemeral so
    /// startup never blocks.
    /// </summary>
    private static TcpListener? TryBind(out int port)
    {
        var configured = 0;
        var fromEnvironment = Environment.GetEnvironmentVariable(PortEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && !int.TryParse(fromEnvironment, out configured))
        {
            Engine.Core.Utilities.Log.Warning(
                $"[Viewport] Ignoring invalid {PortEnvironmentVariable} '{fromEnvironment}'.",
                source: "ViewportFrameServer",
                category: "Viewport");
            configured = 0;
        }

        if (configured > 0)
        {
            try
            {
                var pinned = new TcpListener(IPAddress.Loopback, configured);
                pinned.Start();
                port = ((IPEndPoint)pinned.LocalEndpoint).Port;
                return pinned;
            }
            catch (SocketException ex)
            {
                Engine.Core.Utilities.Log.Warning(
                    $"[Viewport] Port {configured} unavailable ({ex.Message}); using an ephemeral port.",
                    source: "ViewportFrameServer",
                    category: "Viewport");
            }
        }

        try
        {
            var ephemeral = new TcpListener(IPAddress.Loopback, 0);
            ephemeral.Start();
            port = ((IPEndPoint)ephemeral.LocalEndpoint).Port;
            return ephemeral;
        }
        catch (Exception ex)
        {
            Engine.Core.Utilities.Log.Error(
                $"[Viewport] Frame server could not bind a loopback port: {ex.Message}",
                source: "ViewportFrameServer",
                category: "Viewport");
            port = 0;
            return null;
        }
    }

    /// <summary>Publishes the latest JPEG frame. Swaps the reference; no copies.</summary>
    public void PushFrame(byte[] jpeg)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        if (jpeg.Length == 0)
            return;

        _latestFrame = jpeg;

        StreamClient[] clients;
        lock (_gate)
        {
            clients = _streamClients.ToArray();
        }

        foreach (var client in clients)
        {
            try
            {
                client.Signal.Release();
            }
            catch (SemaphoreFullException)
            {
                // The client is still draining the previous frame; it will read
                // the latest reference on its next iteration.
            }
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellation).ConfigureAwait(false);
                var connection = client;
                _ = Task.Run(() => HandleClientAsync(connection, cancellation), cancellation);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                Engine.Core.Utilities.Log.Warning(
                    $"[Viewport] Frame server accept error: {ex.Message}",
                    source: "ViewportFrameServer",
                    category: "Viewport");
                client?.Dispose();
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellation)
    {
        StreamClient? streamClient = null;
        try
        {
            client.NoDelay = true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var requestLine = await ReadRequestLineAsync(client, timeout.Token).ConfigureAwait(false);
            var target = ParseRequestTarget(requestLine);

            if (target == "/stream")
            {
                lock (_gate)
                {
                    if (_streamClients.Count >= MaxConcurrentStreams)
                    {
                        target = null;
                    }
                }

                if (target is null)
                {
                    await WriteAllAsync(client, BusyHead, cancellation).ConfigureAwait(false);
                    return;
                }

                streamClient = BeginStreamClient();
                await ServeStreamAsync(client, streamClient, cancellation).ConfigureAwait(false);
            }
            else if (target == "/snapshot")
            {
                await ServeSnapshotAsync(client, cancellation).ConfigureAwait(false);
            }
            else
            {
                await WriteAllAsync(client, NotFoundHead, cancellation).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Client disconnects and mid-request aborts are routine; the socket
            // is disposed below.
        }
        finally
        {
            if (streamClient is not null)
            {
                lock (_gate)
                {
                    _streamClients.Remove(streamClient);
                }
            }

            client.Dispose();
        }
    }

    private static readonly byte[] NotFoundHead = Encoding.ASCII.GetBytes(
        "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

    private static readonly byte[] BusyHead = Encoding.ASCII.GetBytes(
        "HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

    private StreamClient BeginStreamClient()
    {
        var client = new StreamClient();
        lock (_gate)
        {
            _streamClients.Add(client);
        }

        // Kick the loop once so an existing latest frame paints immediately.
        try
        {
            client.Signal.Release();
        }
        catch (SemaphoreFullException)
        {
        }

        return client;
    }

    private async Task ServeStreamAsync(TcpClient client, StreamClient streamClient, CancellationToken cancellation)
    {
        var stream = client.GetStream();
        await WriteAllAsync(client, StreamHead, cancellation).ConfigureAwait(false);

        while (!cancellation.IsCancellationRequested)
        {
            await streamClient.Signal.WaitAsync(cancellation).ConfigureAwait(false);
            var frame = _latestFrame;
            if (frame is null || frame.Length == 0)
                continue;

            // One writer per connection; the lock only formalizes it.
            lock (streamClient.WriteLock)
            {
                var head = Encoding.ASCII.GetBytes(
                    $"--{Boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Length}\r\n\r\n");
                stream.Write(head, 0, head.Length);
                stream.Write(frame, 0, frame.Length);
                stream.Write(PartTail, 0, PartTail.Length);
            }
        }
    }

    private static readonly byte[] PartTail = Encoding.ASCII.GetBytes("\r\n\r\n");

    private async Task ServeSnapshotAsync(TcpClient client, CancellationToken cancellation)
    {
        var frame = _latestFrame;
        if (frame is null || frame.Length == 0)
        {
            await WriteAllAsync(client, NotFoundHead, cancellation).ConfigureAwait(false);
            return;
        }

        var head = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: image/jpeg\r\n" +
            $"Content-Length: {frame.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n" +
            "\r\n");

        // Head + body in one write keeps the snapshot response atomic.
        var response = new byte[head.Length + frame.Length];
        Buffer.BlockCopy(head, 0, response, 0, head.Length);
        Buffer.BlockCopy(frame, 0, response, head.Length, frame.Length);
        await WriteAllAsync(client, response, cancellation).ConfigureAwait(false);
    }

    private static async Task WriteAllAsync(TcpClient client, byte[] payload, CancellationToken cancellation)
    {
        await client.GetStream().WriteAsync(payload, cancellation).ConfigureAwait(false);
    }

    /// <summary>Reads up to and including the request line's LF (header caps are not parsed).</summary>
    private static async Task<string> ReadRequestLineAsync(TcpClient client, CancellationToken cancellation)
    {
        var stream = client.GetStream();
        var buffer = new byte[MaxRequestLineBytes];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), cancellation).ConfigureAwait(false);
            if (read == 0)
                throw new IOException("Client closed before sending a request line.");

            var end = Array.IndexOf(buffer, (byte)'\n', total, read);
            if (end >= 0)
                return Encoding.ASCII.GetString(buffer, 0, end).TrimEnd('\r');

            total += read;
        }

        throw new IOException($"Request line exceeded the {MaxRequestLineBytes} byte cap.");
    }

    /// <summary>Path-only target ("GET /snapshot?t=123 HTTP/1.1" → "/snapshot"); null when malformed.</summary>
    private static string? ParseRequestTarget(string? requestLine)
    {
        if (string.IsNullOrWhiteSpace(requestLine))
            return null;

        var parts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || !string.Equals(parts[0], "GET", StringComparison.OrdinalIgnoreCase))
            return null;

        var target = parts[1];
        var query = target.IndexOf('?');
        return query >= 0 ? target[..query] : target;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _shutdown.Cancel();
            try
            {
                _listener?.Stop();
            }
            catch
            {
            }

            _listener = null;
        }
    }

    /// <summary>Per-stream-connection state: its own wake signal and write lock.</summary>
    private sealed class StreamClient
    {
        public SemaphoreSlim Signal { get; } = new(0, 1);
        public object WriteLock { get; } = new();
    }
}
