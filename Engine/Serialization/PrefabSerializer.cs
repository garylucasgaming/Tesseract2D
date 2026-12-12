using Engine.Core.Utilities;
using System;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// One serialized GameObject subtree: the root plus its descendants, stored as
    /// a versioned <c>.prefab</c> YAML asset. Entity payloads reuse the scene's
    /// <see cref="EntityDataDto"/> machinery so a prefab is a scene fragment, not
    /// a second format.
    /// </summary>
    public sealed class PrefabDataDto
    {
        public int Version { get; set; } = PrefabSerializer.FormatVersion;

        /// <summary>Stable GUID that identifies this prefab asset across exports.</summary>
        public string PrefabId { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        /// <summary>Entity Id of the subtree root; its ParentId is blanked on export.</summary>
        public string RootId { get; set; } = string.Empty;

        public List<EntityDataDto> Entities { get; set; } = new();
    }

    /// <summary>
    /// Reads and writes <c>.prefab</c> files under the project's Prefabs assets
    /// folder. Missing members keep DTO defaults; stale versions warn and future
    /// versions throw, matching the other serializers.
    /// </summary>
    public static class PrefabSerializer
    {
        /// <summary>Pinned Prefab schema version; DTO defaults reference this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;


        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void Save(PrefabDataDto dto, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(dto);

            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A prefab file path is required.", nameof(absoluteFilePath));

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, dto);
            }

            Log.Info($"[PrefabSerializer] Saved prefab '{dto.Name}' to {absoluteFilePath}");
        }

        public static PrefabDataDto Load(string absoluteFilePath)
        {
            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A prefab file path is required.", nameof(absoluteFilePath));

            if (!File.Exists(absoluteFilePath))
                throw new FileNotFoundException($"Prefab file not found: {absoluteFilePath}", absoluteFilePath);

            PrefabDataDto? dto;
            using (var reader = File.OpenText(absoluteFilePath))
            {
                dto = Deserializer.Deserialize<PrefabDataDto>(reader);
            }

            if (dto is null)
                throw new InvalidOperationException($"[PrefabSerializer] '{absoluteFilePath}' did not contain a prefab.");

            SerializationVersion.Validate(dto.Version, "Prefab", absoluteFilePath);
            return dto;
        }
    }
}
