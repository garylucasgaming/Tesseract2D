using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;

namespace Editor.Backend.Shaders;

/// <summary>
/// Registers the Inspector's Shader Parameters commands (P3):
/// <c>shader.params.describe</c> (effect key → parsed <c>@juicefx</c>
/// annotation from the .fx source on disk), <c>shader.params.get</c> (typed
/// values on the live component) and <c>shader.params.set</c> (typed list
/// write with seed/prune semantics — <see cref="ShaderParameterService.Set"/>).
/// Only <c>set</c> mutates the scene (through
/// <see cref="Engine.Core.ECS.Components.ShaderComponent.SetParameters"/>),
/// mirroring <c>property.set</c>'s metadata contract.
/// </summary>
public static class ShaderParameterCommands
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

    public static void Register(CommandCatalog catalog, ShaderParameterService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata("shader.params.describe", "Describe Shader Parameters", new[] { "effectKey" }, Array.Empty<string>(), "property:read", mutatesScene: false),
            (input, _) => Serialize(service.Describe(RequireString(input, "effectKey"))));

        catalog.Register(
            CreateMetadata("shader.params.get", "Get Shader Parameters", new[] { "entityId", "componentType" }, Array.Empty<string>(), "property:read", mutatesScene: false),
            (input, _) => Serialize(service.Get(RequireString(input, "entityId"), RequireString(input, "componentType"))));

        catalog.Register(
            CreateMetadata("shader.params.set", "Set Shader Parameters", new[] { "entityId", "componentType", "parameters" }, new[] { EditorEventTypes.PropertyChanged }, "property:write", mutatesScene: true),
            (input, _) =>
            {
                var request = Deserialize<ShaderParamsSetRequest>(input);
                return Serialize(service.Set(request.EntityId!, request.ComponentType!, request.Parameters));
            });
    }

    private static CommandMetadata CreateMetadata(
        string id,
        string title,
        string[] required,
        string[] emittedEvents,
        string permission,
        bool mutatesScene)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: emittedEvents,
            Permissions: new[] { permission },
            Undoable: false,
            MutatesScene: mutatesScene);

    private static string RequireString(JsonElement input, string field)
    {
        if (input.ValueKind != JsonValueKind.Object ||
            !input.TryGetProperty(field, out var element) ||
            element.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(element.GetString()))
        {
            throw new ArgumentException($"A '{field}' is required.", nameof(input));
        }

        return element.GetString()!;
    }

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);
}
