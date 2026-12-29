using T2D.Cli;
using T2D.Cli.Mcp;

// t2d — command-line and MCP bridge for the Tesseract2D editor's local AI
// command pipe (Editor.Backend/Ai/AiCommandHost.cs). Thin client: zero
// references into the repo; the only contract is the JSON-lines protocol.
//
// Arg parsing follows the repo's existing CLI style (see tools/smoke/SmokePass/
// Program.cs): manual parsing, [verb]-prefixed console lines, stderr for
// diagnostics, and the same exit-code scheme (ExitCodes.cs).

var cancellation = ConsoleCancellation();

if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine(Usage());
    return args.Length == 0 ? ExitCodes.BadArgs : ExitCodes.Success;
}

if (args.Contains("--version") || args[0] is "version" or "--version")
{
    Console.WriteLine($"t2d {typeof(PipeClient).Assembly.GetName().Version?.ToString(3)} — Tesseract2D editor bridge client");
    return ExitCodes.Success;
}

var verb = args[0];
var rest = args.Skip(1).ToArray();

switch (verb)
{
    case "doctor":
        return await DoctorCommand.RunAsync(cancellation).ConfigureAwait(false);

    case "describe" when rest.Length <= 1:
        return await DescribeCommand.RunAsync(rest.Length == 1 ? rest[0] : null, cancellation).ConfigureAwait(false);

    case "dispatch":
        // rest may carry a shell-mangled inline payload (ISS-013); DispatchCommand
        // recovers it from the raw command line and also supports --file/--stdin.
        return await DispatchCommand.RunAsync(rest, Environment.CommandLine, cancellation).ConfigureAwait(false);

    case "manifest" when rest.Length <= 2 && ParseOutPath(rest) is { } manifestPath:
        return await ManifestCommand.RunAsync(manifestPath, cancellation).ConfigureAwait(false);

    case "mcp-config" when rest.Length == 0:
        return McpConfigCommand.Run();

    case "serve-mcp" when rest.Length == 0:
        return await T2dMcpServer.RunAsync(rest, cancellation).ConfigureAwait(false);

    case "pixelart" when rest.Length >= 1:
        // Offline pixelgrid.v1 surface: reads .pxgrid.yaml files directly from
        // disk — the only verbs that work without the editor running.
        return PixelArtCommands.Run(rest);

    default:
        Console.Error.WriteLine($"[t2d] FAIL — unknown or malformed invocation: '{string.Join(' ', args)}'");
        Console.Error.WriteLine(Usage());
        return ExitCodes.BadArgs;
}

/// <summary>Parses the manifest's optional --out flag ("--out path" or "--out=path"); null otherwise.</summary>
static string? ParseOutPath(string[] args)
{
    for (var index = 0; index < args.Length; index++)
    {
        if (args[index] == "--out" && index + 1 < args.Length)
        {
            return args[index + 1];
        }

        if (args[index].StartsWith("--out=", StringComparison.Ordinal))
        {
            return args[index]["--out=".Length..];
        }
    }

    return args.Length == 0 ? string.Empty : null;
}

/// <summary>Ctrl+C support for the long-running verbs; harmless for one-shots.</summary>
static CancellationToken ConsoleCancellation()
{
    var source = new CancellationTokenSource();
    Console.CancelKeyPress += (_, eventArguments) =>
    {
        eventArguments.Cancel = true;
        source.Cancel();
    };
    return source.Token;
}

static string Usage() => """
    t2d — AI bridge client for the Tesseract2D editor.

    The editor exposes its full command surface over a local named pipe
    (t2d-editor-ai-bridge, JSON-lines). This tool connects to it, and the
    Tesseract2D editor must be running for every verb except --help and the
    offline 'pixelart' subcommands (which read .pxgrid.yaml files directly
    from disk using plain filesystem paths).

    Verbs:
      doctor                     check pipe, command catalog, and project state
      describe [prefix]          list editor commands (id, title, mutability), filtered by id prefix
      dispatch <commandId> [jsonInput]
                                 one-shot command dispatch; prints raw output JSON
      dispatch <commandId> --file <path> | --stdin
                                 same, but the JSON input is read from a file or
                                 piped stdin ('-' as the --file path also means
                                 stdin) — avoids shell quote mangling and the
                                 ~8KB Windows command-line length limit
      manifest [--out <path>]    write the full command surface as a JSON manifest
                                 (default: ./t2d-command-manifest.json)
      mcp-config                 print ready-to-paste MCP client config snippets
      serve-mcp                  run the MCP stdio server for AI agents
      pixelart validate <file>   load + validate a .pxgrid.yaml file (offline,
                                 filesystem path); prints a summary or the
                                 structured validation errors
      pixelart info <file>       offline structural summary: palette tokens,
                                 cell ids, tile ids + sizes, tilemap dims,
                                 animations
      pixelart export <file> --out <png> --cell <id> | --tile <id> | --tilemap |
                                 --sheet [--strip horizontal|vertical|grid]
                                 [--grid-columns n]
                                 offline render of one selection to a PNG file
      pixelart patch <file> --cell <id> --rows <rowsFile | ->
                                 offline replace of one cell's ASCII rows from
                                 a text file or stdin ('-'); writes only when
                                 the patched file validates + round-trips
      version                    print the tool version

    Exit codes: 0 ok · 1 bad arguments · 2 editor bridge unreachable · 3 command/check failed.
    Notes: T2D_DISABLE_AI_BRIDGE=1 in the editor disables the pipe; the bridge is
    local-machine only and unauthenticated — treat it as a trusted local tool.
    """;
