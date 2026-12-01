namespace Editor.Backend.Input;

/// <summary>
/// Stable metadata shape for one editor input action. Values are strings only:
/// no MonoGame Keys instance, InputManager, or engine object crosses the boundary.
/// </summary>
public sealed record InputActionDto(string Name, string Binding, string Scope);

/// <summary>
/// Public list result. The config path is project-relative with forward slashes.
/// </summary>
public sealed record InputActionListDto(string ConfigPath, IReadOnlyList<InputActionDto> Actions);

/// <summary>
/// On-disk editor config shape. This is an editor-owned JSON file, not an engine
/// serialization format; version 1 is the stable Alpha shape.
/// </summary>
public sealed class InputActionConfigDto
{
    public int Version { get; set; } = InputActionConfig.Version;

    public List<InputActionDto> Actions { get; set; } = new();
}

public static class InputActionConfig
{
    public const int Version = 1;
    public const string FileName = "InputActions.json";
}

public static class InputActionScopes
{
    public const string Editor = "Editor";
    public const string Gameplay = "Gameplay";
}
