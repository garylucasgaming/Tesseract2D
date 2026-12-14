using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Editor.Backend.Audio;

/// <summary>
/// Registers the chiptune tool's song commands (Phase 4b). All of them mutate
/// asset files (or nothing at all), never the live scene: saves and exports
/// emit <see cref="EditorEventTypes.ProjectFilesChanged"/>, previews are
/// navigation-grade side effects through the scene's AudioSystem (like the
/// Inspector's clip previews) and never mark the scene dirty.
/// </summary>
public static class SongCommands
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

    public static void Register(CommandCatalog catalog, SongToolService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        Register(catalog, "song.list", "List Song Assets",
            Array.Empty<string>(), new[] { "files:read" }, Array.Empty<string>(), false,
            _ => Serialize(service.List()));

        Register(catalog, "song.create", "Create New Song",
            Array.Empty<string>(), new[] { "files:read" }, Array.Empty<string>(), false,
            _ => Serialize(service.Create()));

        Register(catalog, "song.open", "Open Song Asset",
            new[] { "path" }, new[] { "files:read" }, Array.Empty<string>(), false,
            input => Serialize(service.Open(RequireString(input, "path"))));

        Register(catalog, "song.save", "Save Song Asset",
            new[] { "song" }, new[] { "files:read", "files:write" },
            new[] { EditorEventTypes.ProjectFilesChanged }, false,
            input => Serialize(new SongSavedDto(service.Save(Deserialize<SaveSongRequest>(input)))),
            writesFiles: true);

        Register(catalog, "song.preview", "Preview Song",
            Array.Empty<string>(), new[] { "scene:read" }, Array.Empty<string>(), false,
            input => Serialize(service.Preview(Deserialize<PreviewSongRequest>(input))));

        Register(catalog, "song.stopPreview", "Stop Song Preview",
            Array.Empty<string>(), new[] { "scene:read" }, Array.Empty<string>(), false,
            _ => Serialize(service.StopPreview()));

        // WAV rendering is offline synthesis of the whole arrangement — long
        // enough to run on a worker thread like other heavy file commands.
        Register(catalog, "song.export", "Export Song To Wav",
            Array.Empty<string>(), new[] { "files:read", "files:write" },
            new[] { EditorEventTypes.ProjectFilesChanged }, true,
            input => Serialize(service.Export(Deserialize<ExportSongRequest>(input))),
            writesFiles: true);
    }

    private static void Register(
        CommandCatalog catalog,
        string id,
        string title,
        string[] required,
        string[] permissions,
        string[] emittedEvents,
        bool runsOnWorker,
        Func<JsonElement, JsonElement> execute,
        bool writesFiles = false)
        => catalog.Register(
            new CommandMetadata(
                Id: id,
                Title: title,
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: emittedEvents,
                Permissions: permissions,
                Undoable: false,
                MutatesScene: false,
                MutatesFiles: writesFiles,
                RunsOnWorker: runsOnWorker),
            (input, _) => execute(input));

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private static string RequireString(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new ArgumentException($"'{propertyName}' is required.", propertyName);
        }

        return value.GetString()!.Trim();
    }
}

/// <summary>Result of <c>song.save</c>: the saved project-relative <c>.song</c> path.</summary>
public sealed record SongSavedDto(string Path);
