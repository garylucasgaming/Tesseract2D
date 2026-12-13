namespace Editor.Backend.Scenes;

public sealed record SceneEntityDto(
    string Id,
    string Name,
    string? ParentId,
    int Order,
    int Depth,
    bool IsActive,
    IReadOnlyList<string> ComponentTypeNames,
    IReadOnlyList<string>? ComponentAttachOrder = null);

public sealed record SceneHierarchyDto(
    string? SceneName,
    string? ScenePath,
    bool IsLoaded,
    string? Status,
    string? SelectedId,
    IReadOnlyList<SceneEntityDto> Entities);

public sealed record SelectionDto(string? Id);

public sealed record SceneSummaryDto(string Name, string Path);

public sealed record SceneListDto(
    string RootPath,
    string? ActiveScenePath,
    IReadOnlyList<SceneSummaryDto> Scenes);

public sealed record SceneActivationDto(string RootPath, string ScenePath, string SceneName);
