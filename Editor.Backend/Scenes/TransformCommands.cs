using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Engine.Core.ECS.Components;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Editor.Backend.Scenes;

/// <summary>
/// Registers viewport gizmo transform edits. Payloads carry the final absolute
/// boundary scalars ({ entityId, x, y }); the gizmo controller owns drag math and
/// the engine transform stays inside the backend.
/// </summary>
public static class TransformCommands
{
    private const string TranslateId = "transform.translate";
    private const string ScaleId = "transform.scale";
    private const string SizeId = "transform.size";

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

        Register(catalog, session, TranslateId, "Translate Entity", Translate);
        Register(catalog, session, ScaleId, "Scale Entity", Scale);
        Register(catalog, session, SizeId, "Size Entity", Resize);
    }

    private static void Register(
        CommandCatalog catalog,
        EditorSceneSession session,
        string id,
        string title,
        Action<TransformComponent, float, float> apply)
        => catalog.Register(
            new CommandMetadata(
                Id: id,
                Title: title,
                InputSchema: JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    required = new[] { "entityId", "x", "y" },
                }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: new[] { EditorEventTypes.TransformChanged },
                Permissions: new[] { "scene:write" },
                Undoable: false,
                MutatesScene: true),
            (input, _) =>
            {
                var request = input.Deserialize<TransformRequest>(InputOptions)
                              ?? throw new InvalidOperationException("Command input was empty.");
                if (string.IsNullOrWhiteSpace(request.EntityId))
                {
                    throw new ArgumentException("'entityId' is required.", "entityId");
                }

                if (!session.TryGetEntity(request.EntityId, out var entity))
                {
                    throw new InvalidOperationException($"Unknown entity id '{request.EntityId}'.");
                }

                var transform = entity!.GetComponent<TransformComponent>()
                                ?? throw new InvalidOperationException(
                                    $"Entity '{request.EntityId}' has no transform component.");
                apply(transform, request.X, request.Y);
                return JsonSerializer.SerializeToElement(
                    new { entityId = request.EntityId, x = request.X, y = request.Y },
                    OutputOptions);
            });

    private static void Translate(TransformComponent transform, float x, float y)
        => transform.WorldPosition = new Vector2(x, y);

    private static void Scale(TransformComponent transform, float x, float y)
        => transform.Scale = new Vector2(
            Math.Max(1f, (float)Math.Round(x)),
            Math.Max(1f, (float)Math.Round(y)));

    private static void Resize(TransformComponent transform, float x, float y)
        => transform.Size = new Vector2(
            (float)Math.Round(x),
            (float)Math.Round(y));

    private sealed class TransformRequest
    {
        public string? EntityId { get; set; }

        public float X { get; set; }

        public float Y { get; set; }
    }
}
