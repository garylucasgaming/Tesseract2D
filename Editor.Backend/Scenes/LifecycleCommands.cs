using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Scenes;

/// <summary>
/// Registers the Managers &amp; Systems commands (A26). All live scene mutation
/// happens in <see cref="EditorSceneSession"/>; this module only validates command
/// input, delegates, and serializes DTO output. Add/remove commands mark the scene
/// dirty (MutatesScene) and publish <see cref="EditorEventTypes.SceneLifecycleChanged"/>.
/// </summary>
public static class LifecycleCommands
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

    public static void Register(CommandCatalog catalog, EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(session);

        catalog.Register(
            CreateMetadata(
                "lifecycle.list",
                "List Managers and Systems",
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "scene:read" },
                mutatesScene: false),
            (input, _) => Serialize(session.ListLifecycle()));

        catalog.Register(
            CreateMetadata(
                "lifecycle.addManager",
                "Add Scene Manager",
                new[] { "typeName" },
                new[] { EditorEventTypes.SceneLifecycleChanged },
                new[] { "scene:write" }),
            (input, _) =>
            {
                var request = Deserialize<LifecycleTypeRequest>(input);
                return Serialize(session.AddManager(request.TypeName!));
            });

        catalog.Register(
            CreateMetadata(
                "lifecycle.removeManager",
                "Remove Scene Manager",
                new[] { "typeName" },
                new[] { EditorEventTypes.SceneLifecycleChanged },
                new[] { "scene:write" }),
            (input, _) =>
            {
                var request = Deserialize<LifecycleTypeRequest>(input);
                return Serialize(session.RemoveManager(request.TypeName!));
            });

        catalog.Register(
            CreateMetadata(
                "lifecycle.addSystem",
                "Add Scene System",
                new[] { "typeName" },
                new[] { EditorEventTypes.SceneLifecycleChanged },
                new[] { "scene:write" }),
            (input, _) =>
            {
                var request = Deserialize<LifecycleTypeRequest>(input);
                return Serialize(session.AddSystem(request.TypeName!));
            });

        catalog.Register(
            CreateMetadata(
                "lifecycle.removeSystem",
                "Remove Scene System",
                new[] { "typeName" },
                new[] { EditorEventTypes.SceneLifecycleChanged },
                new[] { "scene:write" }),
            (input, _) =>
            {
                var request = Deserialize<LifecycleTypeRequest>(input);
                return Serialize(session.RemoveSystem(request.TypeName!));
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string[] permissions,
        bool mutatesScene = true)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: permissions,
            Undoable: false,
            MutatesScene: mutatesScene);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class LifecycleTypeRequest
    {
        public string? TypeName { get; set; }
    }
}
