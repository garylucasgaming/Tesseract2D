using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Scenes;
using Engine.Core.Diagnostics;

namespace Editor.Backend.Diagnostics;

/// <summary>
/// Registers the command surface for the Runtime Console debug tool
/// (debug tools plan, Tool 5). The React Console panel polls
/// <c>console.status</c> for the toggle state and live-host availability,
/// drives <c>console.setEnabled</c>, and sends debug command strings through
/// <c>console.exec</c>, which routes them to the live runtime
/// <see cref="Engine.Core.Runtime.GameHost"/> via
/// <see cref="Engine.Core.Runtime.GameHost.TryExecuteCommand"/>.
///
/// The routing seam is the same one the viewport already uses: the
/// session's <see cref="EditorSceneSession.TryGetViewportFrame"/> resolves
/// the one consistent host tuple per frame; when no project scene is open
/// (or the host is being swapped) it reports the host as unreachable
/// instead of inventing a second host lookup.
///
/// Execution is gated on the engine toggle (<c>DebugTools.RuntimeConsole</c>,
/// seeded from <c>TESSERACT2D_TOOL_RUNTIME_CONSOLE</c>, OFF by default)
/// exactly like the profiler and test runner. The host currently accepts
/// <c>scene.reload</c>; unknown commands come back as a structured
/// failure result. Nothing here mutates scenes or creates undo entries.
/// </summary>
public static class RuntimeConsoleCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);

        catalog.Register(
            CreateMetadata(
                "console.status",
                "Runtime Console Status",
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "diagnostics:read" }),
            (_, _) => Serialize(BuildStatus(session)));

        catalog.Register(
            CreateMetadata(
                "console.setEnabled",
                "Set Runtime Console Enabled",
                new[] { "enabled" },
                Array.Empty<string>(),
                new[] { "diagnostics:write" }),
            (input, _) =>
            {
                var request = Deserialize<RuntimeConsoleToggleRequest>(input);
                var enabled = request.Enabled ?? false;
                DebugTools.SetEnabled(DebugTool.RuntimeConsole, enabled);
                return Serialize(BuildStatus(session));
            });

        catalog.Register(
            CreateMetadata(
                "console.exec",
                "Execute Runtime Command",
                new[] { "command" },
                Array.Empty<string>(),
                new[] { "diagnostics:write" }),
            (input, _) =>
            {
                if (!DebugTools.IsEnabled(DebugTool.RuntimeConsole))
                {
                    throw new CommandBlockedException(
                        "The Runtime Console debug tool is disabled; enable it with console.setEnabled " +
                        "(or seed it with TESSERACT2D_TOOL_RUNTIME_CONSOLE).");
                }

                var request = Deserialize<RuntimeConsoleExecRequest>(input);
                var command = request.Command?.Trim();
                if (string.IsNullOrWhiteSpace(command))
                {
                    throw new InvalidOperationException("A runtime command is required.");
                }

                if (!session.TryGetViewportFrame(out var frame))
                {
                    return Serialize(new
                    {
                        ok = false,
                        command,
                        output = "No live runtime host is reachable (no project scene is open).",
                    });
                }

                // The host's own editor command path: false means the command is
                // unknown to the runtime (or its scene has no source path), so it
                // is reported as a structured failure instead of an exception.
                var executed = frame.Host.TryExecuteCommand(command!);
                return Serialize(new
                {
                    ok = executed,
                    command,
                    output = executed
                        ? $"Executed '{command}' on the live runtime host; watch the log for its output."
                        : $"The runtime host did not accept '{command}'. Commands the host accepts today: scene.reload (requires an open scene file).",
                });
            });
    }

    /// <summary>
    /// One polled snapshot: the debug-tool toggle and whether a live runtime
    /// host is currently resolvable through the session's frame seam.
    /// </summary>
    private static object BuildStatus(EditorSceneSession session)
    {
        return new
        {
            Enabled = DebugTools.IsEnabled(DebugTool.RuntimeConsole),
            HostAvailable = session.TryGetViewportFrame(out _),
        };
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string[] permissions)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: permissions,
            Undoable: false,
            MutatesScene: false);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class RuntimeConsoleToggleRequest
    {
        public bool? Enabled { get; set; }
    }

    private sealed class RuntimeConsoleExecRequest
    {
        public string? Command { get; set; }
    }
}
