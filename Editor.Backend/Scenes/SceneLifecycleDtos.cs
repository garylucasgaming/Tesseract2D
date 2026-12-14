namespace Editor.Backend.Scenes;

/// <summary>
/// One registered scene manager (A26 Managers &amp; Systems tool). Assembly is the
/// friendly assembly name the frozen WinForms tab displayed.
/// </summary>
public sealed record LifecycleManagerDto(
    string Name,
    string FullName,
    string Assembly);

/// <summary>
/// One registered scene system. UpdatePolicy is the engine's
/// <c>SystemUpdatePolicy</c> enum name; Removable is false for core systems
/// (the set auto-created by SystemsManager's constructor — see
/// EditorSceneSession.CoreSystemTypes).
/// </summary>
public sealed record LifecycleSystemDto(
    string Name,
    string FullName,
    string UpdatePolicy,
    bool Removable);

/// <summary>
/// One addable manager/system type discovered in the loaded assemblies.
/// AlreadyAdded marks types currently registered in the active scene.
/// </summary>
public sealed record LifecycleTypeDto(
    string Name,
    string FullName,
    bool AlreadyAdded);

/// <summary>
/// Full Managers &amp; Systems snapshot for the active scene. Status is set only
/// when no scene is open; then the lists are empty.
/// </summary>
public sealed record SceneLifecycleListDto(
    string? ScenePath,
    IReadOnlyList<LifecycleManagerDto> Managers,
    IReadOnlyList<LifecycleSystemDto> Systems,
    IReadOnlyList<LifecycleTypeDto> AvailableManagers,
    IReadOnlyList<LifecycleTypeDto> AvailableSystems,
    string? Status);
