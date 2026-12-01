namespace Editor.Backend.Scenes;

public sealed record ComponentTypeDto(string Name, string FullName);

public sealed record ComponentTypeListDto(IReadOnlyList<ComponentTypeDto> Types);
