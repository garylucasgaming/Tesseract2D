using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;

namespace Editor.Backend.Audio;

/// <summary>
/// Registers the Inspector's editor audio-preview commands. <c>audio.preview</c>
/// plays the selected entity's <see cref="AudioComponent"/> clip through the
/// active scene's built-in <see cref="AudioSystem.RequestPreview"/> preview voice
/// (the same seam the engine uses for editor previews; gameplay playback is
/// untouched), and <c>audio.stopPreview</c> releases it via
/// <see cref="AudioSystem.StopPreview"/>. Neither command mutates the scene:
/// previews are navigation-grade side effects, so the dispatcher never marks the
/// scene dirty and no events are emitted.
/// </summary>
public static class AudioCommands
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
                "audio.preview",
                "Preview Audio Clip",
                new[] { "entityId" },
                "scene:read"),
            (input, _) =>
            {
                var request = Deserialize<PreviewRequest>(input);
                return Serialize(Preview(session, request.EntityId!, request.ComponentTypeName));
            });

        catalog.Register(
            CreateMetadata(
                "audio.stopPreview",
                "Stop Audio Preview",
                Array.Empty<string>(),
                "scene:read"),
            (_, _) => Serialize(StopPreview(session)));
    }

    /// <summary>
    /// Resolves the entity's audio component (by type name when given, otherwise
    /// the first <see cref="AudioComponent"/> attached), requires a committed
    /// <see cref="AudioComponent.SoundPath"/>, and starts the preview voice. Load
    /// failures surface as command failures with the loader's message.
    /// </summary>
    private static AudioPreviewDto Preview(EditorSceneSession session, string entityId, string? componentTypeName)
    {
        if (string.IsNullOrWhiteSpace(entityId))
        {
            throw new ArgumentException("An entity id is required.", nameof(entityId));
        }

        var scene = session.RequireActiveScene();
        if (!session.TryGetEntity(entityId, out var entity) || entity is null)
        {
            throw new InvalidOperationException($"Unknown entity id '{entityId}'.");
        }

        var component = ResolveAudioComponent(session, entityId, entity, componentTypeName)
            ?? throw new InvalidOperationException(
                componentTypeName is null
                    ? $"Entity '{entity.Name}' has no AudioComponent."
                    : $"Entity '{entity.Name}' has no '{componentTypeName}' audio component.");

        if (string.IsNullOrWhiteSpace(component.SoundPath))
        {
            throw new InvalidOperationException(
                $"AudioComponent on '{entity.Name}' has no SoundPath to preview.");
        }

        var audioSystem = scene.Systems.GetSystem<AudioSystem>()
            ?? throw new InvalidOperationException("[AudioCommands] The active scene has no AudioSystem.");
        audioSystem.RequestPreview(component);
        return new AudioPreviewDto(entityId, component.SoundPath, Playing: true);
    }

    private static AudioPreviewDto StopPreview(EditorSceneSession session)
    {
        var scene = session.RequireActiveScene();
        var audioSystem = scene.Systems.GetSystem<AudioSystem>()
            ?? throw new InvalidOperationException("[AudioCommands] The active scene has no AudioSystem.");
        audioSystem.StopPreview();
        return new AudioPreviewDto(session.GetSelection().Id, string.Empty, Playing: false);
    }

    private static AudioComponent? ResolveAudioComponent(
        EditorSceneSession session,
        string entityId,
        GameObject entity,
        string? componentTypeName)
    {
        if (!string.IsNullOrWhiteSpace(componentTypeName) &&
            session.TryGetComponent(entityId, componentTypeName, out var named) &&
            named is AudioComponent namedAudio)
        {
            return namedAudio;
        }

        return entity.Components.Values
            .OfType<AudioComponent>()
            .FirstOrDefault();
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string permission)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: Array.Empty<string>(),
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: false);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class PreviewRequest
    {
        public string? EntityId { get; set; }
        public string? ComponentTypeName { get; set; }
    }
}

/// <summary>
/// Result of <c>audio.preview</c>/<c>audio.stopPreview</c>: the previewed entity
/// and clip key, and whether a preview voice is currently active.
/// </summary>
public sealed record AudioPreviewDto(string? EntityId, string SoundPath, bool Playing);
