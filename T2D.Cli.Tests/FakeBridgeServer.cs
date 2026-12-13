using System.IO.Pipes;
using System.Text;

namespace T2D.Cli.Tests;

/// <summary>
/// In-proc fake of the editor AI bridge: one named-pipe server instance with
/// the same framing as AiCommandHost (UTF-8 JSON object per line, \r\n
/// terminated like the editor's StreamWriter, blank lines skipped). The test
/// supplies a responder that maps one request line to one response line.
/// </summary>
internal sealed class FakeBridgeServer : IDisposable
{
    private readonly NamedPipeServerStream _server;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _loop;

    private FakeBridgeServer(NamedPipeServerStream server, Task loop)
    {
        _server = server;
        _loop = loop;
    }

    /// <summary>Starts the server. The connection is accepted in the background, racing the client's connect.</summary>
    public static FakeBridgeServer Start(string pipeName, Func<string, string> respond)
    {
        var server = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
        var shutdown = new CancellationTokenSource();
        var loop = Task.Run(async () =>
        {
            try
            {
                await server.WaitForConnectionAsync(shutdown.Token).ConfigureAwait(false);
                using var reader = new StreamReader(server, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true)
                {
                    AutoFlush = true,
                    NewLine = "\r\n",
                };

                while (!shutdown.IsCancellationRequested && server.IsConnected)
                {
                    var line = await reader.ReadLineAsync(shutdown.Token).ConfigureAwait(false);
                    if (line is null)
                    {
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    await writer.WriteLineAsync(respond(line)).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
        return new FakeBridgeServer(server, loop);
    }

    public void Dispose()
    {
        _shutdown.Cancel();
        try
        {
            _loop.Wait(2000);
        }
        catch (AggregateException)
        {
        }

        _server.Dispose();
        _shutdown.Dispose();
    }
}
