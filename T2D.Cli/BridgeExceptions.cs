using System.Text.Json;

namespace T2D.Cli;

/// <summary>
/// Exception hierarchy for the AI bridge pipe. Keeps "the editor is not
/// reachable" (expected in headless sessions) distinct from "the protocol
/// broke" (a bug worth reporting).
/// </summary>
public abstract class BridgeException : Exception
{
    protected BridgeException(string message)
        : base(message)
    {
    }

    protected BridgeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The editor is not listening: no pipe with the bridge name exists within the
/// connect timeout, or the connection was lost mid-request. This is the normal
/// state when Tesseract2D is not running.
/// </summary>
public sealed class EditorNotRunningException : BridgeException
{
    public EditorNotRunningException(string pipeName)
        : base($"No editor AI bridge is listening on the pipe '{pipeName}'. Start Tesseract2D (and make sure T2D_DISABLE_AI_BRIDGE is not set) and try again.")
    {
    }

    public EditorNotRunningException(string pipeName, Exception innerException)
        : base($"The editor AI bridge on the pipe '{pipeName}' did not respond. Start Tesseract2D and try again.", innerException)
    {
    }
}

/// <summary>
/// The editor explicitly disabled the bridge via <c>T2D_DISABLE_AI_BRIDGE=1</c>.
/// Detected before connecting so the doctor can give the precise reason.
/// </summary>
public sealed class BridgeDisabledException : BridgeException
{
    public BridgeDisabledException()
        : base("The editor AI bridge is disabled (T2D_DISABLE_AI_BRIDGE=1 is set for the editor process). Remove the variable and restart the editor to enable it.")
    {
    }
}

/// <summary>
/// A framed line violated the protocol: oversized (beyond the shared 2 MB cap),
/// malformed JSON, or a response id that did not correlate with the request.
/// </summary>
public sealed class BridgeProtocolException : BridgeException
{
    public BridgeProtocolException(string message)
        : base($"AI bridge protocol violation: {message}")
    {
    }
}

/// <summary>
/// One line of the JSON-lines bridge protocol, already decoded:
/// {"id":1,"ok":true,"output":{...}} or {"id":1,"ok":false,"error":"...","message":"..."}.
/// </summary>
public sealed record PipeResponse(
    int Id,
    bool Ok,
    JsonElement? Output,
    string? Error,
    string? Message)
{
    private static readonly JsonSerializerOptions ParseOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Parses one response line. Malformed JSON or a missing <c>ok</c> flag is a
    /// protocol violation, not a command failure — the editor writes both shapes.
    /// </summary>
    public static PipeResponse Parse(string line)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException exception)
        {
            throw new BridgeProtocolException($"malformed JSON response line: {exception.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var okElement) || okElement.ValueKind != JsonValueKind.True && okElement.ValueKind != JsonValueKind.False)
            {
                throw new BridgeProtocolException("response line is not a JSON object with an 'ok' property.");
            }

            var ok = okElement.GetBoolean();
            int id = root.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.Number
                ? idElement.GetInt32()
                : 0;

            if (!ok)
            {
                return new PipeResponse(
                    id,
                    Ok: false,
                    Output: null,
                    Error: root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.String
                        ? errorElement.GetString()
                        : "CommandFailed",
                    Message: root.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String
                        ? messageElement.GetString()
                        : null);
            }

            return new PipeResponse(
                id,
                Ok: true,
                Output: root.TryGetProperty("output", out var outputElement) && outputElement.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
                    ? outputElement.Clone()
                    : null,
                Error: null,
                Message: null);
        }
    }
}
