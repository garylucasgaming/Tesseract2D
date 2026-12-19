using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Engine.Core.ECS.Components;

namespace Editor.Backend.Particles;

/// <summary>One scheduled emission burst in DTO form (camelCase on the wire).</summary>
public sealed record ParticleBurstDto(double Time, int Count);

/// <summary>Result of <c>particles.bursts.get</c>/<c>particles.bursts.set</c>.</summary>
public sealed record ParticleBurstsDto(
    string EntityId,
    string ComponentType,
    IReadOnlyList<ParticleBurstDto> Bursts);

/// <summary>Command input for <c>particles.bursts.set</c>.</summary>
public sealed class ParticleBurstsSetRequest
{
    public string? EntityId { get; set; }

    public string? ComponentType { get; set; }

    public List<ParticleBurstDto>? Bursts { get; set; }
}

/// <summary>
/// Backs the Particles tool's burst list editor: reads and writes the typed
/// <see cref="ParticleBurst"/> list on the live <see cref="ParticleEmitterComponent"/>.
/// Collections are not editable through the token-based <c>property.set</c>, so
/// this dedicated pair mirrors <c>shader.params.get</c>/<c>set</c>: only
/// <c>set</c> mutates the scene, and the command metadata (EmittedEvents +
/// MutatesScene) drives the PropertyChanged fan-out and dirty marking exactly
/// like <c>property.set</c> — the dispatcher publishes them, the service does not.
/// </summary>
public sealed class ParticleBurstService
{
    /// <summary>Sane cap: bursts are hand-authored, not data-driven, so 64 is plenty.</summary>
    public const int MaxBursts = 64;

    private readonly EditorSceneSession _session;

    public ParticleBurstService(EditorSceneSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>Reads the scheduled bursts stored on the selected entity's emitter.</summary>
    public ParticleBurstsDto Get(string entityId, string componentType)
    {
        var component = RequireComponent(entityId, componentType);
        return ToDto(entityId, componentType, component);
    }

    /// <summary>
    /// Replaces the burst list on the component with the validated input:
    /// times must be non-negative, counts non-negative, and the list caps at
    /// <see cref="MaxBursts"/> entries. The result is sorted by time so the
    /// update system's burst schedule fires in order.
    /// </summary>
    public ParticleBurstsDto Set(string entityId, string componentType, IEnumerable<ParticleBurstDto>? bursts)
    {
        var component = RequireComponent(entityId, componentType);
        var input = (bursts ?? Enumerable.Empty<ParticleBurstDto>()).ToList();

        if (input.Count > MaxBursts)
        {
            throw new InvalidOperationException(
                $"An emitter supports at most {MaxBursts} bursts (got {input.Count}).");
        }

        var validated = new List<ParticleBurst>(input.Count);
        foreach (var entry in input)
        {
            if (entry is null)
            {
                continue;
            }

            if (entry.Time < 0)
            {
                throw new InvalidOperationException($"Burst times must be non-negative (got {entry.Time}).");
            }

            if (entry.Count < 0)
            {
                throw new InvalidOperationException($"Burst counts must be non-negative (got {entry.Count}).");
            }

            validated.Add(new ParticleBurst((float)entry.Time, entry.Count));
        }

        validated.Sort((left, right) => left.Time.CompareTo(right.Time));
        component.Bursts = validated;
        return ToDto(entityId, componentType, component);
    }

    private static ParticleBurstsDto ToDto(string entityId, string componentType, ParticleEmitterComponent component)
        => new(
            entityId,
            componentType,
            component.Bursts.Select(burst => new ParticleBurstDto(
                Math.Round(burst.Time, 6, MidpointRounding.AwayFromZero),
                burst.Count)).ToList());

    private ParticleEmitterComponent RequireComponent(string entityId, string componentType)
    {
        if (string.IsNullOrWhiteSpace(entityId) || string.IsNullOrWhiteSpace(componentType))
        {
            throw new ArgumentException("An entity id and component type name are required.");
        }

        if (!_session.TryGetComponent(entityId, componentType, out var component) ||
            component is not ParticleEmitterComponent emitterComponent)
        {
            throw new InvalidOperationException(
                $"Entity '{entityId}' has no ParticleEmitterComponent to edit ('{componentType}').");
        }

        return emitterComponent;
    }
}

/// <summary>
/// Registers the Particles tool's burst commands. Everything else on the
/// emitter goes through the shared <c>property.*</c> commands.
/// </summary>
public static class ParticleCommands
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

    public static void Register(CommandCatalog catalog, ParticleBurstService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata("particles.bursts.get", "Get Particle Bursts", new[] { "entityId", "componentType" }, Array.Empty<string>(), "property:read", mutatesScene: false),
            (input, _) => Serialize(service.Get(RequireString(input, "entityId"), RequireString(input, "componentType"))));

        catalog.Register(
            CreateMetadata("particles.bursts.set", "Set Particle Bursts", new[] { "entityId", "componentType", "bursts" }, new[] { EditorEventTypes.PropertyChanged }, "property:write", mutatesScene: true),
            (input, _) =>
            {
                var request = Deserialize<ParticleBurstsSetRequest>(input);
                return Serialize(service.Set(request.EntityId!, request.ComponentType!, request.Bursts));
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
