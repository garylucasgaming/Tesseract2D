using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Files;
using Engine.Core.Serialization;

namespace Editor.Backend.Scenes;

/// <summary>
/// Registers scene discovery and activation commands plus the on-disk scene
/// creation command. <c>scene.list</c>/<c>scene.activate</c> are read-only
/// navigation operations and <c>scene.save</c>/<c>scene.create</c> persist
/// scene files; none of them mark the scene dirty or create undo entries.
/// <c>scene.reload</c> is a thin alias re-dispatching the activate path on the
/// already-active scene file (a hard reload that discards unsaved editor state).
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

    public static void Register(
        CommandCatalog catalog,
        EditorSceneSession session,
        ProjectFileCommands? files = null)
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

        // Hard reload of the active scene: re-dispatches the exact activate path
        // (session.Activate) on the already-active scene file. Deliberately the
        // same semantics as scene.activate — unsaved editor state is discarded,
        // so agents that edit scene YAML through the files.* commands can
        // re-open the file cleanly. Takes no input; fails when no scene is
        // active (dispatch scene.activate first).
        catalog.Register(
            CreateMetadata(
                "scene.reload",
                "Reload Scene",
                Array.Empty<string>(),
                new[]
                {
                    EditorEventTypes.ActiveSceneChanged,
                    EditorEventTypes.SceneHierarchyChanged,
                    EditorEventTypes.SelectionChanged,
                },
                "scene:write"),
            (_, _) =>
            {
                var scenePath = session.GetSimulationState().ActiveScenePath;
                if (string.IsNullOrWhiteSpace(scenePath))
                {
                    throw new InvalidOperationException(
                        "[scene.reload] No active scene to reload; dispatch scene.activate first.");
                }

                return Serialize(session.Activate(scenePath!));
            });

        // Creates a new empty scene file on disk; the active scene is NOT
        // switched (dispatch scene.activate afterwards to load it). Path rules
        // come from the same resolver files.createFile uses, so rooted paths,
        // traversal, and link escapes are rejected identically. Editor-mode
        // guard applies (requiresEditorMode) like scene.save.
        catalog.Register(
            CreateMetadata(
                "scene.create",
                "Create Scene File",
                new[] { "path" },
                new[] { EditorEventTypes.ProjectFilesChanged },
                "scene:write",
                requiresEditorMode: true),
            (input, _) =>
            {
                if (files is null)
                {
                    throw new InvalidOperationException(
                        "[scene.create] No project file resolver was provided at registration; scene files can only be created with an open project.");
                }

                var request = Deserialize<CreateSceneRequest>(input);
                if (string.IsNullOrWhiteSpace(request.Path))
                {
                    throw new ArgumentException("A scene path is required.", nameof(request.Path));
                }

                var normalized = request.Path.Trim();
                if (!normalized.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException(
                        $"Scene files must use the .scene extension: '{request.Path}'.",
                        nameof(request.Path));
                }

                var resolved = files.ResolveProjectPath(normalized);
                var sceneName = Path.GetFileNameWithoutExtension(resolved.RelativePath);
                if (File.Exists(resolved.FullPath) && !request.Overwrite)
                {
                    throw new InvalidOperationException(
                        $"Scene file '{resolved.RelativePath}' already exists; pass overwrite=true to replace it.");
                }

                SceneSerializer.SaveEmptyScene(sceneName, resolved.FullPath);
                return Serialize(new SceneCreateDto(resolved.RelativePath, sceneName));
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

    private sealed class CreateSceneRequest
    {
        public string? Path { get; set; }

        public bool Overwrite { get; set; }
    }
}

/// <summary>Result of <c>scene.create</c>: the canonical project-relative scene path and its file-name-derived scene name.</summary>
public sealed record SceneCreateDto(string ScenePath, string SceneName);

/// <summary>Result of <c>scene.save</c>: the canonical scene path that was written.</summary>
public sealed record SceneSaveDto(string ScenePath, string SceneName);
