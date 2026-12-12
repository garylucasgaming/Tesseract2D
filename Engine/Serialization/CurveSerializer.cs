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
    /// One <c>.curve</c> asset: a single evaluable f(time) curve. Engine-owned
    /// and project-shared; the curve editor tool writes these, and anything
    /// with a <c>[Curve]</code>-widget field consumes the key by asset path.
    /// </summary>
    public sealed class CurveDataDto
    {
        public int Version { get; set; } = CurveSerializer.FormatVersion;

        public string Name { get; set; } = string.Empty;

        /// <summary>Mode used for keys saved without an explicit override.</summary>
        public string DefaultMode { get; set; } = nameof(CurveInterpolationMode.Smooth);

        public List<CurveKeyframeDto> Keyframes { get; set; } = new();
    }

    public sealed class CurveKeyframeDto
    {
        public float Time { get; set; }

        public float Value { get; set; }

        /// <summary>
        /// Segment mode out of this key: Linear, MonotoneCubic, Smooth, or
        /// Default (meaning: the curve's DefaultMode). Empty reads as Default.
        /// </summary>
        public string Interpolation { get; set; } = "Default";
    }

    public static class CurveSerializer
    {
        /// <summary>Pinned Curve schema version; DTO defaults reference this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;


        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void Save(Curve curve, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(curve);

            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A curve file path is required.", nameof(absoluteFilePath));

            // Keys are written time-ascending without reordering the caller's list.
            var sortedKeys = new List<CurveKeyframe>(curve.Keyframes);
            sortedKeys.Sort(static (a, b) => a.Time.CompareTo(b.Time));

            var dto = new CurveDataDto
            {
                Name = curve.Name,
                DefaultMode = curve.DefaultMode.ToString(),
            };

            foreach (var key in sortedKeys)
            {
                dto.Keyframes.Add(new CurveKeyframeDto
                {
                    Time = key.Time,
                    Value = key.Value,
                    Interpolation = key.Interpolation.ToString(),
                });
            }

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, dto);
            }

            Log.Info($"[CurveSerializer] Saved curve '{dto.Name}' to {absoluteFilePath}");
        }

        public static Curve Load(string absoluteFilePath)
        {
            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("A curve file path is required.", nameof(absoluteFilePath));

            if (!File.Exists(absoluteFilePath))
                throw new FileNotFoundException($"Curve file not found: {absoluteFilePath}", absoluteFilePath);

            CurveDataDto? dto;
            using (var reader = File.OpenText(absoluteFilePath))
            {
                dto = Deserializer.Deserialize<CurveDataDto>(reader);
            }

            if (dto is null)
                throw new InvalidOperationException($"[CurveSerializer] '{absoluteFilePath}' did not contain a curve.");

            SerializationVersion.Validate(dto.Version, "Curve", absoluteFilePath);

            var defaultMode = ParseMode(dto.DefaultMode, CurveInterpolationMode.Smooth, absoluteFilePath);

            var curve = new Curve
            {
                Name = dto.Name,
                DefaultMode = defaultMode,
            };

            foreach (var key in dto.Keyframes ?? new List<CurveKeyframeDto>())
            {
                curve.Keyframes.Add(new CurveKeyframe
                {
                    Time = key.Time,
                    Value = key.Value,
                    Interpolation = ParseMode(key.Interpolation, defaultMode, absoluteFilePath),
                });
            }

            curve.Normalize();
            return curve;
        }

        private static CurveInterpolationMode ParseMode(string text, CurveInterpolationMode fallback, string filePath)
        {
            if (string.IsNullOrWhiteSpace(text) ||
                text.Equals("Default", StringComparison.OrdinalIgnoreCase))
            {
                return fallback;
            }

            if (Enum.TryParse<CurveInterpolationMode>(text, ignoreCase: true, out var mode))
                return mode;

            Log.Warning($"[CurveSerializer] '{filePath}' uses unknown interpolation mode '{text}'; falling back to {fallback}.");
            return fallback;
        }
    }
}
