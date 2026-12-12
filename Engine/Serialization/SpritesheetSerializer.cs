using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// One <c>.sprsheet</c> asset: a texture cut into a uniform cell grid for
    /// slicing and animation. Engine-owned and project-shared; the sprite slicer
    /// tool writes these, and sprites/animations consume the slices by index.
    /// </summary>
    public sealed class SpritesheetDataDto
    {
        public int Version { get; set; } = SpritesheetSerializer.FormatVersion;

        public string Name { get; set; } = string.Empty;

        /// <summary>Content asset key of the sheet texture (resolved via AssetType.Texture).</summary>
        public string TexturePath { get; set; } = string.Empty;

        public int CellWidth { get; set; }
        public int CellHeight { get; set; }

        /// <summary>Pixels between cells.</summary>
        public int Spacing { get; set; }

        /// <summary>Pixels of border around the grid.</summary>
        public int Margin { get; set; }

        public List<SpritesheetSliceDto> Slices { get; set; } = new();
    }

    public sealed class SpritesheetSliceDto
    {
        public string Name { get; set; } = string.Empty;
        public int Index { get; set; }
    }

    public static class SpritesheetSerializer
    {
        /// <summary>Pinned Spritesheet schema version; DTO defaults reference this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;


        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void Save(Spritesheet sheet, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(sheet);

            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A spritesheet file path is required.", nameof(absoluteFilePath));

            var dto = new SpritesheetDataDto
            {
                Name = sheet.Name,
                TexturePath = sheet.TexturePath,
                CellWidth = sheet.CellWidth,
                CellHeight = sheet.CellHeight,
                Spacing = sheet.Spacing,
                Margin = sheet.Margin,
            };

            foreach (var slice in sheet.Slices)
            {
                dto.Slices.Add(new SpritesheetSliceDto { Name = slice.Name, Index = slice.Index });
            }

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, dto);
            }

            Log.Info($"[SpritesheetSerializer] Saved spritesheet '{dto.Name}' to {absoluteFilePath}");
        }

        public static Spritesheet Load(string absoluteFilePath)
        {
            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A spritesheet file path is required.", nameof(absoluteFilePath));

            if (!File.Exists(absoluteFilePath))
                throw new FileNotFoundException($"Spritesheet file not found: {absoluteFilePath}", absoluteFilePath);

            SpritesheetDataDto? dto;
            using (var reader = File.OpenText(absoluteFilePath))
            {
                dto = Deserializer.Deserialize<SpritesheetDataDto>(reader);
            }

            if (dto is null)
                throw new InvalidOperationException($"[SpritesheetSerializer] '{absoluteFilePath}' did not contain a spritesheet.");

            SerializationVersion.Validate(dto.Version, "Spritesheet", absoluteFilePath);

            var sheet = new Spritesheet
            {
                Name = dto.Name,
                TexturePath = dto.TexturePath,
                CellWidth = dto.CellWidth,
                CellHeight = dto.CellHeight,
                Spacing = dto.Spacing,
                Margin = dto.Margin,
            };

            foreach (var slice in dto.Slices ?? new List<SpritesheetSliceDto>())
            {
                sheet.Slices.Add(new SpritesheetSlice { Name = slice.Name, Index = slice.Index });
            }

            return sheet;
        }
    }
}
