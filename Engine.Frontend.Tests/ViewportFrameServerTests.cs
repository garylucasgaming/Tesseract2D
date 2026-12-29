using System.Net.Sockets;
using System.Text;
using Engine.Frontend.Shell;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the loopback frame server (the JPEG transport that replaced the
/// leaky Photino SendWebMessage path): the snapshot route returns the exact
/// latest frame bytes as image/jpeg, and the stream route answers with an
/// MJPEG multipart head whose first part carries those same bytes.
/// </summary>
public class ViewportFrameServerTests
{
    private static readonly byte[] HeaderSeparator = Encoding.ASCII.GetBytes("\r\n\r\n");

    private static byte[] FakeJpeg(int seed) => [0xFF, 0xD8, (byte)seed, (byte)(seed + 1), 0xFF, 0xD9];

    private static int IndexOfSequence(IReadOnlyList<byte> haystack, byte[] needle, int start = 0)
    {
        for (var i = start; i <= haystack.Count - needle.Length; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length && match; j++)
                match = haystack[i + j] == needle[j];
            if (match)
                return i;
        }

        return -1;
    }

    /// <summary>
    /// Reads an HTTP response as (head, body): the head is everything up to the
    /// first blank line; the body is read until its declared Content-Length (or
    /// minBody when the response has none, as MJPEG streams do) is available.
    /// </summary>
    private static async Task<(byte[] Head, byte[] Body)> ReadResponseAsync(
        NetworkStream stream, int maxBody, int minBody = 0)
    {
        var all = new List<byte>();
        var buffer = new byte[4096];
        var bodyStart = -1;
        while (bodyStart < 0)
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0)
                throw new IOException("Connection closed before the response head completed.");
            for (var i = 0; i < read; i++)
                all.Add(buffer[i]);
            var candidate = IndexOfSequence(all, HeaderSeparator);
            if (candidate >= 0 && candidate + HeaderSeparator.Length <= all.Count)
                bodyStart = candidate;
        }

        var head = all.Take(bodyStart + HeaderSeparator.Length).ToArray();
        var headText = Encoding.ASCII.GetString(head);
        const string lengthMarker = "Content-Length: ";
        var contentLength = -1;
        var markerStart = headText.IndexOf(lengthMarker, StringComparison.OrdinalIgnoreCase);
        if (markerStart >= 0)
        {
            var start = markerStart + lengthMarker.Length;
            var end = headText.IndexOf('\r', start);
            Assert.True(end > start, $"No Content-Length value in response head: {headText}");
            contentLength = int.Parse(headText[start..end], System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(contentLength, 0, maxBody);
        }

        var target = Math.Max(contentLength, minBody);
        var body = all.Skip(bodyStart + HeaderSeparator.Length).ToList();
        while (body.Count < target)
        {
            var read = await stream.ReadAsync(buffer);
            if (read == 0)
                break;
            for (var i = 0; i < read && body.Count < target; i++)
                body.Add(buffer[i]);
        }

        return (head, [.. body]);
    }

    private static async Task<TcpClient> RequestAsync(ViewportFrameServer server, string requestLine)
    {
        var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        var request = Encoding.ASCII.GetBytes($"{requestLine}\r\nHost: 127.0.0.1\r\n\r\n");
        await client.GetStream().WriteAsync(request);
        return client;
    }

    [Fact]
    public async Task SnapshotReturnsLatestFrameBytesAsJpeg()
    {
        using var server = new ViewportFrameServer();
        server.Start();
        Assert.True(server.Port > 0);

        var frame = FakeJpeg(0x10);
        server.PushFrame(frame);

        using var client = await RequestAsync(server, $"GET /snapshot?t={Environment.TickCount64} HTTP/1.1");
        var (head, body) = await ReadResponseAsync(client.GetStream(), maxBody: 1024);
        var headText = Encoding.ASCII.GetString(head);
        Assert.Contains("200 OK", headText);
        Assert.Contains("Content-Type: image/jpeg", headText);
        Assert.Contains("Cache-Control: no-store", headText);
        Assert.True(body.Length >= frame.Length);
        Assert.Equal(frame, body[..frame.Length]);
    }

    [Fact]
    public async Task StreamAnswersWithMultipartHeadAndFirstFramePart()
    {
        using var server = new ViewportFrameServer();
        server.Start();

        var frame = FakeJpeg(0x7A);
        server.PushFrame(frame);

        using var client = await RequestAsync(server, "GET /stream HTTP/1.1");
        var partHead = Encoding.ASCII.GetBytes(
            "--frame\r\n" +
            "Content-Type: image/jpeg\r\n" +
            $"Content-Length: {frame.Length}\r\n" +
            "\r\n");
        var (head, body) = await ReadResponseAsync(
            client.GetStream(), maxBody: 1024, minBody: partHead.Length + frame.Length);
        var headText = Encoding.ASCII.GetString(head);
        Assert.Contains("200 OK", headText);
        Assert.Contains("multipart/x-mixed-replace", headText);
        Assert.Contains("boundary=frame", headText);

        Assert.Equal(partHead, body[..partHead.Length]);
        Assert.Equal(frame, body.Skip(partHead.Length).Take(frame.Length).ToArray());
    }

    [Fact]
    public async Task UnknownRouteReturns404()
    {
        using var server = new ViewportFrameServer();
        server.Start();

        using var client = await RequestAsync(server, "GET /nope HTTP/1.1");
        var (head, _) = await ReadResponseAsync(client.GetStream(), maxBody: 64);
        var headText = Encoding.ASCII.GetString(head);
        Assert.Contains("404", headText);
    }
}
