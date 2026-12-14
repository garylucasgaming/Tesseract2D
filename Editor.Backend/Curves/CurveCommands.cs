using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;

namespace Editor.Backend.Curves;

/// <summary>
/// Registers the CurveEditor tool's curve-asset commands. Everything mutates
/// asset files, never the live scene, so all commands are
/// <see cref="CommandMetadata.MutatesScene">MutatesScene: false</see>; only
/// <c>curve.save</c> writes (and emits <see cref="EditorEventTypes.ProjectFilesChanged"/>).
/// </summary>
public static class CurveCommands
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

    public static void Register(CommandCatalog catalog, CurveToolService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata(
                "curve.list",
                "List Curves",
                Array.Empty<string>(),
                emittedEvents: Array.Empty<string>()),
            (_, _) => Serialize(service.List()));

        catalog.Register(
            CreateMetadata(
                "curve.get",
                "Get Curve",
                new[] { "path" },
                emittedEvents: Array.Empty<string>()),
            (input, _) =>
            {
                var request = Deserialize<GetRequest>(input);
                return Serialize(service.Get(request.Path!));
            });

        catalog.Register(
            CreateMetadata(
                "curve.save",
                "Save Curve",
                new[] { "name", "defaultMode", "keys" },
                emittedEvents: new[] { EditorEventTypes.ProjectFilesChanged },
                writesFiles: true),
            (input, _) =>
            {
                var request = Deserialize<SaveCurveRequest>(input);
                var path = service.Save(request);
                return Serialize(new CurveSaveDto(path));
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
}

/// <summary>Result of <c>curve.save</c>.</summary>
public sealed record CurveSaveDto(string RelativePath);
