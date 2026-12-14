using System.Text.Json;

namespace T2D.Cli;

/// <summary>
/// Parsed <c>t2d dispatch</c> invocation: the positional command id, optional
/// inline payload pieces (the shell may split one payload into several argv
/// entries — see <see cref="PayloadRecovery"/>), and the input-source flags.
/// </summary>
internal sealed class DispatchArgs
{
    public string? CommandId { get; init; }

    /// <summary>Inline payload argv pieces (everything after the command id).</summary>
    public IReadOnlyList<string> PayloadPieces { get; init; } = Array.Empty<string>();

    /// <summary>Path from <c>--file &lt;path&gt;</c> / <c>--file=&lt;path&gt;</c>; null when unused.</summary>
    public string? FilePath { get; init; }

    /// <summary>True when the input comes from piped stdin (<c>--stdin</c>, or <c>--file -</c>).</summary>
    public bool FromStdin { get; init; }

    /// <summary>Non-null when the invocation is malformed and must not dispatch.</summary>
    public string? Error { get; init; }

    public static DispatchArgs Parse(string[] rest)
    {
        var positional = new List<string>();
        string? filePath = null;
        var fromStdin = false;

        for (var index = 0; index < rest.Length; index++)
        {
            var argument = rest[index];
            if (argument == "--stdin")
            {
                fromStdin = true;
            }
            else if (argument == "--file")
            {
                if (index + 1 >= rest.Length)
                {
                    return Bad("--file requires a path argument (use '-' to read stdin).");
                }

                filePath = rest[++index];
            }
            else if (argument.StartsWith("--file=", StringComparison.Ordinal))
            {
                filePath = argument["--file=".Length..];
                if (filePath.Length == 0)
                {
                    return Bad("--file requires a path argument (use '-' to read stdin).");
                }
            }
            else
            {
                positional.Add(argument);
            }
        }

        if (filePath == "-")
        {
            fromStdin = true;
            filePath = null;
        }

        if (fromStdin && filePath is not null)
        {
            return Bad("--file and --stdin are mutually exclusive; choose one input source.");
        }

        if ((fromStdin || filePath is not null) && positional.Count > 1)
        {
            return Bad("unexpected arguments after the command id; with --file/--stdin the JSON input comes only from that source.");
        }

        return new DispatchArgs
        {
            CommandId = positional.Count > 0 ? positional[0] : null,
            PayloadPieces = positional.Count > 1 ? positional.Skip(1).ToArray() : Array.Empty<string>(),
            FilePath = filePath,
            FromStdin = fromStdin,
        };
    }

    private static DispatchArgs Bad(string message) => new() { Error = message };
}

/// <summary>
/// <c>t2d dispatch &lt;commandId&gt; [jsonInput]</c>: one-shot direct dispatch.
/// Prints the raw output JSON (or the failure envelope) to stdout; nonzero exit
/// when the command fails. The JSON input can be inline, from a file
/// (<c>--file &lt;path&gt;</c>), or from piped stdin (<c>--stdin</c> / <c>--file -</c>) —
/// the file/stdin forms dodge both shell quote mangling (ISS-013) and the
/// Windows ~8KB command-line length limit (ISS-024).
/// </summary>
internal static class DispatchCommand
{
    public static async Task<int> RunAsync(string[] rest, string rawCommandLine, CancellationToken cancellation)
    {
        var invocation = DispatchArgs.Parse(rest);
        if (invocation.Error is { } parseError)
        {
            Console.Error.WriteLine($"[dispatch] FAIL — {parseError}");
            return ExitCodes.BadArgs;
        }

        var commandId = invocation.CommandId;
        if (string.IsNullOrWhiteSpace(commandId))
        {
            Console.Error.WriteLine("[dispatch] FAIL — a command id is required, e.g.: t2d dispatch scene.list");
            return ExitCodes.BadArgs;
        }

        JsonElement input;
        if (invocation.FromStdin)
        {
            if (!Console.IsInputRedirected)
            {
                Console.Error.WriteLine("[dispatch] FAIL — --stdin needs piped input, e.g.: Get-Content req.json | t2d dispatch <id> --stdin");
                return ExitCodes.BadArgs;
            }

            var text = (await Console.In.ReadToEndAsync().ConfigureAwait(false)).Trim();
            if (text.Length == 0)
            {
                Console.Error.WriteLine("[dispatch] FAIL — stdin contained no JSON.");
                return ExitCodes.BadArgs;
            }

            if (!TryParseJson(text, out input, out var error))
            {
                Console.Error.WriteLine($"[dispatch] FAIL — stdin input is not valid JSON: {error}");
                return ExitCodes.BadArgs;
            }
        }
        else if (invocation.FilePath is { } filePath)
        {
            string text;
            try
            {
                text = File.ReadAllText(filePath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Console.Error.WriteLine($"[dispatch] FAIL — --file: cannot read '{filePath}': {exception.Message}");
                return ExitCodes.BadArgs;
            }

            text = text.Trim();
            if (text.Length == 0)
            {
                Console.Error.WriteLine($"[dispatch] FAIL — --file: '{filePath}' contains no JSON.");
                return ExitCodes.BadArgs;
            }

            if (!TryParseJson(text, out input, out var error))
            {
                Console.Error.WriteLine($"[dispatch] FAIL — --file: '{filePath}' is not valid JSON: {error}");
                return ExitCodes.BadArgs;
            }
        }
        else if (invocation.PayloadPieces.Count > 0)
        {
            var payload = invocation.PayloadPieces.Count == 1
                ? invocation.PayloadPieces[0]
                : PayloadRecovery.JoinSplitArgs(invocation.PayloadPieces);

            var parsed = PayloadRecovery.TryParseJson(payload, out var inlineInput, out var inlineError);
            var recovered = false;
            if (!parsed)
            {
                // Quote-mangling recovery (ISS-013): first the raw command line
                // (when the quotes survive), then the flat eaten-quote repair.
                var slice = PayloadRecovery.SliceFromCommandLine(rawCommandLine, "dispatch", commandId);
                if (slice is not null)
                {
                    parsed = PayloadRecovery.TryParseJson(slice, out var recoveredInput, out _);
                    if (parsed)
                    {
                        inlineInput = recoveredInput;
                    }
                }

                if (!parsed)
                {
                    var repaired = PayloadRecovery.RepairPowerShellEatenQuotes(payload);
                    if (repaired is not null)
                    {
                        parsed = PayloadRecovery.TryParseJson(repaired, out var repairedInput, out _);
                        if (parsed)
                        {
                            inlineInput = repairedInput;
                        }
                    }
                }

                recovered = parsed;
            }

            if (!parsed)
            {
                Console.Error.WriteLine($"[dispatch] FAIL — input is not valid JSON: {inlineError}");
                Console.Error.WriteLine("[dispatch] hint — shells (notably Windows PowerShell 5.1) mangle inline JSON quoting; prefer: t2d dispatch <id> --file payload.json (or pipe it via --stdin).");
                return ExitCodes.BadArgs;
            }

            if (recovered)
            {
                Console.Error.WriteLine("[dispatch] note — the inline payload was shell-mangled and was recovered; prefer --file <path> / --stdin for reliable quoting.");
            }

            input = inlineInput;
        }
        else
        {
            input = JsonSerializer.SerializeToElement(new { });
        }

        using var client = new PipeClient();
        PipeResponse response;
        try
        {
            response = await client.RequestAsync(commandId, input, cancellation).ConfigureAwait(false);
        }
        catch (BridgeException exception)
        {
            Console.Error.WriteLine($"[dispatch] FAIL — {exception.Message}");
            return ExitCodes.BridgeUnavailable;
        }

        if (response.Ok)
        {
            Console.WriteLine(response.Output is { } output ? JsonSerializer.Serialize(output, Json.Indented) : "{}");
            return ExitCodes.Success;
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = false,
            error = response.Error ?? "CommandFailed",
            message = response.Message ?? "Command failed.",
        }, Json.Indented));
        Console.Error.WriteLine($"[dispatch] FAIL — {response.Error}: {response.Message}");
        return ExitCodes.CommandFailed;
    }

    private static bool TryParseJson(string text, out JsonElement parsed, out string? error)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            parsed = document.RootElement.Clone();
            error = null;
            return true;
        }
        catch (JsonException exception)
        {
            parsed = default;
            error = exception.Message;
            return false;
        }
    }
}
