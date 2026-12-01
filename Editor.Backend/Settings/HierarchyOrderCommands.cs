using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Editor.Backend.Settings;

/// <summary>
/// Exposes editor-only sibling order over the public command bridge. Reordering
/// writes user settings, publishes a hierarchy refresh, and never mutates the scene.
/// </summary>
public static class HierarchyOrderCommands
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

    public static void Register(CommandCatalog catalog, HierarchyOrderService order, EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(session);

        catalog.Register(
            new CommandMetadata(
                Id: "entity.reorder",
                Title: "Reorder Entity",
                InputSchema: JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    required = new[] { "id", "targetId", "position" },
                }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: new[] { EditorEventTypes.SceneHierarchyChanged },
                Permissions: new[] { "scene:write" },
                Undoable: false,
                MutatesScene: false),
            (input, _) =>
            {
                var request = input.Deserialize<EntityReorderRequest>(InputOptions)
                    ?? throw new InvalidOperationException("Command input was empty.");
                var scenePath = session.ActiveScenePath
                    ?? throw new InvalidOperationException("No scene is active.");
                var hierarchy = order.ReorderAsync(
                        scenePath,
                        request.Id!,
                        request.TargetId!,
                        request.Position!,
                        session.GetHierarchy())
                    .GetAwaiter()
                    .GetResult();
                return JsonSerializer.SerializeToElement(hierarchy, OutputOptions);
            });
    }

    private sealed class EntityReorderRequest
    {
        public string? Id { get; set; }
        public string? TargetId { get; set; }
        public string? Position { get; set; }
    }
}
