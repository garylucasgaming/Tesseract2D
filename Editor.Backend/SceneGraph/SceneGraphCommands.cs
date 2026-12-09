using System.Text.Json;
using Editor.Backend.Commands;

namespace Editor.Backend.SceneGraph;

/// <summary>
/// Registers the scene graph tool's read-only projection commands. Both commands
/// only read the active scene session — they never mark the scene dirty, never
/// create undo entries, and emit no events (<see cref="CommandMetadata.MutatesScene"/>
/// is false; refresh is driven by the standard scene events the frontend already
/// subscribes to).
/// </summary>
public static class SceneGraphCommands
{
    private static readonly JsonSerializerOptions InputOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, SceneGraphToolService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata(
                "scenegraph.list",
                "List Scene Graph",
                Array.Empty<string>()),
            (_, _) => Serialize(service.List()));

        catalog.Register(
            CreateMetadata(
                "scenegraph.get",
                "Get Scene Graph Node",
                new[] { "id" }),
            (input, _) =>
            {
                var request = Deserialize<GetNodeRequest>(input);
                return Serialize(service.Get(request.Id!));
            });

        // Phase 4: read-only validation pass (dangling triples, duplicate names,
        // orphan entities). Facts only — the frontend renders badges.
        catalog.Register(
            CreateMetadata(
                "scenegraph.validate",
                "Validate Scene Graph",
                Array.Empty<string>()),
            (_, _) => Serialize(service.Validate()));
    }

    private static CommandMetadata CreateMetadata(string id, string title, string[] required)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: Array.Empty<string>(),
            Permissions: new[] { "scene:read" },
            Undoable: false,
            MutatesScene: false);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class GetNodeRequest
    {
        public string? Id { get; set; }
    }
}
