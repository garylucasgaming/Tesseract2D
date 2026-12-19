using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

namespace Editor.Backend.Particles;

/// <summary>One starter emitter preset listed by <c>particles.preset.list</c> (camelCase on the wire).</summary>
public sealed record ParticlePresetSummaryDto(string Id, string Title, string Description);

/// <summary>
/// Result of <c>particles.applyPreset</c>: which preset landed on which entity,
/// whether the emitter component had to be created, and whether the entity has
/// a TransformComponent (particles need one to simulate in the scene).
/// </summary>
public sealed record ParticlePresetApplyResultDto(
    string EntityId,
    string PresetId,
    bool ComponentCreated,
    bool HasTransformComponent);

// ---------------------------------------------------------------------------
// Preset file DTOs (camelCase on disk, mirroring the editable emitter surface;
// they are plain JSON — never engine YAML — so tool bundles stay portable).
// ---------------------------------------------------------------------------

internal sealed record ParticleVector2Dto(float X, float Y);

internal sealed record ParticleVector4Dto(float R, float G, float B, float A);

internal sealed record ParticlePresetValuesDto(
    ParticlePresetEmissionDto? Emission,
    ParticlePresetStartDto? Start,
    ParticlePresetRandomnessDto? Randomness,
    ParticlePresetOverLifetimeDto? OverLifetime,
    ParticlePresetBehaviorDto? Behavior,
    ParticlePresetRendererDto? Renderer);

internal sealed record ParticlePresetEmissionDto(
    float RateOverTime,
    List<ParticleBurstDto>? Bursts,
    string? EmissionShape,
    ParticleVector2Dto? ShapeExtents,
    int MaxParticles);

internal sealed record ParticlePresetStartDto(
    float StartLifetime,
    float StartSpeed,
    float StartSize,
    float StartRotation,
    ParticleVector4Dto? StartColor);

internal sealed record ParticlePresetRandomnessDto(
    float StartLifetimeRandomness,
    float StartSpeedRandomness,
    float StartSizeRandomness,
    float StartRotationRandomness,
    float StartColorRandomness);

/// <summary>Curve asset paths ship EMPTY by design: presets never reference project-specific assets.</summary>
internal sealed record ParticlePresetOverLifetimeDto(
    string? SizeCurvePath,
    string? SpeedCurvePath,
    string? RotationCurvePath,
    string? ColorCurvePath,
    string? GravityCurvePath);

internal sealed record ParticlePresetBehaviorDto(
    bool Looping,
    bool PlayOnAwake,
    string? SimulationSpace,
    float GravityModifier,
    float TurbulenceStrength,
    string? BlendMode);

internal sealed record ParticlePresetRendererDto(
    string? TexturePath,
    string? SortingLayer,
    float LayerDepth);

internal sealed record ParticlePresetFileDto(
    string? Title,
    string? Description,
    ParticlePresetValuesDto? Values);

/// <summary>
/// Loads the Particles tool's starter presets (fire/smoke/sparks/rain) from the
/// bundle folder next to the tool manifest — the ThemePresetService storage
/// pattern (doc 37 §3.2's "raw files, no database coupling" recommendation):
/// plain camelCase JSON under <c>Tools/builtins/particles/presets/</c>, resolved
/// relative to the app base directory exactly like the theme bundle.
/// <para/>
/// Apply semantics: the preset creates a
/// <see cref="ParticleEmitterComponent"/> on the target entity when absent
/// (through <see cref="EditorSceneSession.AddComponent"/>, the same path the
/// Inspector's component picker uses) and then overwrites the component's
/// editable emission/start/randomness/behavior/renderer fields with the preset
/// values. Runtime-only members (isPlaying/playbackTime, the loaded Texture)
/// and any fields a preset section omits are left untouched. Curve paths ship
/// empty — presets must not reference project-specific assets.
/// </summary>
public sealed class ParticlePresetService
{
    private const string EmitterComponentType = "Engine.Core.ECS.Components.ParticleEmitterComponent";
    private const string TransformComponentType = "TransformComponent";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _presetDirectory;
    private readonly EditorSceneSession _session;

    public ParticlePresetService(string presetDirectory, EditorSceneSession session)
    {
        if (string.IsNullOrWhiteSpace(presetDirectory))
        {
            throw new ArgumentException("A preset directory is required.", nameof(presetDirectory));
        }

        _presetDirectory = presetDirectory;
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public string PresetDirectory => _presetDirectory;

    /// <summary>
    /// Lists the shipped presets (id/title/description). Invalid files are
    /// skipped, never thrown to the caller — same rule as ThemePresetService.
    /// </summary>
    public IReadOnlyList<ParticlePresetSummaryDto> List()
    {
        if (!Directory.Exists(_presetDirectory))
        {
            return Array.Empty<ParticlePresetSummaryDto>();
        }

        var summaries = new List<ParticlePresetSummaryDto>();
        foreach (var file in Directory.EnumerateFiles(_presetDirectory, "*.json").OrderBy(path => path, StringComparer.Ordinal))
        {
            try
            {
                var document = JsonSerializer.Deserialize<ParticlePresetFileDto>(File.ReadAllText(file), JsonOptions);
                if (document is null || document.Values is null)
                {
                    continue;
                }

                var id = Path.GetFileNameWithoutExtension(file);
                summaries.Add(new ParticlePresetSummaryDto(
                    id,
                    string.IsNullOrWhiteSpace(document.Title) ? id : document.Title.Trim(),
                    string.IsNullOrWhiteSpace(document.Description) ? string.Empty : document.Description.Trim()));
            }
            catch (JsonException)
            {
                // Unreadable preset files degrade the list instead of failing it.
            }
            catch (IOException)
            {
            }
        }

        return summaries;
    }

    /// <summary>
    /// Applies the named preset to the given entity: creates the emitter
    /// component when absent, else overwrites the editable fields with the
    /// preset values. Throws when the preset or entity does not exist, or when
    /// a preset carries a value the emitter cannot represent.
    /// </summary>
    public ParticlePresetApplyResultDto Apply(string entityId, string presetId)
    {
        if (string.IsNullOrWhiteSpace(entityId))
        {
            throw new ArgumentException("An entity id is required.", nameof(entityId));
        }

        if (string.IsNullOrWhiteSpace(presetId) || !IsSafePresetId(presetId))
        {
            throw new ArgumentException($"'{presetId}' is not a valid preset id.", nameof(presetId));
        }

        var preset = LoadPreset(presetId);
        var created = false;
        if (!_session.TryGetComponent(entityId, "ParticleEmitterComponent", out var existing) ||
            existing is not ParticleEmitterComponent)
        {
            // Same add path the Inspector's component picker drives: dirty
            // tracked by the session, hierarchy DTO refreshed for callers.
            _session.AddComponent(entityId, EmitterComponentType);
            created = true;
        }

        var component = RequireEmitter(entityId);
        ApplyValues(component, preset);
        _session.TryGetComponent(entityId, TransformComponentType, out var transform);
        return new ParticlePresetApplyResultDto(
            entityId,
            presetId,
            created,
            transform is not null);
    }

    private ParticlePresetValuesDto LoadPreset(string presetId)
    {
        foreach (var summary in List())
        {
            if (string.Equals(summary.Id, presetId, StringComparison.OrdinalIgnoreCase))
            {
                var path = Path.Combine(_presetDirectory, $"{summary.Id}.json");
                var document = JsonSerializer.Deserialize<ParticlePresetFileDto>(File.ReadAllText(path), JsonOptions);
                return document?.Values
                    ?? throw new InvalidOperationException($"Preset '{presetId}' does not carry emitter values.");
            }
        }

        throw new InvalidOperationException($"No particle preset with id '{presetId}' was found.");
    }

    private ParticleEmitterComponent RequireEmitter(string entityId)
    {
        if (_session.TryGetComponent(entityId, "ParticleEmitterComponent", out var component) &&
            component is ParticleEmitterComponent emitter)
        {
            return emitter;
        }

        throw new InvalidOperationException($"Entity '{entityId}' has no ParticleEmitterComponent after applying the preset.");
    }

    private static void ApplyValues(ParticleEmitterComponent component, ParticlePresetValuesDto preset)
    {
        // Emission
        if (preset.Emission is { } emission)
        {
            component.RateOverTime = Math.Max(0f, emission.RateOverTime);
            component.Bursts = ValidateBursts(emission.Bursts);
            if (emission.EmissionShape is not null)
            {
                component.EmissionShape = ParseEnum<ParticleEmissionShape>(
                    emission.EmissionShape, "emission shape");
            }

            if (emission.ShapeExtents is { } extents)
            {
                component.ShapeExtents = new Vector2(extents.X, extents.Y);
            }

            component.MaxParticles = Math.Max(1, emission.MaxParticles);
        }

        // Start properties
        if (preset.Start is { } start)
        {
            component.StartLifetime = Math.Max(1e-3f, start.StartLifetime);
            component.StartSpeed = Math.Max(0f, start.StartSpeed);
            component.StartSize = Math.Max(1e-3f, start.StartSize);
            component.StartRotation = start.StartRotation;
            if (start.StartColor is { } color)
            {
                component.StartColor = new Vector4(
                    color.R, color.G, color.B, color.A);
            }
        }

        // Randomness
        if (preset.Randomness is { } randomness)
        {
            component.StartLifetimeRandomness = Math.Max(0f, randomness.StartLifetimeRandomness);
            component.StartSpeedRandomness = Math.Max(0f, randomness.StartSpeedRandomness);
            component.StartSizeRandomness = Math.Max(0f, randomness.StartSizeRandomness);
            component.StartRotationRandomness = Math.Max(0f, randomness.StartRotationRandomness);
            component.StartColorRandomness = Math.Max(0f, randomness.StartColorRandomness);
        }

        // Over-lifetime curve paths (shipped empty: presets never reference
        // project-specific assets; empty strings map to the component's null).
        if (preset.OverLifetime is { } overLifetime)
        {
            component.SizeCurvePath = NullIfEmpty(overLifetime.SizeCurvePath);
            component.SpeedCurvePath = NullIfEmpty(overLifetime.SpeedCurvePath);
            component.RotationCurvePath = NullIfEmpty(overLifetime.RotationCurvePath);
            component.ColorCurvePath = NullIfEmpty(overLifetime.ColorCurvePath);
            component.GravityCurvePath = NullIfEmpty(overLifetime.GravityCurvePath);
        }

        // Behavior
        if (preset.Behavior is { } behavior)
        {
            component.Looping = behavior.Looping;
            component.PlayOnAwake = behavior.PlayOnAwake;
            if (behavior.SimulationSpace is not null)
            {
                component.SimulationSpace = ParseEnum<ParticleSimulationSpace>(
                    behavior.SimulationSpace, "simulation space");
            }

            component.GravityModifier = behavior.GravityModifier;
            component.TurbulenceStrength = Math.Max(0f, behavior.TurbulenceStrength);
            if (behavior.BlendMode is not null)
            {
                component.BlendMode = ParseEnum<ParticleBlendMode>(
                    behavior.BlendMode, "blend mode");
            }
        }

        // Renderer
        if (preset.Renderer is { } renderer)
        {
            component.TexturePath = NullIfEmpty(renderer.TexturePath);
            if (renderer.SortingLayer is not null)
            {
                component.SortingLayer = ParseEnum<DrawLayer>(renderer.SortingLayer, "sorting layer");
            }

            component.LayerDepth = renderer.LayerDepth;
        }
    }

    private static List<ParticleBurst> ValidateBursts(List<ParticleBurstDto>? bursts)
    {
        var input = (bursts ?? Enumerable.Empty<ParticleBurstDto>()).ToList();
        if (input.Count > ParticleBurstService.MaxBursts)
        {
            throw new InvalidOperationException(
                $"An emitter supports at most {ParticleBurstService.MaxBursts} bursts (got {input.Count}).");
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
        return validated;
    }

    private static T ParseEnum<T>(string value, string field)
        where T : struct, Enum
        => Enum.TryParse<T>(value, ignoreCase: true, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"Preset '{field}' '{value}' is not a valid {typeof(T).Name}.");

    private static string? NullIfEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;

    private static bool IsSafePresetId(string id)
        => id.All(character => char.IsLetterOrDigit(character) || character is '-' or '_' || char.IsWhiteSpace(character));
}

/// <summary>
/// Registers the Particles tool's preset commands (T5). <c>particles.preset.list</c>
/// is read-only; <c>particles.applyPreset</c> mutates the scene, so the
/// dispatcher marks the scene dirty and rejects it while the simulation plays —
/// and it fans out PropertyChanged (edited emitter values) plus
/// SceneHierarchyChanged (the emitter component may have just been created, so
/// open Inspector windows refresh their component list).
/// </summary>
public static class ParticlePresetCommands
{
    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static void Register(CommandCatalog catalog, ParticlePresetService service)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(service);

        catalog.Register(
            CreateMetadata("particles.preset.list", "List Particle Presets", Array.Empty<string>(), Array.Empty<string>(), "property:read", mutatesScene: false),
            (_, _) => Serialize(new { presets = service.List() }));

        catalog.Register(
            CreateMetadata(
                "particles.applyPreset",
                "Apply Particle Preset",
                new[] { "entityId", "presetId" },
                new[] { EditorEventTypes.PropertyChanged, EditorEventTypes.SceneHierarchyChanged },
                "property:write",
                mutatesScene: true),
            (input, _) => Serialize(service.Apply(
                RequireString(input, "entityId"),
                RequireString(input, "presetId"))));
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

    private static JsonElement Serialize<T>(T value)
        => JsonSerializer.SerializeToElement(value, OutputOptions);
}
