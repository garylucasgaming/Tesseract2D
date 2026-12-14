using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Graphs;

/// <summary>
/// Registers the graph editor tool's graph-asset commands. Everything mutates
/// asset files, never the live scene, so all commands are
/// <see cref="CommandMetadata.MutatesScene">MutatesScene: false</see>; only
/// <c>graph.save</c> writes (and emits <see cref="EditorEventTypes.ProjectFilesChanged"/>).
/// </summary>
public static class GraphCommands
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

    public static void Register(CommandCatalog catalog, GraphToolService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata(
                "graph.list",
                "List Graphs",
                Array.Empty<string>(),
                emittedEvents: Array.Empty<string>()),
            (_, _) => Serialize(service.List()));

        catalog.Register(
            CreateMetadata(
                "graph.get",
                "Get Graph",
                new[] { "path" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<GetRequest>(input);
                return Serialize(service.Get(request.Path!));
            });

        catalog.Register(
            CreateMetadata(
                "graph.open",
                "Open Graph",
                new[] { "path" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<GetRequest>(input);
                return Serialize(service.Open(request.Path!));
            });

        catalog.Register(
            CreateMetadata(
                "graph.save",
                "Save Graph",
                new[] { "name", "nodes", "edges" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<SaveGraphRequest>(input);
                var path = service.Save(request);
                return Serialize(new GraphSaveDto(path));
            });

        catalog.Register(
            CreateMetadata(
                "graph.validate",
                "Validate Graph",
                new[] { "path" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<GetRequest>(input);
                return Serialize(service.Validate(request.Path!));
            });

        catalog.Register(
            CreateMetadata(
                "graph.nodeTypes",
                "List Node Types",
                Array.Empty<string>(),
                emittedEvents: Array.Empty<string>()),
            (_, _) => Serialize(service.NodeTypes()));
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        bool writesFiles = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { "files:read", "files:write" },
            Undoable: false,
            MutatesScene: false,
            MutatesFiles: writesFiles);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class GetRequest
    {
        public string? Path { get; set; }
    }
}

/// <summary>Result of <c>graph.save</c>.</summary>
public sealed record GraphSaveDto(string RelativePath);
