using Engine.Core.Runtime;

namespace Editor.Backend.Audio;

/// <summary>
/// One serialized effect slot crossing the editor command boundary (the
/// chiptune tool and mixer UI round-trip these; shapes mirror
/// <c>AudioEffectSlot</c> exactly). Values are re-clamped by the engine model
/// on every DTO→model conversion, so malformed payloads cannot corrupt YAML.
/// </summary>
public sealed record EffectSlotDto(
    string Type,
    float Mix,
    float TimeMs,
    float Feedback,
    float RateHz,
    float DepthMs,
    float CutoffHz,
    float Q,
    float Drive,
    float RoomSize,
    float Damp,
    float ThresholdDb,
    float Ratio,
    float AttackMs,
    float ReleaseMs,
    float MakeupDb);

/// <summary>One aux send crossing the command boundary (mirrors <see cref="AudioBusSend"/>).</summary>
public sealed record BusSendDto(string Target, float Level);

/// <summary>Sidechain ducking fields of one bus (mirrors <see cref="AudioBus"/>'s sidechain settings).</summary>
public sealed record BusSidechainDto(string Source, float ThresholdDb, float Ratio, float AttackMs, float ReleaseMs);
