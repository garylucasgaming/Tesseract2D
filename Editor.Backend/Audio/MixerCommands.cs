using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Editor.Backend.Audio;

/// <summary>
/// Registers the mixer editor's commands (Phase 4b). Both mutate only the
/// project's <c>.mixer</c> asset file (and the manifest reference when the
/// mixer path changes), never the live scene; <c>mixer.save</c> emits
/// <see cref="EditorEventTypes.ProjectFilesChanged"/>. Bus names for audio
/// component dropdowns stay on <c>audio.buses</c>.
/// </summary>
public static class MixerCommands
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

    public static void Register(CommandCatalog catalog, MixerToolService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            new CommandMetadata(
                Id: "mixer.load",
                Title: "Load Project Mixer",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = Array.Empty<string>() }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "files:read" },
                Undoable: false,
                MutatesScene: false),
            (_, _) => Serialize(service.Load()));

        catalog.Register(
            new CommandMetadata(
                Id: "mixer.save",
                Title: "Save Project Mixer",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "mixer" } }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                Permissions: new[] { "files:read", "files:write" },
                Undoable: false,
                MutatesScene: false,
                MutatesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<SaveMixerRequest>(input);
                return Serialize(service.Save(request));
            });
    }

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);
}
