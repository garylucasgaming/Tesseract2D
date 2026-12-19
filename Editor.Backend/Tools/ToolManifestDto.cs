using Editor.Backend.Settings;

namespace Editor.Backend.Tools;

/// <summary>
/// Runtime shape of a tool manifest. Compiled built-ins and project-local tools use
/// the same shape; only the loader reads tool.json/views.json.
/// </summary>
public sealed record ToolManifestDto
{
    public string Id { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public int ApiVersion { get; init; } = 1;

    public string Surface { get; init; } = "declarative";

    public string Dock { get; init; } = "right";

    /// <summary>
    /// Whether the tool may be docked into the editor shell DOM. False means
    /// the tool is float-only and always owns a native window.
    /// </summary>
    public bool Dockable { get; init; } = true;

    public IReadOnlyList<string> Permissions { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Commands { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Events { get; init; } = Array.Empty<string>();

    public IReadOnlyList<ToolViewDto> Views { get; init; } = Array.Empty<ToolViewDto>();

    public IReadOnlyList<ToolContributedCommandDto> ContributedCommands { get; init; }
        = Array.Empty<ToolContributedCommandDto>();

    public string? Icon { get; init; }

    public string? Menu { get; init; }

    /// <summary>
    /// Optional default position in the pinned tools strip from tool.json. Absent
    /// means the tool is not pinned by default.
    /// </summary>
    public int? PinOrder { get; init; }

    /// <summary>
    /// Palette grouping category from tool.json. The loader defaults absent
    /// values to <c>General</c>; loaders that build manifests directly may leave
    /// it null and consumers fall back to <c>General</c>.
    /// </summary>
    public string? Category { get; init; }

    public bool DefaultVisible { get; init; }

    /// <summary>
    /// Practical size from tool.json, used only when there is no saved geometry.
    /// </summary>
    public WindowGeometryDto? DefaultGeometry { get; init; }

    /// <summary>
    /// Optional native floor from tool.json. Zero means that axis uses the host
    /// default; positive values are validated by ToolManifestLoader.
    /// </summary>
    public int MinWidth { get; init; }

    public int MinHeight { get; init; }

    // Populated by ToolCommands when listing tools; never read from tool.json.
    public bool IsOpen { get; init; }

    public bool IsVisible { get; init; }

    public WindowGeometryDto? Geometry { get; init; }

    public bool IsDocked { get; init; }

    public bool IsDockable { get; init; } = true;
}
