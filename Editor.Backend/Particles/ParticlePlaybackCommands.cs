using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Scenes;
using Engine.Core.ECS.Components;

namespace Editor.Backend.Particles;

/// <summary>
/// Result of <c>particles.playback</c>: the live playback state of the
/// selected entity's emitter after the requested action (camelCase on the
/// wire). <c>loopPeriod</c> mirrors <c>ParticleUpdateSystem.LoopPeriod</c>
/// (max of the last burst time and StartLifetime) so the tool's scrub slider
/// has its range; the authority stays with the update system's rule.
/// </summary>
public sealed record ParticlePlaybackDto(
    string EntityId,
    string ComponentType,
    string Action,
    bool IsPlaying,
    bool IsPaused,
    double PlaybackTime,
    double LoopPeriod);

/// <summary>
/// Backs the Particles tool's preview playback controls (doc 37 T3):
/// play/pause/resume/stop/restart/status and the scrub seek on the selected
/// entity's <see cref="ParticleEmitterComponent"/>. The actions only set
/// runtime request flags / bookkeeping on the component
/// (<c>Play()/Stop()/Pause()/Resume()/Scrub()</c>, the M5/T3 seam the update
/// system consumes on its next pass) — no serializable scene state changes,
/// so unlike <c>property.set</c> this command is <c>MutatesScene: false</c>.
/// It still carries <c>RequiresEditorMode: true</c>: the runtime state these
/// flags describe belongs to the editor's own emitter, so the whole group is
/// rejected while the simulation is playing (mirrors
/// <c>viewport.mode.set</c>), and the tool surfaces the dispatcher's error
/// like any rejected edit.
/// </summary>
public sealed class ParticlePlaybackService
{
    /// <summary>Accepted <c>particles.playback</c> actions.</summary>
    public const string ActionStatus = "status";
    public const string ActionPlay = "play";
    public const string ActionPause = "pause";
    public const string ActionResume = "resume";
    public const string ActionStop = "stop";
    public const string ActionRestart = "restart";

    private readonly EditorSceneSession _session;

    public ParticlePlaybackService(EditorSceneSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>Reads the playback state without changing anything.</summary>
    public ParticlePlaybackDto Status(string entityId, string componentType)
        => ToDto(entityId, componentType, RequireComponent(entityId, componentType), ActionStatus);

    /// <summary>
    /// Action dispatch for <c>particles.playback</c>. Unknown actions fail
    /// with a descriptive error (the tool surfaces it like any command
    /// failure); everything but <see cref="ActionStatus"/> is a live control.
    /// </summary>
    public ParticlePlaybackDto Dispatch(string entityId, string componentType, string action)
        => action?.Trim().ToLowerInvariant() switch
        {
            ActionStatus => Status(entityId, componentType),
            ActionPlay => Play(entityId, componentType),
            ActionPause => Pause(entityId, componentType),
            ActionResume => Resume(entityId, componentType),
            ActionStop => Stop(entityId, componentType),
            ActionRestart => Restart(entityId, componentType),
            _ => throw new ArgumentException(
                $"'{action}' is not a playback action; use one of: {ActionStatus}, {ActionPlay}, {ActionPause}, {ActionResume}, {ActionStop}, {ActionRestart}.",
                nameof(action)),
        };

    public ParticlePlaybackDto Play(string entityId, string componentType)
    {
        var component = RequireComponent(entityId, componentType);
        component.Play();
        return ToDto(entityId, componentType, component, ActionPlay);
    }

    public ParticlePlaybackDto Pause(string entityId, string componentType)
    {
        var component = RequireComponent(entityId, componentType);
        component.Pause();
        return ToDto(entityId, componentType, component, ActionPause);
    }

    public ParticlePlaybackDto Resume(string entityId, string componentType)
    {
        var component = RequireComponent(entityId, componentType);
        component.Resume();
        return ToDto(entityId, componentType, component, ActionResume);
    }

    public ParticlePlaybackDto Stop(string entityId, string componentType)
    {
        var component = RequireComponent(entityId, componentType);
        component.Stop();
        return ToDto(entityId, componentType, component, ActionStop);
    }

    /// <summary>
    /// Restart is the same request as play (<see cref="ParticleEmitterComponent.Play"/>
    /// is already a full restart: pool cleared, bursts re-fired); the distinct
    /// action name only keeps the tool's button intent explicit.
    /// </summary>
    public ParticlePlaybackDto Restart(string entityId, string componentType)
    {
        var component = RequireComponent(entityId, componentType);
        component.Play();
        return ToDto(entityId, componentType, component, ActionRestart);
    }

    /// <summary>
    /// Seeks the emitter clock to <paramref name="time"/> seconds via the
    /// component's <see cref="ParticleEmitterComponent.Scrub"/> seam. Negative
    /// times clamp to 0 here; the update system clamps/wraps into the loop
    /// period when it consumes the request.
    /// </summary>
    public ParticlePlaybackDto Scrub(string entityId, string componentType, double time)
    {
        var component = RequireComponent(entityId, componentType);
        component.Scrub((float)Math.Max(0d, time));
        return ToDto(entityId, componentType, component, "scrub");
    }

    /// <summary>
    /// Mirrors <c>ParticleUpdateSystem.LoopPeriod</c> (private to the engine):
    /// max(last burst time, StartLifetime), floored like the system's
    /// MinLoopPeriod. Read-only projection for the scrub slider's range.
    /// </summary>
    private static double LoopPeriod(ParticleEmitterComponent component)
    {
        double lastBurst = 0d;
        foreach (var burst in component.Bursts)
        {
            if (burst.Time > lastBurst)
            {
                lastBurst = burst.Time;
            }
        }

        return Math.Max(lastBurst, Math.Max(component.StartLifetime, 1e-3d));
    }

    private static ParticlePlaybackDto ToDto(
        string entityId,
        string componentType,
        ParticleEmitterComponent component,
        string action)
        => new(
            entityId,
            componentType,
            action,
            component.isPlaying,
            component.isPaused,
            Math.Round(component.playbackTime, 6, MidpointRounding.AwayFromZero),
            Math.Round(LoopPeriod(component), 6, MidpointRounding.AwayFromZero));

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
                $"Entity '{entityId}' has no ParticleEmitterComponent to control ('{componentType}').");
        }

        return emitterComponent;
    }
}

/// <summary>
/// Registers the Particles tool's playback commands: one action-dispatch
/// command for play/pause/resume/stop/restart/status and one for the scrub
/// seek. Everything else on the emitter goes through the shared
/// <c>property.*</c> commands and <c>particles.bursts.*</c>.
/// </summary>
public static class ParticlePlaybackCommands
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

    public static void Register(CommandCatalog catalog, ParticlePlaybackService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata("particles.playback", "Control Particle Playback", new[] { "entityId", "componentType", "action" }),
            (input, _) => Serialize(service.Dispatch(RequireString(input, "entityId"), RequireString(input, "componentType"), RequireString(input, "action"))));

        catalog.Register(
            CreateMetadata("particles.scrub", "Scrub Particle Playback", new[] { "entityId", "componentType", "time" }),
            (input, _) => Serialize(service.Scrub(
                RequireString(input, "entityId"),
                RequireString(input, "componentType"),
                RequireNumber(input, "time"))));
    }

    private static CommandMetadata CreateMetadata(string id, string title, string[] required)
        => new(
            Id: id,
            Title: title,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: Array.Empty<string>(),
            Permissions: new[] { "property:write" },
            Undoable: false,
            MutatesScene: false,
            RequiresEditorMode: true);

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

    private static double RequireNumber(JsonElement input, string field)
    {
        if (input.ValueKind != JsonValueKind.Object ||
            !input.TryGetProperty(field, out var element) ||
            (element.ValueKind != JsonValueKind.Number && element.ValueKind != JsonValueKind.String) ||
            (element.ValueKind == JsonValueKind.String && !double.TryParse(element.GetString(), out _)) ||
            (element.ValueKind == JsonValueKind.Number && !element.TryGetDouble(out _)))
        {
            throw new ArgumentException($"A numeric '{field}' is required.", nameof(input));
        }

        return element.ValueKind == JsonValueKind.Number
            ? element.GetDouble()
            : double.Parse(element.GetString()!);
    }

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);
}
