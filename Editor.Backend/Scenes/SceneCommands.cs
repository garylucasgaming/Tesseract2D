using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Scenes;

/// <summary>
/// Registers scene discovery and activation commands. Both commands are read-only
/// navigation operations: they never mark the scene dirty or create undo entries.
/// </summary>
public static class SceneCommands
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
                "scene.list",
                "List Scenes",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "scene:read"),
            (_, _) => Serialize(session.ListScenes()));

        catalog.Register(
            CreateMetadata(
                "scene.save",
                "Save Scene",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "scene:write",
                requiresEditorMode: true),
            (_, _) =>
            {
                session.SaveScene("scene.save");
                var state = session.GetSimulationState();
                var scenePath = state.ActiveScenePath ?? string.Empty;
                return Serialize(new SceneSaveDto(
                    scenePath,
                    Path.GetFileNameWithoutExtension(scenePath.Replace('\\', '/'))));
            });

        catalog.Register(
            CreateMetadata(
                "scene.activate",
                "Activate Scene",
                new[] { "scenePath" },
                new[]
                {
                    EditorEventTypes.ActiveSceneChanged,
                    EditorEventTypes.SceneHierarchyChanged,
                    EditorEventTypes.SelectionChanged,
                },
                "scene:write"),
            (input, _) =>
            {
                var request = Deserialize<ActivateSceneRequest>(input);
                if (string.IsNullOrWhiteSpace(request.ScenePath))
                {
                    throw new ArgumentException("A scene path is required.", nameof(request.ScenePath));
                }

                return Serialize(session.Activate(request.ScenePath!));
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string permission,
        bool requiresEditorMode = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: false,
            RequiresEditorMode: requiresEditorMode);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class ActivateSceneRequest
    {
        public string? ScenePath { get; set; }
    }
}

/// <summary>Result of <c>scene.save</c>: the canonical scene path that was written.</summary>
public sealed record SceneSaveDto(string ScenePath, string SceneName);
