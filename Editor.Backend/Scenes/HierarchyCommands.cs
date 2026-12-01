using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Scenes;

/// <summary>
/// Registers hierarchy refresh and selection commands. Selection changes are
/// navigation state only: they never mark the scene dirty or create undo entries.
/// </summary>
public static class HierarchyCommands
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
                "hierarchy.refresh",
                "Refresh Hierarchy",
                Array.Empty<string>(),
                new[] { EditorEventTypes.SceneHierarchyChanged },
                new[] { "scene:read", "selection:read" }),
            (_, _) => Serialize(session.GetHierarchy()));

        catalog.Register(
            CreateMetadata(
                "selection.set",
                "Set Selection",
                new[] { "id" },
                new[] { EditorEventTypes.SelectionChanged },
                new[] { "selection:write" },
                requiresEditorMode: true),
            (input, _) =>
            {
                var request = Deserialize<SetSelectionRequest>(input);
                if (string.IsNullOrWhiteSpace(request.Id))
                {
                    return Serialize(session.SetSelection(null));
                }

                RequireKnownEntity(session, request.Id!);
                return Serialize(session.SetSelection(request.Id));
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string[] permissions,
        bool requiresEditorMode = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: permissions,
            Undoable: false,
            MutatesScene: false,
            RequiresEditorMode: requiresEditorMode);

    private static void RequireKnownEntity(EditorSceneSession session, string id)
    {
        if (!session.GetHierarchy().Entities.Any(entity =>
                string.Equals(entity.Id, id, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Unknown entity id '{id}'.");
        }
    }

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class SetSelectionRequest
    {
        public string? Id { get; set; }
    }
}
