using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace T2D.Cli;

/// <summary>
/// Client for the Tesseract2D editor AI bridge (the in-host JSON-lines named
/// pipe documented in <c>Editor.Backend/Ai/AiCommandHost.cs</c>). One pipe name,
/// one request per line: <c>{"id":1,"command":"scene.list","input":{}}</c>, and
/// exactly one response line back. Requests are serialized (the editor serves a
/// single client with single-threaded command execution anyway) and ids
/// increase monotonically so every response can be correlated.
///
/// This class owns no editor knowledge — it only speaks the framing.
/// </summary>
public sealed class PipeClient : IDisposable
{
    /// <summary>The editor-side pipe name (<see cref="Editor.Backend.Ai.AiCommandHost"/> DefaultPipeName twin).</summary>
    public const string DefaultPipeName = "t2d-editor-ai-bridge";

    /// <summary>
    /// Optional per-instance pipe-name override read by <see cref="ResolvePipeName"/>
    /// (the editor's <c>AiCommandHost</c> twin reads the same variable on its side).
    /// </summary>
    public const string PipeNameEnvironmentVariable = "T2D_AI_PIPE";

    /// <summary>
    /// Matches the editor's MaxLineBytes: a request line longer than this is
    /// rejected locally before it ever touches the pipe.
    /// </summary>
    public const int MaxLineBytes = 2 * 1024 * 1024;

    /// <summary>Default connect timeout for the first handshake with the editor.</summary>
    public const int DefaultConnectTimeoutMs = 3000;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _pipeName;
    private readonly int _connectTimeoutMs;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private int _nextId;

    /// <summary>Creates a client for the standard bridge pipe with the default connect timeout.</summary>
    public PipeClient()
        : this(ResolvePipeName(), DefaultConnectTimeoutMs)
    {
    }

    /// <summary>Creates a client for a custom pipe name (used by tests to avoid clashing with the real editor).</summary>
    public PipeClient(string pipeName, int connectTimeoutMs = DefaultConnectTimeoutMs)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            throw new ArgumentException("A pipe name is required.", nameof(pipeName));
        }

        _pipeName = pipeName;
        _connectTimeoutMs = connectTimeoutMs;
    }

    /// <summary>
    /// Resolves the pipe name the default constructor connects to:
    /// <see cref="PipeNameEnvironmentVariable"/> when set to a non-blank value
    /// (so CLI verbs can address a specific editor instance), otherwise
    /// <see cref="DefaultPipeName"/> (the <c>AiCommandHost</c> twin).
    /// </summary>
    public static string ResolvePipeName()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(PipeNameEnvironmentVariable);
        return string.IsNullOrWhiteSpace(fromEnvironment) ? DefaultPipeName : fromEnvironment!;
    }

    /// <summary>The pipe this client connects to.</summary>
    public string PipeName => _pipeName;

    /// <summary>Whether a live connection is currently held.</summary>
    public bool IsConnected => _pipe is { IsConnected: true };

    /// <summary>
    /// Sends one command and waits for its response. Throws
    /// <see cref="EditorNotRunningException"/> when the editor is not listening
    /// (or dies mid-request) and <see cref="BridgeProtocolException"/> when the
    /// editor's reply breaks the framing.
    /// </summary>
    public async Task<PipeResponse> RequestAsync(string commandId, JsonElement input, CancellationToken cancellation = default)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var id = Interlocked.Increment(ref _nextId);
            var line = SerializeRequest(id, commandId, input);
            if (Utf8NoBom.GetByteCount(line) > MaxLineBytes)
            {
                throw new BridgeProtocolException($"request line for '{commandId}' exceeds the {MaxLineBytes} byte cap.");
            }

            try
            {
                await EnsureConnectedAsync(cancellation).ConfigureAwait(false);
                await _writer!.WriteLineAsync(line.AsMemory(), cancellation).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                DiscardConnection();
                throw new EditorNotRunningException(_pipeName, exception);
            }

            string? responseLine;
            try
            {
                responseLine = await ReadLineAsync(cancellation).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                DiscardConnection();
                throw new EditorNotRunningException(_pipeName, exception);
            }

            if (responseLine is null)
            {
                DiscardConnection();
                throw new EditorNotRunningException(_pipeName);
            }

            var response = PipeResponse.Parse(responseLine);
            if (response.Id != id)
            {
                throw new BridgeProtocolException($"response id {response.Id} does not match request id {id}.");
            }

            return response;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Sends one command with a JSON-literal input (tests and thin callers).</summary>
    public Task<PipeResponse> RequestAsync(string commandId, string inputJson, CancellationToken cancellation = default)
        => RequestAsync(commandId, JsonDocument.Parse(inputJson).RootElement, cancellation);

    /// <summary>
    /// Builds the request line exactly like the editor expects: id, command,
    /// and an (optional) object-shaped input.
    /// </summary>
    private static string SerializeRequest(int id, string commandId, JsonElement input)
    {
        var request = new Dictionary<string, object?>(3)
        {
            ["id"] = id,
            ["command"] = commandId,
            ["input"] = input.ValueKind is JsonValueKind.Object and not JsonValueKind.Undefined
                ? JsonSerializer.Deserialize<JsonElement>(input.GetRawText())
                : JsonSerializer.SerializeToElement(new { }),
        };

        return JsonSerializer.Serialize(request);
    }

    /// <summary>Connects if needed. The connection is held open for the client's lifetime.</summary>
    private async Task EnsureConnectedAsync(CancellationToken cancellation)
    {
        if (IsConnected)
        {
            return;
        }

        DiscardConnection();
        var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            // On Windows a missing pipe surfaces as a timeout rather than a
            // file-not-found, so a plain timeout is the "editor not running" signal.
            await pipe.ConnectAsync(_connectTimeoutMs, cancellation).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw new EditorNotRunningException(_pipeName);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw new EditorNotRunningException(_pipeName, exception);
        }

        _pipe = pipe;
        _reader = new StreamReader(pipe, Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        _writer = new StreamWriter(pipe, Utf8NoBom, bufferSize: 1024, leaveOpen: true)
        {
            AutoFlush = true,
        };
    }

    /// <summary>
    /// Reads one \n-terminated UTF-8 line (tolerating a \r before it, which the
    /// Windows StreamWriter on the editor side adds) with the 2 MB cap.
    /// </summary>
    private async Task<string?> ReadLineAsync(CancellationToken cancellation)
    {
        var builder = new StringBuilder();
        var buffer = new char[1];
        var total = 0;
        while (total < MaxLineBytes)
        {
            var read = await _reader!.ReadAsync(buffer.AsMemory(0, 1), cancellation).ConfigureAwait(false);
            if (read == 0)
            {
                return builder.Length > 0 ? builder.ToString() : null;
            }

            if (buffer[0] == '\n')
            {
                return builder.ToString();
            }

            if (buffer[0] != '\r')
            {
                builder.Append(buffer[0]);
                total++;
            }
        }

        throw new BridgeProtocolException($"response line exceeded the {MaxLineBytes} byte cap.");
    }

    /// <summary>
    /// Drops any held connection so the next request reconnects. Dispose-time
    /// flush errors on an already-broken pipe are swallowed: the caller has
    /// already decided this connection is dead, and letting StreamWriter's
    /// flush IOException escape would mask the real failure (it turned
    /// "editor not running" into an opaque IO error and, when the editor died
    /// mid-dispose, an unhandled <c>System.IO.IOException: Pipe is broken.</c>
    /// that crashed the whole <c>t2d serve-mcp</c> process).
    /// </summary>
    private void DiscardConnection()
    {
        TryDispose(_reader);
        _reader = null;
        TryDispose(_writer);
        _writer = null;
        TryDispose(_pipe);
        _pipe = null;
    }

    private static void TryDispose(IDisposable? disposable)
    {
        if (disposable is null)
        {
            return;
        }

        try
        {
            disposable.Dispose();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The connection is being dropped on purpose (broken pipe, editor
            // gone, shutdown): disposal failures here must never escape — the
            // caller reports the real failure (EditorNotRunningException) and
            // the next request lazily reconnects.
        }
    }

    public void Dispose()
    {
        DiscardConnection();
        _gate.Dispose();
    }
}
