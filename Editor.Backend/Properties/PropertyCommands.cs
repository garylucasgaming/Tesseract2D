using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Engine.Core.ECS;

namespace Editor.Backend.Properties;

/// <summary>
/// Registers typed property schema/read/write commands. Live targets are supplied by
/// a resolver so no engine instance crosses the command boundary.
/// </summary>
public static class PropertyCommands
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
        PropertySchemaService service,
        Func<string, string, object?> targetResolver,
        Func<string, GameObject?>? entityResolver = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(targetResolver);

        catalog.Register(
            CreateMetadata(
                "property.describe",
                "Describe Property Schema",
                new[] { "typeName" },
                Array.Empty<string>(),
                "property:read",
                mutatesScene: false),
            (input, _) =>
            {
                var request = Deserialize<DescribeRequest>(input);
                if (string.IsNullOrWhiteSpace(request.TypeName))
                {
                    throw new ArgumentException("A component type name is required.", nameof(request.TypeName));
                }

                return Serialize(service.GetSchema(request.TypeName!, request.IncludeReadOnly));
            });

        catalog.Register(
            CreateMetadata(
                "property.get",
                "Get Property Value",
                new[] { "entityId", "componentTypeName", "propertyName" },
                Array.Empty<string>(),
                "property:read",
                mutatesScene: false),
            (input, _) =>
            {
                var request = Deserialize<PropertyRequest>(input);
                var target = ResolveTarget(targetResolver, entityResolver, request);
                RequirePropertyName(request.PropertyName);

                var value = service.GetValue(target, request.PropertyName!, ToContext(request))
                    ?? throw new InvalidOperationException(
                        $"Property '{request.PropertyName}' is not exposed on '{request.ComponentTypeName}'.");
                return Serialize(value);
            });

        catalog.Register(
            CreateMetadata(
                "property.set",
                "Set Property Value",
                new[] { "entityId", "componentTypeName", "propertyName", "rawValue" },
                new[] { EditorEventTypes.PropertyChanged },
                "property:write",
                mutatesScene: true),
            (input, _) =>
            {
                var request = Deserialize<PropertyRequest>(input);
                var target = ResolveTarget(targetResolver, entityResolver, request);
                RequirePropertyName(request.PropertyName);

                if (!service.TrySetValue(target, request.PropertyName!, request.RawValue ?? string.Empty, out var error))
                {
                    throw new InvalidOperationException(error);
                }

                var value = service.GetValue(target, request.PropertyName!, ToContext(request))
                    ?? throw new InvalidOperationException(
                        $"Property '{request.PropertyName}' is not exposed on '{request.ComponentTypeName}'.");
                return Serialize(value);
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

    private static T Deserialize<T>(JsonElement input)
        where T : class
        => input.Deserialize<T>(InputOptions)
           ?? throw new InvalidOperationException("Command input was empty.");

    private static object ResolveTarget(
        Func<string, string, object?> targetResolver,
        Func<string, GameObject?>? entityResolver,
        PropertyRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.EntityId) || string.IsNullOrWhiteSpace(request.ComponentTypeName))
        {
            throw new ArgumentException("An entity id and component type name are required.");
        }

        // The entity card describes GameObject itself; its "target" is the
        // entity rather than an attached component.
        if (IsGameObjectTypeName(request.ComponentTypeName!))
        {
            return entityResolver?.Invoke(request.EntityId!)
                ?? throw new InvalidOperationException(
                    $"No live entity '{request.EntityId}' was found.");
        }

        return targetResolver(request.EntityId!, request.ComponentTypeName!)
            ?? throw new InvalidOperationException(
                $"No live component '{request.ComponentTypeName}' was found on entity '{request.EntityId}'.");
    }

    private static bool IsGameObjectTypeName(string typeName)
        => string.Equals(typeName, typeof(GameObject).FullName, StringComparison.OrdinalIgnoreCase)
           || string.Equals(typeName, nameof(GameObject), StringComparison.OrdinalIgnoreCase);

    private static void RequirePropertyName(string? propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            throw new ArgumentException("A property name is required.", nameof(propertyName));
        }
    }

    private static PropertyValueContext ToContext(PropertyRequest request)
        => new(request.EntityId, request.GameEventComponentTypeName);

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);

    private sealed class DescribeRequest
    {
        public string? TypeName { get; set; }

        /// <summary>Condition-picker mode: also describe get-only properties (and [HideInInspector] ones), so read-only runtime state is selectable as a condition source.</summary>
        public bool IncludeReadOnly { get; set; }
    }

    private sealed class PropertyRequest
    {
        public string? EntityId { get; set; }

        public string? ComponentTypeName { get; set; }

        public string? PropertyName { get; set; }

        public string? RawValue { get; set; }

        public string? GameEventComponentTypeName { get; set; }
    }
}
