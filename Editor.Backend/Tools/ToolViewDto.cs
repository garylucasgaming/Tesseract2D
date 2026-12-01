namespace Editor.Backend.Tools;

/// <summary>
/// One declarative view declared by a tool. View kinds are metadata for the future
/// renderer; this backend only validates and transports them.
/// </summary>
public sealed class ToolViewDto
{
    public string Kind { get; init; } = string.Empty;

    public string? Label { get; init; }

    public string? Command { get; init; }

    public string? Source { get; init; }

    public IReadOnlyList<string> RefreshOn { get; init; } = Array.Empty<string>();
}
