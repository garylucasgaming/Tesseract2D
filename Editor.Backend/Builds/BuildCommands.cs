using System.Diagnostics;
using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Editor.Backend.Builds;

/// <summary>
/// Registers the Build tool commands. Packaging writes only under the project's
/// <c>Build/</c> folder: no scene mutation, no undo entry, and no dirty flag.
/// </summary>
public static class BuildCommands
{
    // Shared with BuildJobCommands so both command families serialize
    // identically (camelCase DTO output, case-insensitive input).
    internal static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    internal static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(
        CommandCatalog catalog,
        EditorSceneSession session,
        IProjectBuildService builds,
        EventBus eventBus)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(builds);
        ArgumentNullException.ThrowIfNull(eventBus);

        // Async build jobs share the same IProjectBuildService instance as the
        // synchronous build.run below — one service owns the packaging flow.
        BuildJobCommands.Register(catalog, session, builds, eventBus);

        // build.targets.list is the launcher's Create Project panel too: with no
        // project open it still returns the full target catalog, availability
        // decided by the toolchain probe alone. With a project open the manifest
        // platform filter applies as before.
        catalog.Register(
            CreateMetadata(
                "build.targets.list",
                "List Build Targets",
                Array.Empty<string>(),
                "project:read"),
            (_, _) =>
            {
                if (session.TryGetProjectManifest(out var manifest) && manifest is not null)
                {
                    return Serialize(builds.ListTargets(manifest.TargetPlatforms));
                }

                return Serialize(builds.ListTargets());
            });

        catalog.Register(
            CreateMetadata(
                "build.run",
                "Build Package",
                new[] { "target" },
                "project:manage",
                requiresEditorMode: true),
            (input, _) =>
            {
                var request = Deserialize<RunBuildRequest>(input);
                if (string.IsNullOrWhiteSpace(request.Target))
                {
                    throw new ArgumentException("A build target is required.", nameof(request.Target));
                }

                var result = builds
                    .BuildAsync(
                        session.RequireProjectRootPath(),
                        session.RequireProjectName(),
                        session.RequireProjectManifest().TargetPlatforms,
                        request.Target!)
                    .GetAwaiter()
                    .GetResult();
                return Serialize(result);
            });

        // Reveals the package in File Explorer. Desktop selects the packaged exe
        // when it exists (opening the output folder otherwise); web/android
        // always reveal the package folder (Build/web needs an HTTP static
        // server — file:// cannot run wasm — and the APK is picked from its
        // folder). The path is re-derived from the project root and target id so
        // the frontend never supplies an absolute path. explorer.exe is launched
        // with UseShellExecute=false: ShellExecuteEx's nested message pump can
        // re-enter WebView2 and fail fast (see ProjectFileCommands
        // .LaunchProcessDefault crash evidence).
        catalog.Register(
            CreateMetadata(
                "build.reveal",
                "Reveal Build Package",
                new[] { "target" },
                "project:read"),
            (input, _) =>
            {
                var request = Deserialize<RunBuildRequest>(input);
                if (string.IsNullOrWhiteSpace(request.Target))
                {
                    throw new ArgumentException("A build target is required.", nameof(request.Target));
                }

                var target = BuildTargets.Find(request.Target)
                    ?? throw new InvalidOperationException($"Unknown build target '{request.Target}'.");
                var projectRoot = session.RequireProjectRootPath();
                var (revealPath, selectPath, artifactFound) = ProjectBuildService.GetRevealTarget(
                    projectRoot,
                    session.RequireProjectName(),
                    target.Id);

                var arguments = selectPath is not null
                    ? $"/select,\"{selectPath}\""
                    : $"\"{revealPath}\"";
                using var explorer = Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                }) ?? throw new InvalidOperationException("Unable to launch 'explorer.exe'.");

                var message = selectPath is not null
                    ? $"Revealed '{Path.GetFileName(selectPath)}' in File Explorer."
                    : artifactFound && string.Equals(target.Id, BuildTargets.Web, StringComparison.OrdinalIgnoreCase)
                        ? $"Revealed '{revealPath}'; serve that folder with a static HTTP server and open the site in a browser (file:// cannot run WebAssembly)."
                        : artifactFound
                            ? $"Revealed '{revealPath}'; the folder contains the APK."
                            : $"No package output was found; opened '{revealPath}' in File Explorer instead.";

                return Serialize(new BuildRevealResultDto(
                    target.Id,
                    artifactFound,
                    revealPath,
                    message));
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string permission,
        bool requiresEditorMode = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: Array.Empty<string>(),
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: false,
            RequiresEditorMode: requiresEditorMode);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class RunBuildRequest
    {
        public string? Target { get; set; }
    }
}
