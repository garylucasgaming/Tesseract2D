using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Engine.Core.Serialization;

namespace Editor.Backend.Projects;

/// <summary>
/// Registers project-level settings and persistence commands:
/// <c>project.rendering.get</c>/<c>project.rendering.set</c> expose the
/// manifest's authored target resolution (<c>Rendering.TargetWidth/Height</c> —
/// the aspect ratio the viewport letterboxes to) and the lightmap resolution
/// setting (<c>Rendering.LightmapFullResolution</c>) and the play cursor
/// setting (<c>Rendering.ShowCursorInPlay</c>), applying changes to the
/// live host context as well as disk, and <c>project.save</c> persists the
/// manifest. None of these mutate the scene.
/// </summary>
public static class ProjectSettingsCommands
{
    private const int MaxTargetDimension = 16384;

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
                "project.rendering.get",
                "Get Project Rendering",
                Array.Empty<string>(),
                Array.Empty<string>()),
            (_, _) => Serialize(GetRendering(session)));

        catalog.Register(
            CreateMetadata(
                "project.rendering.set",
                "Set Project Rendering",
                new[] { "targetWidth", "targetHeight" },
                new[] { EditorEventTypes.ProjectSettingsChanged }),
            (input, _) =>
            {
                var request = Deserialize<SetRenderingRequest>(input);
                return Serialize(SetRendering(session, request));
            });

        catalog.Register(
            CreateMetadata(
                "project.save",
                "Save Project",
                Array.Empty<string>(),
                Array.Empty<string>()),
            (_, _) => Serialize(SaveProject(session)));
    }

    private static ProjectRenderingDto GetRendering(EditorSceneSession session)
    {
        var manifest = session.RequireProjectManifest();
        manifest.Rendering ??= new RenderingSettingsDto();
        return new ProjectRenderingDto(
            manifest.Rendering.TargetWidth,
            manifest.Rendering.TargetHeight,
            manifest.Rendering.LightmapFullResolution,
            manifest.Rendering.ShowCursorInPlay);
    }

    private static ProjectRenderingDto SetRendering(EditorSceneSession session, SetRenderingRequest request)
    {
        ValidateTargetDimension(request.TargetWidth, nameof(request.TargetWidth));
        ValidateTargetDimension(request.TargetHeight, nameof(request.TargetHeight));

        var manifest = session.RequireProjectManifest();
        manifest.Rendering ??= new RenderingSettingsDto();
        manifest.Rendering.TargetWidth = request.TargetWidth;
        manifest.Rendering.TargetHeight = request.TargetHeight;
        // Omitted field keeps the authored value (older callers send only the
        // resolution pair).
        if (request.LightmapFullResolution is { } lightmapFullResolution)
            manifest.Rendering.LightmapFullResolution = lightmapFullResolution;
        if (request.ShowCursorInPlay is { } showCursorInPlay)
            manifest.Rendering.ShowCursorInPlay = showCursorInPlay;

        session.ApplyProjectManifest(manifest);
        session.SaveProjectManifest();
        return new ProjectRenderingDto(
            request.TargetWidth,
            request.TargetHeight,
            manifest.Rendering.LightmapFullResolution,
            manifest.Rendering.ShowCursorInPlay);
    }
    private static ProjectSaveDto SaveProject(EditorSceneSession session)
    {
        var manifestPath = session.SaveProjectManifest();
        return new ProjectSaveDto(session.RequireProjectRootPath(), manifestPath);
    }

    private static void ValidateTargetDimension(int value, string field)
    {
        if (value <= 0 || value > MaxTargetDimension)
        {
            throw new ArgumentException(
                $"'{field}' must be between 1 and {MaxTargetDimension}.", field);
        }
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { "project:read", "project:manage" },
            Undoable: false,
            MutatesScene: false);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class SetRenderingRequest
    {
        public int TargetWidth { get; set; }
        public int TargetHeight { get; set; }

        /// <summary>Null keeps the authored value (older callers send only the
        /// resolution pair).</summary>
        public bool? LightmapFullResolution { get; set; }

        /// <summary>Null keeps the authored value (older callers send only the
        /// resolution pair).</summary>
        public bool? ShowCursorInPlay { get; set; }
    }
}

/// <summary>Authored viewport target resolution, lighting resolution and play
/// cursor settings from the project manifest.</summary>
public sealed record ProjectRenderingDto(
    int TargetWidth,
    int TargetHeight,
    bool LightmapFullResolution,
    bool ShowCursorInPlay);

/// <summary>Result of <c>project.save</c>.</summary>
public sealed record ProjectSaveDto(string RootPath, string ManifestPath);
