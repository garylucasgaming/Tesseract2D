using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// One <c>.timeline</c> asset: named event chains with waits. Engine-owned
    /// and project-shared; the timeline editor tool writes these, and
    /// TimelineComponents play them by asset key.
    /// </summary>
    public sealed class TimelineDataDto
    {
        public int Version { get; set; } = TimelineSerializer.FormatVersion;

        public string Name { get; set; } = string.Empty;

        public List<TimelineChainDto> Chains { get; set; } = new();
    }

    public sealed class TimelineChainDto
    {
        public string Name { get; set; } = string.Empty;

        public List<TimelineActionDto> Actions { get; set; } = new();
    }

    public sealed class TimelineActionDto
    {
        /// <summary>"wait" or "event"; any other token is preserved verbatim as an unimplemented action.</summary>
        public string Type { get; set; } = string.Empty;

        /// <summary>Wait duration in seconds; Event actions ignore it.</summary>
        public float Seconds { get; set; }

        /// <summary>Id of the targeted scene GameObject; Event actions only.</summary>
        public string TargetGameObjectId { get; set; } = Guid.Empty.ToString();

        public string TargetComponentTypeName { get; set; } = string.Empty;

        public string MethodName { get; set; } = string.Empty;
    }

    public static class TimelineSerializer
    {
        /// <summary>Pinned Timeline schema version; DTO defaults reference this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;


        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void Save(Timeline timeline, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(timeline);

            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A timeline file path is required.", nameof(absoluteFilePath));

            var dto = new TimelineDataDto
            {
                Name = timeline.Name,
            };

            foreach (var chain in timeline.Chains)
            {
                var chainDto = new TimelineChainDto
                {
                    Name = chain.Name,
                };

                foreach (var action in chain.Actions)
                {
                    chainDto.Actions.Add(new TimelineActionDto
                    {
                        Type = action.Kind == TimelineActionKind.Unknown
                            ? (string.IsNullOrEmpty(action.RawType) ? "unknown" : action.RawType)
                            : action.Kind.ToString().ToLowerInvariant(),
                        Seconds = action.Seconds,
                        TargetGameObjectId = action.TargetGameObjectId.ToString(),
                        TargetComponentTypeName = action.TargetComponentTypeName ?? string.Empty,
                        MethodName = action.MethodName ?? string.Empty,
                    });
                }

                dto.Chains.Add(chainDto);
            }

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, dto);
            }

            Log.Info($"[TimelineSerializer] Saved timeline '{dto.Name}' to {absoluteFilePath}");
        }

        public static Timeline Load(string absoluteFilePath)
        {
            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A timeline file path is required.", nameof(absoluteFilePath));

            if (!File.Exists(absoluteFilePath))
                throw new FileNotFoundException($"Timeline file not found: {absoluteFilePath}", absoluteFilePath);

            TimelineDataDto? dto;
            using (var reader = File.OpenText(absoluteFilePath))
            {
                dto = Deserializer.Deserialize<TimelineDataDto>(reader);
            }

            if (dto is null)
                throw new InvalidOperationException($"[TimelineSerializer] '{absoluteFilePath}' did not contain a timeline.");

            SerializationVersion.Validate(dto.Version, "Timeline", absoluteFilePath);

            var timeline = new Timeline
            {
                Name = dto.Name,
            };

            foreach (var chainDto in dto.Chains ?? new List<TimelineChainDto>())
            {
                var chain = new TimelineChain
                {
                    Name = chainDto.Name ?? string.Empty,
                };

                foreach (var actionDto in chainDto.Actions ?? new List<TimelineActionDto>())
                {
                    chain.Actions.Add(ParseAction(actionDto, absoluteFilePath));
                }

                timeline.Chains.Add(chain);
            }

            return timeline;
        }

        private static TimelineAction ParseAction(TimelineActionDto dto, string filePath)
        {
            ArgumentNullException.ThrowIfNull(dto);

            var type = dto.Type?.Trim();
            if (string.Equals(type, "wait", StringComparison.OrdinalIgnoreCase))
            {
                return new TimelineAction
                {
                    Kind = TimelineActionKind.Wait,
                    Seconds = Math.Max(0f, dto.Seconds),
                };
            }

            if (string.Equals(type, "event", StringComparison.OrdinalIgnoreCase))
            {
                Guid.TryParse(dto.TargetGameObjectId, out var targetId);
                return new TimelineAction
                {
                    Kind = TimelineActionKind.Event,
                    TargetGameObjectId = targetId,
                    TargetComponentTypeName = dto.TargetComponentTypeName ?? string.Empty,
                    MethodName = dto.MethodName ?? string.Empty,
                };
            }

            // Unknown type token (newer schema or hand-authored): keep it
            // verbatim as a raw passthrough so the file round-trips until the
            // type is implemented, instead of refusing the whole asset.
            var rawType = string.IsNullOrWhiteSpace(type) ? "unknown" : type;
            Log.Info($"[TimelineSerializer] '{filePath}' action type '{rawType}' is not implemented in this build; kept as raw passthrough.");
            Guid.TryParse(dto.TargetGameObjectId, out var rawTargetId);
            return new TimelineAction
            {
                Kind = TimelineActionKind.Unknown,
                RawType = rawType,
                Seconds = Math.Max(0f, dto.Seconds),
                TargetGameObjectId = rawTargetId,
                TargetComponentTypeName = dto.TargetComponentTypeName ?? string.Empty,
                MethodName = dto.MethodName ?? string.Empty,
            };
        }
    }
}
