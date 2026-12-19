namespace Editor.Backend.Settings;

public sealed class UserSettingsDto
{
    public int SchemaVersion { get; set; } = 3;

    /// <summary>
    /// Editor-only color overrides keyed by <see cref="ThemeTokenCatalog.KnownColors"/>.
    /// Values are normalized #RRGGBB or #RRGGBBAA strings.
    /// </summary>
    public Dictionary<string, string> ThemeColors { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Global effect toggles keyed by <see cref="ThemeTokenCatalog.KnownFx"/>. Missing
    /// keys normalize to <c>true</c> so older settings files stay valid. Never
    /// serialized with a scene, entity, or project manifest.
    /// </summary>
    public Dictionary<string, bool> ThemeFx { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["glow"] = true,
        ["bloom"] = true,
        ["viewportAmbientGlow"] = true,
    };

    public List<string> OpenBuiltInToolIds { get; set; } = new();

    /// <summary>
    /// Editor shell pinned tools, in strip order. An empty list means "use the
    /// manifest pinOrder defaults" so the defaults can evolve without
    /// invalidating saved profiles. Project-local tool ids are preserved.
    /// Never serialized with a scene, entity, or project manifest.
    /// </summary>
    public List<string> PinnedToolIds { get; set; } = new();

    public Dictionary<string, WindowGeometryDto> WindowGeometryById { get; set; } = new();

    public Dictionary<string, bool> VisibilityById { get; set; } = new();

    /// <summary>
    /// Per-tool host state, values "native" or "docked". Tool surfaces are
    /// rendered either in a native Photino window or as a DOM panel inside the
    /// editor shell.
    /// </summary>
    public Dictionary<string, string> DockStateById { get; set; } = new();

    /// <summary>
    /// Opaque frontend-owned dock workspace layout JSON (left/right/bottom edges,
    /// split groups, tabs, sizes). Round-trips untouched by the backend.
    /// </summary>
    public string DockLayoutJson { get; set; } = string.Empty;

    public List<RecentProjectDto> RecentProjects { get; set; } = new();

    public Dictionary<string, string> LastUsedSceneByProject { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Editor-only entity icon assignments, keyed by project-relative scene path
    /// and then entity id. Never serialized with a scene or project manifest.
    /// </summary>
    public Dictionary<string, Dictionary<string, EntityIconAssignmentDto>> EntityIconsByScene { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Editor-only sibling order, keyed by project-relative scene path. It is a layout
    /// preference and is never serialized with a scene, entity, or project manifest.
    /// </summary>
    public Dictionary<string, List<string>> HierarchyOrderByScene { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}
