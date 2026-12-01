using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Engine.Core.ECS;

namespace Editor.Backend.Settings;

/// <summary>
/// Exposes editor-only entity icon metadata over the public DTO command bridge.
/// These commands never mutate a scene or create undo entries.
/// </summary>
public static class EntityIconCommands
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

    public static void Register(CommandCatalog catalog, EntityIconService icons, EditorSceneSession session)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(icons);
        ArgumentNullException.ThrowIfNull(session);

        catalog.Register(
            CreateMetadata(
                "entity.icon.get",
                "Get Entity Icons",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "settings:read"),
            (input, _) =>
            {
                var request = Deserialize<EntityIconGetInput>(input);
                var scenePath = session.ActiveScenePath
                    ?? throw new InvalidOperationException("No scene is active.");
                var entityIds = session.GetHierarchy().Entities
                    .Select(entity => entity.Id)
                    .ToArray();
                return Serialize(Run(() => icons.GetAsync(
                    session.RequireProjectRootPath(),
                    scenePath,
                    entityIds,
                    CanonicalizeEntityId(request.EntityId))));
            });

        catalog.Register(
            CreateMetadata(
                "entity.icon.set",
                "Set Entity Icon",
                new[] { "entityId" },
                new[] { EditorEventTypes.SettingsChanged },
                "settings:manage"),
            (input, _) =>
            {
                var request = Deserialize<EntityIconSetInput>(input);
                var entityId = CanonicalizeEntityId(request.EntityId);
                if (entityId is null)
                {
                    throw new ArgumentException("An entity id is required.", nameof(input));
                }

                if (!session.TryGetEntity(entityId, out GameObject? _))
                {
                    throw new ArgumentException(
                        $"Entity '{entityId}' is not in the active scene.",
                        nameof(input));
                }

                var scenePath = session.ActiveScenePath
                    ?? throw new InvalidOperationException("No scene is active.");
                return Serialize(Run(() => icons.SetAsync(
                    session.RequireProjectRootPath(),
                    scenePath,
                    entityId,
                    new EntityIconSetRequest(
                        request.Shape,
                        request.Color,
                        request.ImageRelativePath))));
            });
    }

    private static string? CanonicalizeEntityId(string? entityId)
    {
        if (string.IsNullOrWhiteSpace(entityId))
        {
            return null;
        }

        var trimmed = entityId.Trim();
        return Guid.TryParse(trimmed, out var parsed) ? parsed.ToString("D") : trimmed;
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string permission)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: false);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private static T Run<T>(Func<Task<T>> action)
        => action().GetAwaiter().GetResult();

    private sealed class EntityIconGetInput
    {
        public string? EntityId { get; set; }
    }

    private sealed class EntityIconSetInput
    {
        public string? EntityId { get; set; }

        public string? Shape { get; set; }

        public string? Color { get; set; }

        public string? ImageRelativePath { get; set; }
    }
}
