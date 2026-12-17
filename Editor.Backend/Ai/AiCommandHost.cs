using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Editor.Backend.Commands;

namespace Editor.Backend.Ai;

/// <summary>
/// In-host AI command bridge (A31): a named-pipe JSON-lines listener that lets
/// local AI agents drive the editor through the same typed command surface the
/// React tools use. Every request is dispatched through the real
/// <see cref="CommandDispatcher"/>, so editor-mode guards, dirty marking,
/// transactions, and event fan-out apply identically; discovery is served by
/// the existing <c>command.describe</c> command.
///
/// Protocol (one JSON object per line, UTF-8):
///   request  {"id":1,"command":"lifecycle.list","input":{}}
///   response {"id":1,"ok":true,"output":{...}}
///   response {"id":2,"ok":false,"error":"CommandNotFound","message":"..."}
///
/// Trust boundary (honest limitation): the pipe is local-machine only, but any
/// process on the machine may connect. Set T2D_DISABLE_AI_BRIDGE=1 to opt out;
/// scene-mutating commands additionally respect the editor-mode guard. Set
/// T2D_AI_PIPE to run several editor instances at once, each on its own pipe.
/// </summary>
public sealed class AiCommandHost : IDisposable
{
    public const string DefaultPipeName = "t2d-editor-ai-bridge";

    /// <summary>
    /// Optional per-instance pipe-name override read by <see cref="ResolvePipeName"/>
    /// (the T2D.Cli <c>PipeClient</c> twin reads the same variable on its side).
    /// </summary>
    public const string PipeNameEnvironmentVariable = "T2D_AI_PIPE";
    private const int MaxLineBytes = 2 * 1024 * 1024;

    private static readonly JsonSerializerOptions RequestOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions ResponseOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly CommandDispatcher _dispatcher;
    private readonly string _pipeName;
    private readonly SemaphoreSlim _dispatchGate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _acceptLoop;
    private bool _disposed;

    public AiCommandHost(CommandDispatcher dispatcher, string? pipeName = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? DefaultPipeName : pipeName!;
    }

    /// <summary>
    /// Resolves the pipe name for hosts that do not pass one explicitly:
    /// <see cref="PipeNameEnvironmentVariable"/> when set to a non-blank value
    /// (so multiple editor instances can each own a pipe), otherwise
    /// <see cref="DefaultPipeName"/> (the T2D.Cli <c>PipeClient</c> twin).
    /// </summary>
    public static string ResolvePipeName()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(PipeNameEnvironmentVariable);
        return string.IsNullOrWhiteSpace(fromEnvironment) ? DefaultPipeName : fromEnvironment!;
    }

    /// <summary>The pipe name clients connect to (also used by tests).</summary>
    public string PipeName => _pipeName;

    /// <summary>Starts the background accept loop. Idempotent.</summary>
    public void Start()
    {
        if (Environment.GetEnvironmentVariable("T2D_DISABLE_AI_BRIDGE") == "1")
        {
            Engine.Core.Utilities.Log.Info(
                "[AiBridge] Disabled by T2D_DISABLE_AI_BRIDGE; not listening.",
                source: "AiBridge",
                category: "Ai");
            return;
        }

        lock (_gate)
        {
            if (_acceptLoop is not null)
            {
                return;
            }

            _acceptLoop = Task.Run(() => AcceptLoopAsync(_shutdown.Token));
        }
    }

    private readonly object _gate = new();

    private async Task AcceptLoopAsync(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(cancellation).ConfigureAwait(false);

                // One client at a time; serialized command execution keeps the
                // same single-threaded mutation model the main-thread commands use.
                using (server)
                {
                    await ServeClientAsync(server, cancellation).ConfigureAwait(false);
                }
                server = null;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException ex)
            {
                // Named-pipe creation failure (name owned by another editor
                // instance) must not spin: log it and back off before retrying.
                Engine.Core.Utilities.Log.Warning(
                    $"[AiBridge] Pipe unavailable ({ex.Message}); retrying in 2 s.",
                    source: "AiBridge",
                    category: "Ai");
                server?.Dispose();
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            catch (Exception ex) when (ex is not ObjectDisposedException)
            {
                Engine.Core.Utilities.Log.Warning(
                    $"[AiBridge] Listener error: {ex.Message}",
                    source: "AiBridge",
                    category: "Ai");
                server?.Dispose();
            }
            catch
            {
                // Connection-level failures (client disconnects mid-line,
                // disposal during shutdown) recycle the server instance.
                server?.Dispose();
            }
        }
    }

    private async Task ServeClientAsync(NamedPipeServerStream server, CancellationToken cancellation)
    {
        using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
            bufferSize: 1024, leaveOpen: true);
        using var writer = new StreamWriter(server, new UTF8Encoding(false), bufferSize: 1024, leaveOpen: true)
        {
            AutoFlush = true,
        };

        while (!cancellation.IsCancellationRequested && server.IsConnected)
        {
            var line = await ReadLineWithCapAsync(reader, cancellation).ConfigureAwait(false);
            if (line is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var response = await HandleRequestAsync(line).ConfigureAwait(false);
            await writer.WriteLineAsync(response).ConfigureAwait(false);
        }
    }

    private static async Task<string?> ReadLineWithCapAsync(StreamReader reader, CancellationToken cancellation)
    {
        var builder = new StringBuilder();
        var buffer = new char[1];
        var total = 0;
        while (total < MaxLineBytes)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(0, 1), cancellation).ConfigureAwait(false);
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

        throw new IOException($"[AiBridge] Request line exceeded the {MaxLineBytes} byte cap.");
    }

    /// <summary>
    /// Bridges one request line to the dispatcher. Serialized so AI-driven
    /// mutations never interleave with each other.
    /// </summary>
    public async Task<string> HandleRequestAsync(string line)
    {
        int? id = null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("id", out var idElement))
            {
                id = idElement.ValueKind == JsonValueKind.Number ? idElement.GetInt32() : null;
            }

            var commandId = root.TryGetProperty("command", out var commandElement)
                ? commandElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(commandId))
            {
                return Response(id, ok: false, error: "InvalidRequest", message: "A 'command' property is required.");
            }

            var input = root.TryGetProperty("input", out var inputElement) && inputElement.ValueKind == JsonValueKind.Object
                ? inputElement
                : JsonSerializer.SerializeToElement(new { });

            await _dispatchGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var result = await _dispatcher.DispatchAsync(new CommandRequest(commandId!, input.Clone()))
                    .ConfigureAwait(false);
                if (result.Success)
                {
                    return Response(id, ok: true, output: result.Output);
                }

                return Response(
                    id,
                    ok: false,
                    error: result.Error ?? "CommandFailed",
                    message: result.Message ?? ExtractMessage(result.Output) ?? "Command failed.");
            }
            finally
            {
                _dispatchGate.Release();
            }
        }
        catch (JsonException ex)
        {
            return Response(id, ok: false, error: "InvalidRequest", message: $"Malformed JSON request: {ex.Message}");
        }
        catch (Exception ex)
        {
            return Response(id, ok: false, error: "BridgeError", message: ex.Message);
        }
    }

    private static string? ExtractMessage(JsonElement output)
    {
        if (output.ValueKind == JsonValueKind.Object &&
            output.TryGetProperty("message", out var message) &&
            message.ValueKind == JsonValueKind.String)
        {
            return message.GetString();
        }

        return null;
    }

    private static string Response(
        int? id,
        bool ok,
        string? error = null,
        string? message = null,
        JsonElement? output = null)
    {
        var payload = new Dictionary<string, object?> { ["id"] = id, ["ok"] = ok };
        if (!ok)
        {
            payload["error"] = error;
            payload["message"] = message;
        }
        else if (output is not null)
        {
            payload["output"] = output.Value;
        }

        return JsonSerializer.Serialize(payload, ResponseOptions);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _shutdown.Cancel();
        }
    }
}
