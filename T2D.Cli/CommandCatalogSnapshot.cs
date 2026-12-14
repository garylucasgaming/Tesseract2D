using System.Text.Json;

namespace T2D.Cli;

/// <summary>
/// One entry of the editor's <c>command.describe</c> catalog: the id, title,
/// and mutability metadata agents need to decide what is safe to call.
/// </summary>
public sealed record CommandDescriptor(
    string Id,
    string Title,
    bool MutatesScene,
    bool Undoable,
    bool RequiresEditorMode,
    bool Available,
    string InputSchemaJson,
    bool MutatesFiles = false)
{
    /// <summary>Whether a real handler backs this command (Tier-3 declarations are metadata-only in Alpha).</summary>
    public bool IsUsable => Available;
}

/// <summary>
/// A cached snapshot of the editor command catalog, fetched with
/// <c>command.describe</c> at connect time. Used by <c>t2d describe</c>, the
/// manifest writer, and the MCP server's graceful-degradation filter.
/// </summary>
public sealed class CommandCatalogSnapshot
{
    public static CommandCatalogSnapshot Empty { get; } = new(Array.Empty<CommandDescriptor>());

    private readonly Dictionary<string, CommandDescriptor> _byId;

    public CommandCatalogSnapshot(IReadOnlyList<CommandDescriptor> commands)
    {
        Commands = commands;
        _byId = commands.ToDictionary(command => command.Id, StringComparer.Ordinal);
    }

    /// <summary>All descriptors as returned by the editor (including metadata-only Tier-3 entries).</summary>
    public IReadOnlyList<CommandDescriptor> Commands { get; }

    /// <summary>Whether the given command id exists and is backed by a real handler.</summary>
    public bool IsAvailable(string commandId)
        => _byId.TryGetValue(commandId, out var descriptor) && descriptor.IsUsable;

    /// <summary>Close matches for an unknown command id, by Levenshtein distance.</summary>
    public IReadOnlyList<string> FindCloseMatches(string commandId, int maximumDistance = 4, int take = 5)
    {
        var candidates = new List<(string Id, int Distance)>(Commands.Count);
        foreach (var command in Commands)
        {
            var distance = ComputeDistance(commandId, command.Id);
            if (distance <= maximumDistance)
            {
                candidates.Add((command.Id, distance));
            }
        }

        return candidates
            .OrderBy(candidate => candidate.Distance)
            .Take(take)
            .Select(candidate => candidate.Id)
            .ToArray();
    }

    /// <summary>
    /// Parses the <c>command.describe</c> output. The editor returns a bare
    /// array of entries (see CommandDispatcher.BuildDescribePayload); an object
    /// shape is tolerated defensively in case the surface evolves.
    /// </summary>
    public static CommandCatalogSnapshot Parse(JsonElement output)
    {
        JsonElement array;
        if (output.ValueKind == JsonValueKind.Array)
        {
            array = output;
        }
        else if (output.ValueKind == JsonValueKind.Object &&
                 output.TryGetProperty("commands", out var commands) &&
                 commands.ValueKind == JsonValueKind.Array)
        {
            array = commands;
        }
        else
        {
            throw new BridgeProtocolException("command.describe output is neither an array nor an object with a 'commands' array.");
        }

        var descriptors = new List<CommandDescriptor>();
        foreach (var entry in array.EnumerateArray())
        {
            var id = entry.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
                ? idElement.GetString()!
                : null;
            if (id is null)
            {
                continue;
            }

            descriptors.Add(new CommandDescriptor(
                id,
                entry.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String ? title.GetString()! : id,
                entry.TryGetProperty("mutatesScene", out var mutates) && mutates.ValueKind == JsonValueKind.True,
                entry.TryGetProperty("undoable", out var undoable) && undoable.ValueKind == JsonValueKind.True,
                entry.TryGetProperty("requiresEditorMode", out var editorMode) && editorMode.ValueKind == JsonValueKind.True,
                entry.TryGetProperty("available", out var available) ? available.ValueKind != JsonValueKind.False : true,
                entry.TryGetProperty("inputSchema", out var schema) && schema.ValueKind == JsonValueKind.String ? schema.GetString() ?? "{}" : "{}",
                entry.TryGetProperty("mutatesFiles", out var mutatesFiles) && mutatesFiles.ValueKind == JsonValueKind.True));
        }

        return new CommandCatalogSnapshot(descriptors);
    }

    /// <summary>Classic Levenshtein distance (no external dependency for five lines of DP).</summary>
    private static int ComputeDistance(string first, string second)
    {
        var previous = new int[second.Length + 1];
        var current = new int[second.Length + 1];
        for (var column = 0; column <= second.Length; column++)
        {
            previous[column] = column;
        }

        for (var row = 1; row <= first.Length; row++)
        {
            current[0] = row;
            for (var column = 1; column <= second.Length; column++)
            {
                var substitution = previous[column - 1] + (first[row - 1] == second[column - 1] ? 0 : 1);
                current[column] = Math.Min(Math.Min(current[column - 1] + 1, previous[column] + 1), substitution);
            }

            (previous, current) = (current, previous);
        }

        return previous[second.Length];
    }
}
