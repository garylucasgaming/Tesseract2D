using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Shaders;

/// <summary>
/// Registers the JuiceFX tool's <c>.shaderfx</c> commands. Everything mutates
/// asset files, never the live scene, so all commands are
/// <see cref="CommandMetadata.MutatesScene">MutatesScene: false</see>; only
/// <c>juicefx.save</c>/<c>juicefx.delete</c> write. Registration into the host
/// catalog happens with the JuiceFX tool UI (P2); the class is tested directly
/// until then.
/// </summary>
public static class JuiceFxCommands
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

    public static void Register(CommandCatalog catalog, JuiceFxShaderService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata("juicefx.list", "List Shader Graphs", Array.Empty<string>(), Array.Empty<string>()),
            (_, _) => Serialize(service.List()));

        catalog.Register(
            CreateMetadata("juicefx.get", "Get Shader Graph", new[] { "path" }, Array.Empty<string>()),
            (input, _) => Serialize(service.Get(RequirePath(input))));

        catalog.Register(
            CreateMetadata("juicefx.open", "Open Shader Graph", new[] { "path" }, Array.Empty<string>()),
            (input, _) => Serialize(service.Open(RequirePath(input))));

        catalog.Register(
            CreateMetadata(
                "juicefx.save",
                "Save Shader Graph",
                new[] { "nodes", "edges" },
                new[] { EditorEventTypes.ProjectFilesChanged }),
            (input, _) => Serialize(service.Save(Deserialize<JuiceFxSaveRequest>(input))));

        catalog.Register(
            CreateMetadata("juicefx.validate", "Validate Shader Graph", new[] { "path" }, Array.Empty<string>()),
            (input, _) => Serialize(service.Validate(RequirePath(input))));

        catalog.Register(
            CreateMetadata(
                "juicefx.delete",
                "Delete Shader Graph",
                new[] { "path" },
                new[] { EditorEventTypes.ProjectFilesChanged }),
            (input, _) => Serialize(service.Delete(RequirePath(input))));
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { "files:read", "files:write" },
            Undoable: false,
            MutatesScene: false);

    private static string RequirePath(JsonElement input)
    {
        var request = Deserialize<GetRequest>(input);
        return request.Path ?? throw new ArgumentException("A 'path' is required.", nameof(input));
    }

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
