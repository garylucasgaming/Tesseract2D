using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Scenes;

/// <summary>
/// Registers the inspector's component attachment commands. The session owns the
/// live scene mutation; this module validates input and serializes DTO output.
/// </summary>
public static class ComponentCommands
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
                "component.types.list",
                "List Component Types",
                Array.Empty<string>(),
                Array.Empty<string>(),
                new[] { "property:read" },
                mutatesScene: false),
            (_, _) => Serialize(session.ListComponentTypes()));

        catalog.Register(
            CreateMetadata(
                "component.add",
                "Add Component",
                new[] { "entityId", "componentType" },
                new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
                new[] { "scene:write" },
                mutatesScene: true),
            (input, _) =>
            {
                var request = Deserialize<ComponentMutationRequest>(input);
                return Serialize(session.AddComponent(request.EntityId!, request.ComponentType!));
            });

        catalog.Register(
            CreateMetadata(
                "component.remove",
                "Remove Component",
                new[] { "entityId", "componentType" },
                new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
                new[] { "scene:write" },
                mutatesScene: true),
            (input, _) =>
            {
                var request = Deserialize<ComponentMutationRequest>(input);
                return Serialize(session.RemoveComponent(request.EntityId!, request.ComponentType!));
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string[] permissions,
        bool mutatesScene)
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

    private sealed class ComponentMutationRequest
    {
        public string? EntityId { get; set; }
        public string? ComponentType { get; set; }
    }
}
