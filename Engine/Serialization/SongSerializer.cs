using Engine.Core.Runtime;
using Engine.Core.Runtime.Audio;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    public sealed class SongAdsrDTO
    {
        public float AttackSec { get; set; } = 0.01f;
        public float DecaySec { get; set; } = 0.05f;
        public float SustainLevel { get; set; } = 0.7f;
        public float ReleaseSec { get; set; } = 0.1f;
    }

    public sealed class SongVibratoDTO
    {
        public float RateHz { get; set; }
        public float DepthSemitones { get; set; }
    }

    public sealed class SongArpeggioDTO
    {
        /// <summary>Comma-separated semitone offsets, e.g. "0,4,7" (empty = off).</summary>
        public string Intervals { get; set; } = string.Empty;
        public float RateHz { get; set; } = 16f;
    }

    public sealed class SongChannelDTO
    {
        public string Name { get; set; } = "Channel";
        public string Waveform { get; set; } = "Square";
        public float Duty { get; set; } = 0.5f;
        public SongAdsrDTO Adsr { get; set; } = new();
        public SongVibratoDTO Vibrato { get; set; } = new();
        public SongArpeggioDTO Arpeggio { get; set; } = new();
        public float Volume { get; set; } = 1f;
        public float Pan { get; set; }
        public string Bus { get; set; } = string.Empty;

        // Reuses the mixer/component effect-slot record (Phase 3b) so channel
        // slots serialize exactly like bus slots.
        public List<AudioEffectSlotDTO> Effects { get; set; } = new();
    }

    public sealed class SongPatternDTO
    {
        public string Name { get; set; } = "Pattern";
        public int LengthSteps { get; set; } = 16;

        /// <summary>One tracker-style step string per channel (index = channel index).</summary>
        public List<string> Steps { get; set; } = new();
    }

    public sealed class SongDataDTO
    {
        public int Version { get; set; } = SongSerializer.FormatVersion;
        public float TempoBpm { get; set; } = 120f;
        public int StepsPerBeat { get; set; } = 4;
        public List<SongChannelDTO> Channels { get; set; } = new();
        public List<SongPatternDTO> Patterns { get; set; } = new();
    }

    /// <summary>
    /// Reader/writer for the <c>.song</c> chiptune asset (Phase 4a), mirroring
    /// the .mixer asset pattern: NullNamingConvention, lenient loads with
    /// <c>IgnoreUnmatchedProperties</c>, <see cref="SerializationVersion.Validate"/>
    /// on the load path, and Normalize clamps everywhere. Songs are ordinary
    /// Audio assets (registered in the manifest's AssetRegistry like every
    /// other asset; there is no dedicated project-level song reference — a
    /// game/editor loads the .song file it wants to play).
    /// <para>Unknown effect-slot types and unknown waveform names are warned
    /// about and fall back (slot skipped / Square) — a bad channel must never
    /// break the whole song load.</para>
    /// </summary>
    public static class SongSerializer
    {
        /// <summary>Pinned Song schema version; the DTO default references this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;

        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void Save(SongAsset song, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(song);

            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A song file path is required.", nameof(absoluteFilePath));

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            using (var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, BuildDto(song));
            }
        }

        /// <summary>Serializes a song to a YAML string (in-memory round-trips and tests).</summary>
        public static string SaveToString(SongAsset song)
        {
            ArgumentNullException.ThrowIfNull(song);

            using (var writer = new StringWriter())
            {
                Serializer.Serialize(writer, BuildDto(song));
                return writer.ToString();
            }
        }

        /// <summary>
        /// Lenient load: a missing or unreadable file returns null instead of
        /// throwing, so a stale asset reference can never break playback.
        /// </summary>
        public static SongAsset? Load(string absoluteFilePath)
        {
            if (string.IsNullOrWhiteSpace(absoluteFilePath) || !File.Exists(absoluteFilePath))
                return null;

            try
            {
                return LoadFromString(File.ReadAllText(absoluteFilePath), absoluteFilePath);
            }
            catch (Exception exception) when (exception is not SerializationVersionException)
            {
                Log.Warning(
                    $"[Serialization] Song '{absoluteFilePath}' failed to load ({exception.Message}).",
                    source: "SongSerializer",
                    category: "serialization");
                return null;
            }
        }

        /// <summary>
        /// Parses a song from YAML (tests, tool pre-save validation). A version
        /// above <see cref="SerializationVersion.Current"/> throws; missing
        /// lists deserialize to their DTO defaults (an empty song loads as a
        /// valid, if silent, asset).
        /// </summary>
        public static SongAsset LoadFromString(string yaml, string sourceName = "<in-memory>")
        {
            var dto = Deserializer.Deserialize<SongDataDTO>(yaml ?? string.Empty)
                ?? new SongDataDTO();

            SerializationVersion.Validate(dto.Version, "Song", sourceName);
            dto.Channels ??= new List<SongChannelDTO>();
            dto.Patterns ??= new List<SongPatternDTO>();

            var song = new SongAsset
            {
                TempoBpm = dto.TempoBpm,
                StepsPerBeat = dto.StepsPerBeat,
                Channels = dto.Channels.Select(c => ToChannelModel(c, sourceName)).ToList(),
                Patterns = dto.Patterns.Select(ToPatternModel).ToList(),
            };
            song.Normalize();
            return song;
        }

        private static SongChannel ToChannelModel(SongChannelDTO dto, string sourceName)
        {
            dto ??= new SongChannelDTO();
            var channel = new SongChannel
            {
                Name = dto.Name ?? "Channel",
                Waveform = dto.Waveform,
                Duty = dto.Duty,
                Adsr = new AdsrSettings
                {
                    AttackSec = dto.Adsr?.AttackSec ?? 0.01f,
                    DecaySec = dto.Adsr?.DecaySec ?? 0.05f,
                    SustainLevel = dto.Adsr?.SustainLevel ?? 0.7f,
                    ReleaseSec = dto.Adsr?.ReleaseSec ?? 0.1f,
                },
                Vibrato = new VibratoSettings
                {
                    RateHz = dto.Vibrato?.RateHz ?? 0f,
                    DepthSemitones = dto.Vibrato?.DepthSemitones ?? 0f,
                },
                Arpeggio = new ArpeggioSettings
                {
                    Intervals = dto.Arpeggio?.Intervals ?? string.Empty,
                    RateHz = dto.Arpeggio?.RateHz ?? 16f,
                },
                Volume = dto.Volume,
                Pan = dto.Pan,
                Bus = dto.Bus ?? string.Empty,
                Effects = new List<AudioEffectSlot>(),
            };

            var canonicalWaveform = SongChannel.CanonicalizeWaveform(channel.Waveform);
            if (canonicalWaveform.Length == 0)
            {
                Log.Warning(
                    $"[Serialization] Song '{sourceName}': unknown waveform '{channel.Waveform}' on channel '{channel.Name}'; using Square.",
                    source: "SongSerializer",
                    category: "serialization");
                channel.Waveform = "Square";
            }

            foreach (var slot in dto.Effects ?? new List<AudioEffectSlotDTO>())
            {
                if (slot is null)
                    continue;

                var slotModel = ToSlotModel(slot);
                if (!slotModel.IsKnownType)
                {
                    Log.Warning(
                        $"[Serialization] Song '{sourceName}': unknown effect type '{slot.Type}' on channel '{channel.Name}'; slot skipped.",
                        source: "SongSerializer",
                        category: "serialization");
                    continue;
                }

                channel.Effects.Add(slotModel);
            }

            return channel;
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

        private static SongPattern ToPatternModel(SongPatternDTO dto)
        {
            dto ??= new SongPatternDTO();
            var pattern = new SongPattern
            {
                Name = dto.Name ?? "Pattern",
                LengthSteps = dto.LengthSteps,
                Steps = dto.Steps ?? new List<string>(),
            };
            pattern.Normalize();
            return pattern;
        }

        private static SongDataDTO BuildDto(SongAsset song)
        {
            var normalized = song;
            normalized.Normalize();

            return new SongDataDTO
            {
                Version = FormatVersion,
                TempoBpm = normalized.TempoBpm,
                StepsPerBeat = normalized.StepsPerBeat,
                Channels = normalized.Channels.Select(channel => new SongChannelDTO
                {
                    Name = channel?.Name ?? "Channel",
                    Waveform = channel?.Waveform ?? "Square",
                    Duty = channel?.Duty ?? 0.5f,
                    Adsr = channel?.Adsr is null ? new SongAdsrDTO() : new SongAdsrDTO
                    {
                        AttackSec = channel.Adsr.AttackSec,
                        DecaySec = channel.Adsr.DecaySec,
                        SustainLevel = channel.Adsr.SustainLevel,
                        ReleaseSec = channel.Adsr.ReleaseSec,
                    },
                    Vibrato = channel?.Vibrato is null ? new SongVibratoDTO() : new SongVibratoDTO
                    {
                        RateHz = channel.Vibrato.RateHz,
                        DepthSemitones = channel.Vibrato.DepthSemitones,
                    },
                    Arpeggio = channel?.Arpeggio is null ? new SongArpeggioDTO() : new SongArpeggioDTO
                    {
                        Intervals = channel.Arpeggio.Intervals,
                        RateHz = channel.Arpeggio.RateHz,
                    },
                    Volume = channel?.Volume ?? 1f,
                    Pan = channel?.Pan ?? 0f,
                    Bus = channel?.Bus ?? string.Empty,
                    Effects = (channel?.Effects ?? new List<AudioEffectSlot>()).Select(slot => new AudioEffectSlotDTO
                    {
                        Type = slot?.Type ?? "Delay",
                        Mix = slot?.Mix ?? 1f,
                        TimeMs = slot?.TimeMs ?? 250f,
                        Feedback = slot?.Feedback ?? 0.35f,
                        RateHz = slot?.RateHz ?? 1f,
                        DepthMs = slot?.DepthMs ?? 3f,
                        CutoffHz = slot?.CutoffHz ?? 8000f,
                        Q = slot?.Q ?? 0.707f,
                        Drive = slot?.Drive ?? 2f,
                        RoomSize = slot?.RoomSize ?? 0.5f,
                        Damp = slot?.Damp ?? 0.5f,
                        ThresholdDb = slot?.ThresholdDb ?? -20f,
                        Ratio = slot?.Ratio ?? 4f,
                        AttackMs = slot?.AttackMs ?? 5f,
                        ReleaseMs = slot?.ReleaseMs ?? 150f,
                        MakeupDb = slot?.MakeupDb ?? 0f,
                    }).ToList(),
                }).ToList(),
                Patterns = normalized.Patterns.Select(pattern => new SongPatternDTO
                {
                    Name = pattern?.Name ?? "Pattern",
                    LengthSteps = pattern?.LengthSteps ?? 16,
                    Steps = pattern?.Steps ?? new List<string>(),
                }).ToList(),
            };
        }
    }
}
