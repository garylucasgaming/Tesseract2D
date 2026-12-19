using Editor.Backend.Settings;

namespace Editor.Backend.Tools;

/// <summary>
/// Current state of a single open tool window, independent of its manifest.
/// </summary>
public sealed record ToolWindowDto(
    string Id,
    string Title,
    string Surface,
    string Dock,
    string? Icon,
    bool IsVisible,
    WindowGeometryDto? Geometry,
    IReadOnlyList<ToolViewDto> Views)
{
    /// <summary>
    /// Distinguishes one native window instance from a later reopen of the same tool id.
    /// </summary>
    public long Generation { get; init; }

    /// <summary>
    /// Native floor copied from the manifest for this window instance.
    /// </summary>
    public int MinWidth { get; init; }

    public int MinHeight { get; init; }

    /// <summary>
    /// True when the tool is rendered as a panel inside the editor shell DOM
    /// instead of owning a native Photino window.
    /// </summary>
    public bool IsDocked { get; init; }

    public bool IsDockable { get; init; } = true;
}
