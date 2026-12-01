using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Scenes;

/// <summary>
/// Registers the hierarchy editing commands. All live scene mutation happens in
/// <see cref="EditorSceneSession"/>; this module only validates command input,
/// delegates, and serializes DTO output. Entity edits mark the scene dirty and
/// publish hierarchy/selection events through the dispatcher.
/// </summary>
public static class EntityCommands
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
                "entity.add",
                "Add Entity",
                new[] { "name" },
                new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
                new[] { "scene:write", "selection:write" }),
            (input, _) =>
            {
                var request = Deserialize<AddEntityRequest>(input);
                return Serialize(session.AddEntity(request.Name!, request.ParentId));
            });

        catalog.Register(
            CreateMetadata(
                "entity.delete",
                "Delete Entity",
                new[] { "id" },
                new[] { EditorEventTypes.SceneHierarchyChanged, EditorEventTypes.SelectionChanged },
                new[] { "scene:write", "selection:write" }),
            (input, _) =>
            {
                var request = Deserialize<EntityIdRequest>(input);
                return Serialize(session.DeleteEntity(request.Id!));
            });

        catalog.Register(
            CreateMetadata(
                "entity.reparent",
                "Reparent Entity",
                new[] { "id", "parentId" },
                new[] { EditorEventTypes.SceneHierarchyChanged },
                new[] { "scene:write" }),
            (input, _) =>
            {
                var request = Deserialize<ReparentEntityRequest>(input);
                return Serialize(session.ReparentEntity(request.Id!, request.ParentId));
            });

        catalog.Register(
            CreateMetadata(
                "entity.rename",
                "Rename Entity",
                new[] { "id", "name" },
                new[] { EditorEventTypes.SceneHierarchyChanged },
                new[] { "scene:write" }),
            (input, _) =>
            {
                var request = Deserialize<RenameEntityRequest>(input);
                return Serialize(session.RenameEntity(request.Id!, request.Name!));
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string[] permissions)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: permissions,
            Undoable: false,
            MutatesScene: true);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class AddEntityRequest
    {
        public string? Name { get; set; }
        public string? ParentId { get; set; }
    }

    private sealed class EntityIdRequest
    {
        public string? Id { get; set; }
    }

    private sealed class ReparentEntityRequest
    {
        public string? Id { get; set; }
        public string? ParentId { get; set; }
    }

    private sealed class RenameEntityRequest
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
    }
}
