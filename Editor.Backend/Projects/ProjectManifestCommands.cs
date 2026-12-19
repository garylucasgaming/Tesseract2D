using System.Text.Json;
using Editor.Backend.Builds;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Engine.Core.Serialization;

namespace Editor.Backend.Projects;

/// <summary>
/// Registers the Project Settings tool commands over the project manifest:
/// <c>project.manifest.get</c> projects the loaded manifest into a DTO and
/// <c>project.manifest.save</c> applies the edited projection back onto the
/// loaded manifest before persisting it. The save path is a strict
/// load-modify-save of the full manifest instance (only the fields the tool
/// exposes are assigned, so unexposed members such as <c>AssetRegistry</c> and
/// <c>Editor.PanelState</c> survive untouched), and the disk write goes through
/// <see cref="EditorSceneSession.SaveProjectManifest"/>, which keeps the BF41
/// <c>ProjectManifest.FormatVersion</c> stamp via <c>ProjectManifestSerializer</c>.
/// Neither command mutates the scene.
/// </summary>
public static class ProjectManifestCommands
{
    private const int MaxTargetDimension = 16384;
    private const int MaxGridSize = 4096;

    /// <summary>Build platforms the settings tool can toggle. Validation and
    /// normalization are owned by <see cref="BuildTargets.TryNormalizePlatform"/>,
    /// which accepts platform spellings ("Desktop") and build-target ids
    /// ("desktopgl") alike and canonicalizes them; unknown values are dropped
    /// (the manifest may still carry other values).</summary>
    public static readonly IReadOnlyList<string> KnownPlatforms =
        BuildTargets.AcceptedPlatforms;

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
                "project.manifest.get",
                "Get Project Settings",
                Array.Empty<string>(),
                Array.Empty<string>()),
            (_, _) => Serialize(Project(session)));

        catalog.Register(
            CreateMetadata(
                "project.manifest.save",
                "Save Project Settings",
                new[] { "project" },
                new[] { EditorEventTypes.ProjectSettingsChanged }),
            (input, _) =>
            {
                if (!input.TryGetProperty("project", out var projectElement) ||
                    projectElement.ValueKind != JsonValueKind.Object)
                {
                    throw new ArgumentException("Project settings are required.", nameof(input));
                }

                var draft = projectElement.Deserialize<ProjectManifestDto>(InputOptions)
                    ?? throw new ArgumentException("Project settings are required.", nameof(input));
                return Serialize(Save(session, draft));
            });
    }

    private static ProjectManifestDto Project(EditorSceneSession session)
    {
        var manifest = RequireManifest(session);
        return ProjectManifestDto.From(manifest);
    }

    private static ProjectManifestDto Save(EditorSceneSession session, ProjectManifestDto draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var manifest = RequireManifest(session);

        // Load-modify-save of the full manifest instance: every assignment below
        // targets a field the tool exposes. AssetRegistry, Editor.PanelState,
        // EngineVersion and the backend-owned LastUsedScene/RegisteredScenes
        // never pass through the draft, so they keep their authored values.
        if (draft.ProjectName is { } projectName)
            manifest.ProjectName = projectName;
        if (draft.StartupScene is { } startupScene)
            manifest.StartupScene = startupScene;

        if (draft.TargetPlatforms is { } platforms)
        {
            // Normalize through BuildTargets so platform spellings and build
            // target ids ("desktopgl") are accepted aliases for the same target.
            var sanitized = new List<string>();
            foreach (var platform in platforms)
            {
                if (!BuildTargets.TryNormalizePlatform(platform, out var canonical))
                {
                    continue;
                }

                if (!sanitized.Contains(canonical))
                {
                    sanitized.Add(canonical);
                }
            }

            // An empty build target set would leave the build tool without
            // targets; fall back to the manifest default like CreateInitialManifest.
            manifest.TargetPlatforms = sanitized.Count > 0
                ? sanitized
                : new List<string> { "Desktop" };
        }

        if (draft.Rendering is { } rendering)
        {
            manifest.Rendering ??= new RenderingSettingsDto();
            if (rendering.GraphicsBackend is { } graphicsBackend)
                manifest.Rendering.GraphicsBackend = graphicsBackend;
            if (rendering.TargetWidth is { } targetWidth)
            {
                ValidateTargetDimension(targetWidth, nameof(rendering.TargetWidth));
                manifest.Rendering.TargetWidth = targetWidth;
            }

            if (rendering.TargetHeight is { } targetHeight)
            {
                ValidateTargetDimension(targetHeight, nameof(rendering.TargetHeight));
                manifest.Rendering.TargetHeight = targetHeight;
            }

            if (rendering.ShowCursorInPlay is { } showCursorInPlay)
                manifest.Rendering.ShowCursorInPlay = showCursorInPlay;
        }

        if (draft.Editor is { } editor)
        {
            manifest.Editor ??= new EditorPreferencesDto();
            if (editor.GridSizeX is { } gridSizeX)
            {
                ValidateGridSize(gridSizeX, nameof(editor.GridSizeX));
                manifest.Editor.GridSizeX = gridSizeX;
            }

            if (editor.GridSizeY is { } gridSizeY)
            {
                ValidateGridSize(gridSizeY, nameof(editor.GridSizeY));
                manifest.Editor.GridSizeY = gridSizeY;
            }

            if (editor.ShowGrid is { } showGrid)
                manifest.Editor.ShowGrid = showGrid;
            if (editor.GizmoMode is { } gizmoMode)
                manifest.Editor.GizmoMode = gizmoMode;
        }

        if (draft.AudioMixer is { } audioMixer)
            manifest.AudioMixer = audioMixer;
        if (draft.AudioSoftwareMixing is { } audioSoftwareMixing)
            manifest.AudioSoftwareMixing = audioSoftwareMixing;

        if (draft.Content is { } content)
        {
            manifest.Content ??= new ContentSettingsDto();
            if (content.ContentRoot is { } contentRoot)
                manifest.Content.ContentRoot = contentRoot;
            if (content.AssetsRoot is { } assetsRoot)
                manifest.Content.AssetsRoot = assetsRoot;
            if (content.ScriptSourceRoot is { } scriptSourceRoot)
                manifest.Content.ScriptSourceRoot = scriptSourceRoot;
            if (content.ScriptOutputRoot is { } scriptOutputRoot)
                manifest.Content.ScriptOutputRoot = scriptOutputRoot;
            if (content.ScenesRoot is { } scenesRoot)
                manifest.Content.ScenesRoot = scenesRoot;
            if (content.DatabasesRoot is { } databasesRoot)
                manifest.Content.DatabasesRoot = databasesRoot;
            if (content.TargetPlatform is { } targetPlatform)
                manifest.Content.TargetPlatform = targetPlatform;
        }

        if (draft.Physics is { } physics && physics.CategoryNames is { } categoryNames)
        {
            manifest.Physics ??= new PhysicsSettingsDto();
            manifest.Physics.CategoryNames = new List<string?>(categoryNames);
        }

        session.ApplyProjectManifest(manifest);
        session.SaveProjectManifest();
        return ProjectManifestDto.From(manifest);
    }

    private static ProjectManifest RequireManifest(EditorSceneSession session)
    {
        var manifest = session.RequireProjectManifest();
        manifest.Rendering ??= new RenderingSettingsDto();
        manifest.Editor ??= new EditorPreferencesDto();
        manifest.Content ??= new ContentSettingsDto();
        manifest.Physics ??= new PhysicsSettingsDto();
        return manifest;
    }

    private static void ValidateTargetDimension(int value, string field)
    {
        if (value <= 0 || value > MaxTargetDimension)
        {
            throw new ArgumentException(
                $"'{field}' must be between 1 and {MaxTargetDimension}.", field);
        }
    }

    private static void ValidateGridSize(int value, string field)
    {
        if (value <= 0 || value > MaxGridSize)
        {
            throw new ArgumentException(
                $"'{field}' must be between 1 and {MaxGridSize}.", field);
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

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);
}

/// <summary>
/// Projection of <see cref="ProjectManifest"/> for the Project Settings tool.
/// Nullable members mean "keep the authored value" on save; <c>LastUsedScene</c>
/// and <c>RegisteredScenes</c> are read-only (owned by the backend) and never
/// applied by <c>project.manifest.save</c>.
/// </summary>
public sealed record ProjectManifestDto(
    string? ProjectName,
    string? StartupScene,
    string? LastUsedScene,
    IReadOnlyList<string>? RegisteredScenes,
    IReadOnlyList<string>? TargetPlatforms,
    ProjectManifestRenderingDto? Rendering,
    ProjectManifestEditorDto? Editor,
    string? AudioMixer,
    bool? AudioSoftwareMixing,
    ProjectManifestContentDto? Content,
    ProjectManifestPhysicsDto? Physics)
{
    public static ProjectManifestDto From(ProjectManifest manifest)
        => new(
            manifest.ProjectName,
            manifest.StartupScene,
            manifest.LastUsedScene,
            manifest.RegisteredScenes,
            manifest.TargetPlatforms,
            ProjectManifestRenderingDto.From(manifest.Rendering),
            ProjectManifestEditorDto.From(manifest.Editor),
            manifest.AudioMixer,
            manifest.AudioSoftwareMixing,
            ProjectManifestContentDto.From(manifest.Content),
            ProjectManifestPhysicsDto.From(manifest.Physics));
}

/// <summary>Manifest rendering block the tool exposes (backend, target resolution, play cursor).</summary>
public sealed record ProjectManifestRenderingDto(
    string? GraphicsBackend,
    int? TargetWidth,
    int? TargetHeight,
    bool? ShowCursorInPlay)
{
    public static ProjectManifestRenderingDto From(RenderingSettingsDto rendering)
        => new(rendering.GraphicsBackend, rendering.TargetWidth, rendering.TargetHeight, rendering.ShowCursorInPlay);
}

/// <summary>Simple scalar editor preferences from the manifest (no PanelState).</summary>
public sealed record ProjectManifestEditorDto(
    int? GridSizeX,
    int? GridSizeY,
    bool? ShowGrid,
    string? GizmoMode)
{
    public static ProjectManifestEditorDto From(EditorPreferencesDto editor)
        => new(editor.GridSizeX, editor.GridSizeY, editor.ShowGrid, editor.GizmoMode);
}

/// <summary>Content root paths and the content target platform from the manifest.</summary>
public sealed record ProjectManifestContentDto(
    string? ContentRoot,
    string? AssetsRoot,
    string? ScriptSourceRoot,
    string? ScriptOutputRoot,
    string? ScenesRoot,
    string? DatabasesRoot,
    string? TargetPlatform)
{
    public static ProjectManifestContentDto From(ContentSettingsDto content)
        => new(
            content.ContentRoot,
            content.AssetsRoot,
            content.ScriptSourceRoot,
            content.ScriptOutputRoot,
            content.ScenesRoot,
            content.DatabasesRoot,
            content.TargetPlatform);
}

/// <summary>Editor-side collision category display names (see
/// <see cref="PhysicsSettingsDto"/>; the physics runtime stays name-agnostic).</summary>
public sealed record ProjectManifestPhysicsDto(
    IReadOnlyList<string?>? CategoryNames)
{
    public static ProjectManifestPhysicsDto From(PhysicsSettingsDto physics)
        => new(physics.CategoryNames);
}
