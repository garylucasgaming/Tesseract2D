namespace Editor.Backend.Scenes;

/// <summary>
/// Inspector DTO for the <c>NetworkComponent</c> attached to a GameObject
/// (Networking plan Phase 1, React path only). Field names mirror the live
/// component's public properties; the ownership string is the enum name of
/// <c>NetworkComponent.NetworkOwnership</c>.
/// </summary>
public sealed record NetworkComponentDto(
    IReadOnlyList<string> SyncedComponentTypeNames,
    string Ownership,
    float? SyncIntervalOverride);

/// <summary>
/// Input record for <c>network.component.update</c>. The React section always
/// sends all three fields, so a null <see cref="SyncIntervalOverride"/> means
/// "clear the override and use the session default" and a null ownership is
/// rejected as invalid input rather than silently keeping the old value.
/// </summary>
public sealed record NetworkComponentUpdateRequest(
    string? EntityId,
    IReadOnlyList<string>? SyncedComponentTypeNames,
    string? Ownership,
    float? SyncIntervalOverride);

/// <summary>Input record for <c>network.component.get</c>.</summary>
public sealed record NetworkComponentReadRequest(string? EntityId);
