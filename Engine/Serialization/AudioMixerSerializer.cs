using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    public sealed class AudioEffectSlotDTO
    {
        public string Type { get; set; } = "Delay";
        public float Mix { get; set; } = 1f;
        public float TimeMs { get; set; } = 250f;
        public float Feedback { get; set; } = 0.35f;
        public float RateHz { get; set; } = 1f;
        public float DepthMs { get; set; } = 3f;
        public float CutoffHz { get; set; } = 8000f;
        public float Q { get; set; } = 0.707f;
        public float Drive { get; set; } = 2f;
        public float RoomSize { get; set; } = 0.5f;
        public float Damp { get; set; } = 0.5f;
        public float ThresholdDb { get; set; } = -20f;
        public float Ratio { get; set; } = 4f;
        public float AttackMs { get; set; } = 5f;
        public float ReleaseMs { get; set; } = 150f;
        public float MakeupDb { get; set; }
    }

    public sealed class AudioBusSendDTO
    {
        public string Target { get; set; } = string.Empty;
        public float Level { get; set; } = 1f;
    }

    public sealed class AudioBusDTO
    {
        public string Name { get; set; } = AudioMixer.MasterBusName;
        public float Gain { get; set; } = 1f;
        public bool Mute { get; set; }
        public bool Solo { get; set; }

        // Phase 3b additions (schema stays additive at version 1: old files
        // without these keys deserialize to the defaults above, and these keys
        // are ignored by older builds thanks to IgnoreUnmatchedProperties).
        public List<AudioEffectSlotDTO> Effects { get; set; } = new();
        public List<AudioBusSendDTO> Sends { get; set; } = new();
        public string SidechainSource { get; set; } = string.Empty;
        public float SidechainThresholdDb { get; set; } = -20f;
        public float SidechainRatio { get; set; } = 4f;
        public float SidechainAttackMs { get; set; } = 5f;
        public float SidechainReleaseMs { get; set; } = 150f;
    }

    public sealed class AudioMixerDataDTO
    {
        public int Version { get; set; } = AudioMixerSerializer.FormatVersion;
        public List<AudioBusDTO> Buses { get; set; } = new();
    }

    /// <summary>
    /// Reader/writer for the project-level <c>.mixer</c> YAML asset (referenced
    /// from <c>ProjectManifest.AudioMixer</c> as a project-relative path, e.g.
    /// <c>Content/Assets/Audio/Mixer.mixer</c>). Mirrors the other versioned
    /// YAML serializers: NullNamingConvention, lenient loads with
    /// <c>IgnoreUnmatchedProperties</c>, and <see cref="SerializationVersion.Validate"/>
    /// on the load path. A literal <c>{}</c> (or a file with no buses) loads as a
    /// unity-gain Master-only mixer, so an empty asset stays playable.
    /// </summary>
    public static class AudioMixerSerializer
    {
        /// <summary>Pinned AudioMixer schema version; the DTO default references this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;

        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void Save(AudioMixer mixer, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(mixer);

            if(string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A mixer file path is required.", nameof(absoluteFilePath));

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if(!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            var dto = BuildDto(mixer);
            using(var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, dto);
            }
        }

        /// <summary>Serializes a mixer to a YAML string (in-memory round-trips and tests).</summary>
        public static string SaveToString(AudioMixer mixer)
        {
            ArgumentNullException.ThrowIfNull(mixer);

            using(var writer = new StringWriter())
            {
                Serializer.Serialize(writer, BuildDto(mixer));
                return writer.ToString();
            }
        }

        /// <summary>
        /// Lenient load: a missing or unreadable file returns null (the implicit
        /// Master fallback) instead of throwing, so a stale manifest reference
        /// can never break scene playback.
        /// </summary>
        public static AudioMixer? Load(string absoluteFilePath)
        {
            if(string.IsNullOrWhiteSpace(absoluteFilePath) || !File.Exists(absoluteFilePath))
                return null;

            try
            {
                return LoadFromString(File.ReadAllText(absoluteFilePath), absoluteFilePath);
            }
            catch(Exception exception) when(exception is not SerializationVersionException)
            {
                Log.Warning(
                    $"[Serialization] AudioMixer '{absoluteFilePath}' failed to load ({exception.Message}); using the implicit Master bus.",
                    source: "AudioMixerSerializer",
                    category: "serialization");
                return null;
            }
        }

        /// <summary>
        /// Parses a mixer from YAML (tests, editor pre-save validation). A
        /// version above <see cref="SerializationVersion.Current"/> throws; a
        /// missing buses list deserializes to the DTO default and still yields a
        /// unity-gain Master via <see cref="AudioMixer.EnsureMasterBus"/>.
        /// </summary>
        public static AudioMixer LoadFromString(string yaml, string sourceName = "<in-memory>")
        {
            var dto = Deserializer.Deserialize<AudioMixerDataDTO>(yaml ?? string.Empty)
                ?? new AudioMixerDataDTO();

            SerializationVersion.Validate(dto.Version, "AudioMixer", sourceName);
            dto.Buses ??= new List<AudioBusDTO>();

            return new AudioMixer(dto.Buses.Select(bus =>
            {
                bus ??= new AudioBusDTO();
                var effects = new List<AudioEffectSlot>();
                foreach (var slot in bus.Effects ?? new List<AudioEffectSlotDTO>())
                {
                    if (slot is null)
                        continue;

                    // Unknown built-in types are warned about here
                    // (normalization in AudioMixer would silently drop them
                    // otherwise) and skipped, never fatal: a bad slot must not
                    // break the whole mixer load.
                    var slotModel = ToSlotModel(slot);
                    if (!slotModel.IsKnownType)
                    {
                        Log.Warning(
                            $"[Serialization] AudioMixer '{sourceName}': unknown effect type '{slot.Type}' on bus '{bus.Name}'; slot skipped.",
                            source: "AudioMixerSerializer",
                            category: "serialization");
                        continue;
                    }

                    effects.Add(slotModel);
                }

                var sends = new List<AudioBusSend>();
                foreach (var send in bus.Sends ?? new List<AudioBusSendDTO>())
                {
                    if (send is null || string.IsNullOrWhiteSpace(send.Target))
                        continue;

                    sends.Add(new AudioBusSend(send.Target.Trim(), Math.Clamp(send.Level, 0f, 1f)));
                }

                return new AudioBus(bus.Name)
                {
                    Gain = bus.Gain,
                    Mute = bus.Mute,
                    Solo = bus.Solo,
                    Effects = effects,
                    Sends = sends,
                    SidechainSource = bus.SidechainSource ?? string.Empty,
                    SidechainThresholdDb = bus.SidechainThresholdDb,
                    SidechainRatio = bus.SidechainRatio,
                    SidechainAttackMs = bus.SidechainAttackMs,
                    SidechainReleaseMs = bus.SidechainReleaseMs,
                };
            }));
        }

        private static AudioEffectSlot ToSlotModel(AudioEffectSlotDTO dto)
        {
            var slot = new AudioEffectSlot
            {
                Type = dto.Type,
                Mix = dto.Mix,
                TimeMs = dto.TimeMs,
                Feedback = dto.Feedback,
                RateHz = dto.RateHz,
                DepthMs = dto.DepthMs,
                CutoffHz = dto.CutoffHz,
                Q = dto.Q,
                Drive = dto.Drive,
                RoomSize = dto.RoomSize,
                Damp = dto.Damp,
                ThresholdDb = dto.ThresholdDb,
                Ratio = dto.Ratio,
                AttackMs = dto.AttackMs,
                ReleaseMs = dto.ReleaseMs,
                MakeupDb = dto.MakeupDb,
            };
            slot.Normalize();
            return slot;
        }

        private static AudioMixerDataDTO BuildDto(AudioMixer mixer)
        {
            return new AudioMixerDataDTO
            {
                Version = FormatVersion,
                Buses = mixer.Buses.Select(bus => new AudioBusDTO
                {
                    Name = bus.Name,
                    Gain = bus.Gain,
                    Mute = bus.Mute,
                    Solo = bus.Solo,
                    Effects = bus.Effects.Select(slot =>
                    {
                        // Save the model's full parameter state (all fields) so
                        // a type change or tool edit on load never silently
                        // falls back to defaults for un-exported values.
                        var slotDto = new AudioEffectSlotDTO
                        {
                            Type = slot.Type,
                            Mix = slot.Mix,
                            TimeMs = slot.TimeMs,
                            Feedback = slot.Feedback,
                            RateHz = slot.RateHz,
                            DepthMs = slot.DepthMs,
                            CutoffHz = slot.CutoffHz,
                            Q = slot.Q,
                            Drive = slot.Drive,
                            RoomSize = slot.RoomSize,
                            Damp = slot.Damp,
                            ThresholdDb = slot.ThresholdDb,
                            Ratio = slot.Ratio,
                            AttackMs = slot.AttackMs,
                            ReleaseMs = slot.ReleaseMs,
                            MakeupDb = slot.MakeupDb,
                        };
                        return slotDto;
                    }).ToList(),
                    Sends = bus.Sends.Select(send => new AudioBusSendDTO
                    {
                        Target = send.Target,
                        Level = send.Level,
                    }).ToList(),
                    SidechainSource = bus.SidechainSource,
                    SidechainThresholdDb = bus.SidechainThresholdDb,
                    SidechainRatio = bus.SidechainRatio,
                    SidechainAttackMs = bus.SidechainAttackMs,
                    SidechainReleaseMs = bus.SidechainReleaseMs,
                }).ToList(),
            };
        }
    }
}
