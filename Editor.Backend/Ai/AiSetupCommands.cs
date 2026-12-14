using System.Text.Json;
using Editor.Backend.Commands;

namespace Editor.Backend.Ai;

/// <summary>
/// Registers the one-click AI setup command. It is a project-level mutation
/// (writes into the project root, never the scene), so it never marks the
/// editor dirty and respects the editor-mode guard by not mutating the scene.
/// </summary>
public static class AiSetupCommands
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

    public static void Register(CommandCatalog catalog, AiSetupService service, Func<string?> projectRoot)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(projectRoot);

        catalog.Register(
            new CommandMetadata(
                Id: "ai.setup",
                Title: "Set Up AI Tools (MCP/CLI)",
                InputSchema: JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new
                    {
                        skipDoctor = new { type = "boolean" },
                    },
                }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "project:manage" },
                Undoable: false,
                MutatesScene: false,
                // ai.setup writes AGENTS.md, the command manifest and skill
                // stubs into the project root — a file-writing command.
                MutatesFiles: true,
                // Runs child processes (doctor/PATH probe) and file IO; no GL
                // affinity, so the dispatcher may run it off the message loop.
                RunsOnWorker: true),
            (input, _) =>
            {
                var root = projectRoot();
                if (string.IsNullOrWhiteSpace(root))
                {
                    throw new InvalidOperationException("No project is open.");
                }

                var request = input.Deserialize<SetupRequest>(InputOptions) ?? new SetupRequest();
                var result = service.RunSetup(root, request.SkipDoctor);
                return JsonSerializer.SerializeToElement(result, OutputOptions);
            });
    }

    private sealed class SetupRequest
    {
        public bool SkipDoctor { get; set; }
    }
}
