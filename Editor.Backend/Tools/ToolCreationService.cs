using System.Text.Json;
using System.Text.Json.Serialization;
using Editor.Backend.Settings;

namespace Editor.Backend.Tools;

/// <summary>
/// Wizard input for <c>tools.create</c>. Mirrors the tool.json surface the wizard
/// v1 supports: no <c>contributes</c>, no pin order or size floors — those stay
/// hand-editable in tool.json.
/// </summary>
public sealed record CreateToolRequest
{
    public string? Id { get; init; }

    public string? Title { get; init; }

    public string? Icon { get; init; }

    public string? Menu { get; init; }

    /// <summary>One of left/right/top/bottom/center; blank defaults to right.</summary>
    public string? Dock { get; init; }

    /// <summary>declarative or react; blank defaults to declarative.</summary>
    public string? Surface { get; init; }

    /// <summary>Inline declarative views; rejected for the react surface.</summary>
    public List<ToolViewDto>? Views { get; init; }

    public bool? DefaultVisible { get; init; }

    public WindowGeometryDto? DefaultGeometry { get; init; }
}

/// <summary>
/// Creates a project-local tool from wizard input: validates the id, writes
/// <c>&lt;projectToolsRoot&gt;/&lt;id&gt;/tool.json</c> (inline views, single-file
/// bundle like the built-ins) plus a stub README documenting the extend-in-code
/// path, then reloads the registry. Validation mirrors ToolManifestLoader rules
/// and the written manifest is round-tripped through the normal load path, so a
/// successful create always publishes cleanly.
/// </summary>
public sealed class ToolCreationService
{
    // Mirrors ToolManifestLoader's supported sets; the round-trip load below is
    // the authoritative gate, these exist to fail before anything is written.
    private static readonly HashSet<string> SupportedSurfaces = new(StringComparer.Ordinal)
    {
        "declarative", "react",
    };

    private static readonly HashSet<string> SupportedDocks = new(StringComparer.Ordinal)
    {
        "left", "right", "top", "bottom", "center",
    };

    private static readonly HashSet<string> SupportedViewKinds = new(StringComparer.Ordinal)
    {
        "button", "list", "form", "keyValueGrid", "status",
    };

    private static readonly JsonSerializerOptions ManifestWriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    private readonly ToolRegistry _registry;

    public ToolCreationService(ToolRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        _registry = registry;
    }

    public ToolManifestDto Create(CreateToolRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var id = RequireId(request);
        var surface = string.IsNullOrWhiteSpace(request.Surface) ? "declarative" : request.Surface;
        var dock = string.IsNullOrWhiteSpace(request.Dock) ? "right" : request.Dock;
        Require(SupportedSurfaces.Contains(surface!), $"surface '{surface}' is not supported.");
        Require(SupportedDocks.Contains(dock!), $"dock '{dock}' is not supported.");
        Require(!string.IsNullOrWhiteSpace(request.Title), "title must be a non-blank string.");
        Require(
            surface != "react" || request.Views is not { Count: > 0 },
            "views are only supported for the declarative surface.");

        var views = ValidateViews(request.Views);

        var toolsRoot = _registry.ProjectDirectories.FirstOrDefault();
        Require(
            !string.IsNullOrWhiteSpace(toolsRoot),
            "No project tools directory is configured; open a project first.");

        Require(
            !_registry.BuiltInIds.Contains(id),
            $"Built-in tool id '{id}' cannot be reused by a project tool.");
        Require(
            !_registry.Manifests.Any(manifest => string.Equals(manifest.Id, id, StringComparison.Ordinal)),
            $"A tool with id '{id}' already exists.");

        var toolDirectory = Path.Combine(toolsRoot!, id);
        Require(!Directory.Exists(toolDirectory), $"Tool directory '{toolDirectory}' already exists.");

        var file = new ToolManifestFileDto
        {
            Id = id,
            Title = request.Title!.Trim(),
            ApiVersion = 1,
            Surface = surface,
            Dock = dock,
            Icon = string.IsNullOrWhiteSpace(request.Icon) ? null : request.Icon,
            Menu = string.IsNullOrWhiteSpace(request.Menu) ? null : request.Menu,
            Views = views.Count == 0 ? null : views,
            DefaultVisible = request.DefaultVisible,
            DefaultGeometry = request.DefaultGeometry,
        };

        Directory.CreateDirectory(toolDirectory);
        var toolJsonPath = Path.Combine(toolDirectory, "tool.json");
        File.WriteAllText(toolJsonPath, JsonSerializer.Serialize(file, ManifestWriteOptions));
        File.WriteAllText(Path.Combine(toolDirectory, "README.md"), BuildReadme(file));

        // The written manifest must round-trip through the normal load path; a
        // failure (never expected after the checks above) removes the directory.
        ToolManifestDto manifest;
        try
        {
            manifest = ToolManifestLoader.LoadFile(toolJsonPath);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            TryDeleteDirectory(toolDirectory);
            throw;
        }

        _registry.Reload();
        return manifest;
    }

    private static string RequireId(CreateToolRequest request)
    {
        var id = request.Id;
        Require(!string.IsNullOrWhiteSpace(id), "id must be a non-blank string.");
        Require(
            id!.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'),
            "id must be a slug of [a-z0-9-].");
        return id;
    }

    private static List<ToolViewDto> ValidateViews(List<ToolViewDto>? declaredViews)
    {
        var views = declaredViews is { } values
            ? values
            : new List<ToolViewDto>();
        for (var index = 0; index < views.Count; index++)
        {
            Require(!string.IsNullOrWhiteSpace(views[index].Kind), $"views[{index}].kind is required.");
            Require(SupportedViewKinds.Contains(views[index].Kind),
                $"views[{index}].kind '{views[index].Kind}' is not supported.");
        }

        return views;
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Invalid tool create request: {reason}");
        }
    }

    private static string BuildReadme(ToolManifestFileDto file)
        => $"""
        # {file.Title}

        Created by the Tool Creation Wizard. `tool.json` declares this tool; the
        backend re-reads it on every `tools.reload`.

        ## Extending this tool in code

        - A `surface: "react"` tool renders a placeholder until a component is
          registered in `REAL_TOOL_BODIES`
          (`Engine.Frontend/frontend/src/components/ToolHost.jsx`), keyed by the id
          `{file.Id}`.
        - `commands` and `events` in `tool.json` declare what the tool may call and
          listen for; required rights go in `permissions`.
        - Declarative views (`button`, `list`, `form`, `keyValueGrid`, `status`) are
          declared inline in `views` and need no code.
        - There is no codegen and no `contributes` section: tier-3 handler
          assemblies stay design-only (see `docs/NODE_TOOL_PLAN.md`).
        """;

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort only; the original validation error is the one to keep.
        }
    }

    private sealed class ToolManifestFileDto
    {
        public string? Id { get; init; }

        public string? Title { get; init; }

        public int ApiVersion { get; init; }

        public string? Surface { get; init; }

        public string? Dock { get; init; }

        public bool? Dockable { get; init; }

        public string? Icon { get; init; }

        public string? Menu { get; init; }

        public List<ToolViewDto>? Views { get; init; }

        public bool? DefaultVisible { get; init; }

        public WindowGeometryDto? DefaultGeometry { get; init; }
    }
}
