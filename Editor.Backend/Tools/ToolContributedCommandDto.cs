using System.Text.Json;

namespace Editor.Backend.Tools;

/// <summary>
/// Reserved tier-3 ABI shape. The Alpha host validates and preserves this metadata
/// but never loads the handler or registers an executable command.
/// </summary>
public sealed class ToolContributedCommandDto
{
    public string Id { get; init; } = string.Empty;

    public int CommandApiVersion { get; init; } = 1;

    public string Handler { get; init; } = string.Empty;

    public JsonElement Input { get; init; }

    public IReadOnlyList<string> Emits { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Permissions { get; init; } = Array.Empty<string>();
}
