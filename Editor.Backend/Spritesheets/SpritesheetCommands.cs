using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Editor.Backend.Spritesheets;

/// <summary>
/// Registers the SpriteEditor's spritesheet-asset commands. Everything mutates
/// asset files, never the live scene, so all commands are
/// <see cref="CommandMetadata.MutatesScene">MutatesScene: false</see>; only
/// <c>spritesheet.save</c> writes (and emits <see cref="EditorEventTypes.ProjectFilesChanged"/>).
/// </summary>
public static class SpritesheetCommands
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

    public static void Register(CommandCatalog catalog, SpritesheetToolService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata(
                "spritesheet.list",
                "List Spritesheets",
                Array.Empty<string>(),
                emittedEvents: Array.Empty<string>()),
            (_, _) => Serialize(service.List()));

        catalog.Register(
            CreateMetadata(
                "spritesheet.get",
                "Get Spritesheet",
                new[] { "path" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<GetRequest>(input);
                return Serialize(service.Get(request.Path!));
            });

        catalog.Register(
            CreateMetadata(
                "spritesheet.previewTexture",
                "Preview Texture",
                new[] { "texturePath" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<PreviewTextureRequest>(input);
                return Serialize(service.PreviewTexture(request.TexturePath!));
            });

        catalog.Register(
            CreateMetadata(
                "spritesheet.textures",
                "List Texture Keys",
                Array.Empty<string>(),
                emittedEvents: Array.Empty<string>()),
            (_, _) => Serialize(service.ListTextures()));

        catalog.Register(
            CreateMetadata(
                "spritesheet.keys",
                "List Spritesheet Keys",
                Array.Empty<string>(),
                emittedEvents: Array.Empty<string>()),
            (_, _) => Serialize(service.ListSheetKeys()));

        catalog.Register(
            CreateMetadata(
                "spritesheet.save",
                "Save Spritesheet",
                new[] { "name", "texturePath", "cellWidth", "cellHeight", "spacing", "margin" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<SpritesheetToolService.SaveSheetRequest>(input);
                var path = service.Save(request);
                return Serialize(new SpritesheetSaveDto(path));
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        bool writesFiles = false)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { "files:read", "files:write" },
            Undoable: false,
            MutatesScene: false,
            MutatesFiles: writesFiles);

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class GetRequest
    {
        public string? Path { get; set; }
    }

    private sealed class PreviewTextureRequest
    {
        public string? TexturePath { get; set; }
    }
}
