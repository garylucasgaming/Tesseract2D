using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Graphs;
using Editor.Backend.Scenes;

namespace Editor.Backend.Dialogue;

/// <summary>
/// Registers the dialogue tool's commands. Everything mutates asset files,
/// never the live scene: graph saves emit <see cref="EditorEventTypes.ProjectFilesChanged"/>
/// and row writes emit <see cref="EditorEventTypes.DatabaseChanged"/> so the
/// database tool refreshes.
/// </summary>
public static class DialogueCommands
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

    public static void Register(CommandCatalog catalog, DialogueToolService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        Register(catalog, "dialogue.list", "List Dialogue Graphs",
            Array.Empty<string>(), new[] { "files:read" }, Array.Empty<string>(),
            _ => Serialize(service.List()));

        Register(catalog, "dialogue.open", "Open Dialogue Graph",
            new[] { "path" }, new[] { "files:read" }, Array.Empty<string>(),
            input => Serialize(service.Open(Deserialize<PathRequest>(input).Path!)));

        Register(catalog, "dialogue.save", "Save Dialogue Graph",
            new[] { "name", "nodes", "edges" }, new[] { "files:read", "files:write" },
            new[] { EditorEventTypes.ProjectFilesChanged },
            input => Serialize(new GraphSaveDto(service.Save(Deserialize<SaveGraphRequest>(input)))),
            writesFiles: true);

        Register(catalog, "dialogue.validate", "Validate Dialogue Graph",
            new[] { "path" }, new[] { "files:read" }, Array.Empty<string>(),
            input => Serialize(service.Validate(Deserialize<PathRequest>(input).Path!)));

        Register(catalog, "dialogue.nodeTypes", "List Dialogue Node Types",
            Array.Empty<string>(), new[] { "files:read" }, Array.Empty<string>(),
            _ => Serialize(service.NodeTypes()));

        Register(catalog, "dialogue.databases", "List Dialogue Databases",
            Array.Empty<string>(), new[] { "database:read" }, Array.Empty<string>(),
            _ => Serialize(service.Databases()));

        Register(catalog, "dialogue.rows", "List Dialogue Rows",
            new[] { "databaseName" }, new[] { "database:read" }, Array.Empty<string>(),
            input => Serialize(service.Rows(RequireString(input, "databaseName"))));

        Register(catalog, "dialogue.rowSchema", "Describe Dialogue Row",
            new[] { "databaseName", "assetId" }, new[] { "database:read" }, Array.Empty<string>(),
            input => Serialize(service.RowSchema(
                RequireString(input, "databaseName"),
                RequireString(input, "assetId"))));

        Register(catalog, "dialogue.row.set", "Set Dialogue Row Field",
            new[] { "databaseName", "assetId", "fieldName" },
            new[] { "database:write" },
            new[] { EditorEventTypes.DatabaseChanged, EditorEventTypes.ProjectFilesChanged },
            input => Serialize(service.SetField(
                RequireString(input, "databaseName"),
                RequireString(input, "assetId"),
                RequireString(input, "fieldName"),
                ReadString(input, "rawValue"))),
            writesFiles: true);

        Register(catalog, "dialogue.sampleDatabase", "Create Sample Dialogue Database",
            Array.Empty<string>(), new[] { "files:write", "database:write" },
            new[] { EditorEventTypes.DatabaseChanged, EditorEventTypes.ProjectFilesChanged },
            _ => Serialize(service.CreateSampleDatabase()),
            writesFiles: true);
    }

    private static void Register(
        CommandCatalog catalog,
        string id,
        string title,
        string[] required,
        string[] permissions,
        string[] emittedEvents,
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
                MutatesFiles: writesFiles),
            (input, _) => execute(input));

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private static string RequireString(JsonElement input, string propertyName)
    {
        var value = ReadString(input, propertyName);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"'{propertyName}' is required.", propertyName);
        }

        return value.Trim();
    }

    private static string ReadString(JsonElement input, string propertyName)
    {
        if (!input.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return string.Empty;
        }

        return value.GetString() ?? string.Empty;
    }

    private sealed class PathRequest
    {
        public string? Path { get; set; }
    }
}
