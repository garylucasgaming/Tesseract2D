using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Scenes;

namespace Editor.Backend.Builds;

/// <summary>
/// Registers the Build tool commands. Packaging writes only under the project's
/// <c>Build/</c> folder: no scene mutation, no undo entry, and no dirty flag.
/// </summary>
public static class BuildCommands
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
        EditorSceneSession session,
        IProjectBuildService builds)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(builds);

        catalog.Register(
            CreateMetadata(
                "build.targets.list",
                "List Build Targets",
                Array.Empty<string>(),
                "project:read"),
            (_, _) =>
            {
                var platforms = session.RequireProjectManifest().TargetPlatforms;
                return Serialize(builds.ListTargets(platforms));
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
