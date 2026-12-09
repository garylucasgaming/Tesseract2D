using System;
using System.Text.Json;
using Editor.Backend.Commands;

namespace Editor.Backend.SceneGraph;

/// <summary>
/// Registers the Scene Graph tool's layout persistence commands (Phase 5).
/// Both commands read/write only the <c>.scenegraph</c> sidecar next to the
/// active scene file — never the <c>.scene</c> file — so both declare
/// <c>MutatesScene: false</c> (no dirty marking, no play-mode gate: tool
/// metadata stays writable while playing) and <c>Undoable: false</c> (the
/// scene undo stack owns scene edits only). Neither emits events; the frontend
/// drives both explicitly. The write carries <c>files:write</c> — it writes a
/// tool-metadata file next to the scene, matching how the other file-writing
/// tool commands (curves, graphs, noise) declare permissions, not
/// <c>scene:write</c>, which would claim scene mutation.
/// </summary>
public static class SceneGraphLayoutCommands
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

    public static void Register(CommandCatalog catalog, SceneGraphLayoutService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata(
                "scenegraph.layout.get",
                "Get Scene Graph Layout",
                Array.Empty<string>(),
                new[] { "scene:read" }),
            (input, _) =>
            {
                var request = Deserialize<GetLayoutRequest>(input);
                return Serialize(service.Get(request.ScenePath));
            });

        catalog.Register(
            CreateMetadata(
                "scenegraph.layout.set",
                "Set Scene Graph Layout",
                new[] { "scenePath" },
                new[] { "scene:read", "files:write" }),
            (input, _) =>
            {
                var request = Deserialize<SceneGraphLayoutSetRequest>(input);
                return Serialize(service.Set(request));
            });
    }

    private static CommandMetadata CreateMetadata(string id, string title, string[] required, string[] permissions)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: Array.Empty<string>(),
            Permissions: permissions,
            Undoable: false,
            MutatesScene: false);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed record GetLayoutRequest(string? ScenePath);
}
