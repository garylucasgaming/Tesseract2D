using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Projects;

/// <summary>
/// Registers the project lifecycle commands. These commands are not scene
/// mutations, so they never mark the editor dirty or create undo entries.
/// </summary>
public static class ProjectCommands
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

    public static void Register(
        CommandCatalog catalog,
        ProjectService projects,
        Func<string?>? currentProjectRoot = null,
        Action? closeProject = null,
        Func<string?>? pickFolder = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(projects);

        catalog.Register(
            CreateMetadata(
                "project.open",
                "Open Project",
                new[] { "rootPath" },
                new[] { EditorEventTypes.ProjectOpened },
                "project:read"),
            (input, _) =>
            {
                var request = Deserialize<OpenProjectRequest>(input);
                if (string.IsNullOrWhiteSpace(request.RootPath))
                {
                    throw new ArgumentException("A project root path is required.", nameof(request.RootPath));
                }

                var info = Run(() => projects.OpenAsync(request.RootPath!));
                return Serialize(info);
            });

        catalog.Register(
            CreateMetadata(
                "project.create",
                "Create Project",
                new[] { "parentDirectory", "projectName" },
                new[] { EditorEventTypes.ProjectCreated },
                "project:manage"),
            (input, _) =>
            {
                var request = Deserialize<CreateProjectRequest>(input);
                var info = Run(() => projects.CreateAsync(
                    request.ParentDirectory!,
                    request.ProjectName!,
                    request.TargetPlatforms,
                    request.AiSetup));
                return Serialize(info);
            });

        catalog.Register(
            CreateMetadata(
                "project.delete",
                "Delete Project",
                new[] { "rootPath" },
                new[] { EditorEventTypes.ProjectDeleted },
                "project:manage"),
            (input, _) =>
            {
                var request = Deserialize<DeleteProjectRequest>(input);
                if (string.IsNullOrWhiteSpace(request.RootPath))
                {
                    throw new ArgumentException("A project root path is required.", nameof(request.RootPath));
                }

                var rootPath = Path.GetFullPath(request.RootPath!);
                Run(() => projects.DeleteToRecycleBinAsync(rootPath));
                return Serialize(new { rootPath });
            });

        catalog.Register(
            CreateMetadata(
                "project.recent",
                "List Recent Projects",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "project:read",
                outputType: "array"),
            (_, _) => Serialize(Run(() => projects.GetRecentAsync())));

        catalog.Register(
            CreateMetadata(
                "project.close",
                "Close Project",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "project:manage",
                outputType: "object"),
            (_, _) =>
            {
                var rootPath = currentProjectRoot?.Invoke();
                if (string.IsNullOrWhiteSpace(rootPath) || closeProject is null)
                {
                    throw new InvalidOperationException("No project is open.");
                }

                // The host owns the session teardown (scene host, watchers,
                // gameplay assembly); the command only guards and delegates.
                closeProject();
                return Serialize(new { rootPath });
            });

        // Folder picker seam: the host injects a native Windows dialog (see
        // Engine.Frontend Shell/FolderPicker); the backend only forwards the
        // result so the launcher/editor UIs stay free of shell interop.
        catalog.Register(
            CreateMetadata(
                "project.pickFolder",
                "Pick Folder",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "project:read"),
            (_, _) =>
            {
                if (pickFolder is null)
                {
                    throw new InvalidOperationException("No folder picker is available in this host.");
                }

                return Serialize(new { path = pickFolder() });
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string permission,
        string outputType = "object")
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = outputType }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: false);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private static T Run<T>(Func<Task<T>> action)
        => action().GetAwaiter().GetResult();

    private static void Run(Func<Task> action)
        => action().GetAwaiter().GetResult();

    private sealed class OpenProjectRequest
    {
        public string? RootPath { get; set; }
    }

    private sealed class CreateProjectRequest
    {
        public string? ParentDirectory { get; set; }

        public string? ProjectName { get; set; }

        public List<string>? TargetPlatforms { get; set; }

        public bool AiSetup { get; set; }
    }

    private sealed class DeleteProjectRequest
    {
        public string? RootPath { get; set; }
    }
}
