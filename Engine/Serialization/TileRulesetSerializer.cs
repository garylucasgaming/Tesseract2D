using Engine.Core.Gameplay;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// One family in the serialized ruleset asset. Families are keyed by
    /// CustomValue — the TileProperties custom int that identifies the family's
    /// cells on a map grid.
    /// </summary>
    public class TileRulesetFamilyDto
    {
        public string Name { get; set; } = string.Empty;
        public int CustomValue { get; set; }

        // Default Dir4 keeps legacy-safe loading for YAML that omits the field.
        public TileMatchMode MatchMode { get; set; } = TileMatchMode.Dir4;

        // Template region on the tilesheet in SHEET TILE coordinates (X/Y =
        // top-left slot, Columns/Rows = region extent in slots). Defaults match
        // the 16-slot dir4/dual blob layout.
        public int TemplateX { get; set; }
        public int TemplateY { get; set; }
        public int TemplateColumns { get; set; } = 4;
        public int TemplateRows { get; set; } = 4;

        public List<TileRuleOverrideDto> Overrides { get; set; } = new List<TileRuleOverrideDto>();

        /// <summary>Phase 4b: weighted random variants of the resolved tile; absent in legacy files = none.</summary>
        public List<TileVariantDto> Variants { get; set; } = new List<TileVariantDto>();
    }

    /// <summary>One weighted random variant: plain sheet tile index plus a relative weight (default 1).</summary>
    public class TileVariantDto
    {
        public int SheetTileIndex { get; set; }

        // Default 1 keeps legacy-style authoring equal-weight; non-positive
        // values are treated as 1 on load.
        public int Weight { get; set; } = 1;
    }

    /// <summary>Manual override entry: exact canonical neighbor mask → sheet tile index.</summary>
    public class TileRuleOverrideDto
    {
        public int NeighborMask { get; set; }
        public int SheetTileIndex { get; set; }
    }

    /// <summary>
    /// Phase 5: one tile animation keyed by sheet tile index. Frames are sheet
    /// tile indices played in order. Legacy files without the Animations list
    /// load with an empty list (safe defaults below).
    /// </summary>
    public class TileAnimationDto
    {
        public int SheetTileIndex { get; set; }

        public List<int> Frames { get; set; } = new List<int>();

        // Default matches TileAnimation's 8 fps; absent in legacy files.
        public float Fps { get; set; } = 8f;

        public bool Loop { get; set; } = true;
    }

    public class TileRulesetDto
    {
        public int Version { get; set; } = TileRulesetSerializer.FormatVersion;

        public string RulesetName { get; set; } = string.Empty;
        public List<TileRulesetFamilyDto> Families { get; set; } = new List<TileRulesetFamilyDto>();

        /// <summary>Phase 5: tile animations keyed by sheet tile index; absent in legacy files = none.</summary>
        public List<TileAnimationDto> Animations { get; set; } = new List<TileAnimationDto>();
    }

    /// <summary>
    /// Serializes the smart-tiling ruleset asset (a standalone YAML file
    /// referenced by maps through <c>Map.TileRulesetPath</c>). Rules deliberately
    /// live in their own asset — not in map YAML and not in the tile database.
    /// Missing Version deserializes to Current, so legacy files load without a
    /// migration; unknown fields are ignored.
    /// </summary>
    public static class TileRulesetSerializer
    {
        /// <summary>Pinned TileRuleset schema version; DTO defaults reference this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;


        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreFields()
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void Save(TileRuleset ruleset, string targetPath)
        {
            if (ruleset == null)
                return;

            try
            {
                var dto = ToDto(ruleset);

                string dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                using (var writer = File.CreateText(targetPath))
                {
                    Serializer.Serialize(writer, dto);
                }

                Log.Info($"[TileRulesetSerializer] Ruleset saved successfully to {targetPath}");
            }
            catch (Exception ex)
            {
                Log.Error($"[TileRulesetSerializer] Failed to save ruleset to {targetPath}: {ex.Message}");
            }
        }

        public static TileRuleset? Load(string absoluteFilePath)
        {
            if (!File.Exists(absoluteFilePath))
            {
                Log.Error($"[TileRulesetSerializer] Ruleset file not found at: {absoluteFilePath}");
                return null;
            }

            try
            {
                TileRulesetDto? dto;
                using (var reader = File.OpenText(absoluteFilePath))
                {
                    dto = Deserializer.Deserialize<TileRulesetDto>(reader);
                }

                if (dto == null)
                    return null;

                SerializationVersion.Validate(dto.Version, "TileRuleset", absoluteFilePath);

                var ruleset = new TileRuleset
                {
                    RulesetName = dto.RulesetName ?? string.Empty,
                };

                if (dto.Families != null)
                {
                    foreach (var familyDto in dto.Families)
                    {
                        if (familyDto == null)
                            continue;

                        var family = new TileRulesetFamily
                        {
                            Name = familyDto.Name ?? string.Empty,
                            CustomValue = familyDto.CustomValue,
                            MatchMode = familyDto.MatchMode,
                            TemplateX = familyDto.TemplateX,
                            TemplateY = familyDto.TemplateY,
                            TemplateColumns = familyDto.TemplateColumns,
                            TemplateRows = familyDto.TemplateRows,
                        };

                        if (familyDto.Overrides != null)
                        {
                            foreach (var overrideDto in familyDto.Overrides)
                            {
                                if (overrideDto == null)
                                    continue;
                                family.Overrides.Add(new TileRuleOverride(overrideDto.NeighborMask, overrideDto.SheetTileIndex));
                            }
                        }

                        if (familyDto.Variants != null)
                        {
                            foreach (var variantDto in familyDto.Variants)
                            {
                                if (variantDto == null)
                                    continue;
                                family.Variants.Add(new TileVariant(
                                    variantDto.SheetTileIndex,
                                    variantDto.Weight > 0 ? variantDto.Weight : 1));
                            }
                        }

                        ruleset.Families.Add(family);
                    }
                }

                // Phase 5: tile animations keyed by sheet tile index. Skip
                // malformed rows (no frames); the FIRST entry per sheet tile
                // index wins, later duplicates are dropped so lookup and the
                // saved file agree. Fps <= 0 is allowed (frozen animation).
                if (dto.Animations != null)
                {
                    foreach (var animationDto in dto.Animations)
                    {
                        if (animationDto == null || animationDto.Frames == null || animationDto.Frames.Count == 0)
                            continue;

                        if (animationDto.SheetTileIndex < 0)
                            continue;

                        if (ruleset.FindAnimation(animationDto.SheetTileIndex) is not null)
                            continue;

                        ruleset.Animations.Add(new TileAnimation
                        {
                            SheetTileIndex = animationDto.SheetTileIndex,
                            Frames = animationDto.Frames.Where(frame => frame >= 0).ToList(),
                            Fps = animationDto.Fps,
                            Loop = animationDto.Loop,
                        });
                    }
                }

                Log.Info($"[TileRulesetSerializer] Loaded ruleset '{ruleset.RulesetName}' from {absoluteFilePath}");
                return ruleset;
            }
            catch (SerializationVersionException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error($"[TileRulesetSerializer] Failed to load ruleset from {absoluteFilePath}: {ex}");
                return null;
            }
        }

        private static TileRulesetDto ToDto(TileRuleset ruleset)
        {
            var dto = new TileRulesetDto
            {
                RulesetName = ruleset.RulesetName ?? string.Empty,
            };

            foreach (var family in ruleset.Families)
            {
                if (family == null)
                    continue;

                var familyDto = new TileRulesetFamilyDto
                {
                    Name = family.Name ?? string.Empty,
                    CustomValue = family.CustomValue,
                    MatchMode = family.MatchMode,
                    TemplateX = family.TemplateX,
                    TemplateY = family.TemplateY,
                    TemplateColumns = family.TemplateColumns,
                    TemplateRows = family.TemplateRows,
                };

                if (family.Overrides != null)
                {
                    foreach (var entry in family.Overrides)
                    {
                        familyDto.Overrides.Add(new TileRuleOverrideDto
                        {
                            NeighborMask = entry.NeighborMask,
                            SheetTileIndex = entry.SheetTileIndex,
                        });
                    }
                }

                if (family.Variants != null)
                {
                    foreach (var variant in family.Variants)
                    {
                        familyDto.Variants.Add(new TileVariantDto
                        {
                            SheetTileIndex = variant.SheetTileIndex,
                            Weight = variant.Weight > 0 ? variant.Weight : 1,
                        });
                    }
                }

                dto.Families.Add(familyDto);
            }

        // Phase 5: tile animations round-trip as authored; the renderer-side
        // lookup tolerates duplicates, but save writes only the surviving
        // (first-wins) rows so files stay canonical.
            if (ruleset.Animations != null)
            {
                var seen = new HashSet<int>();
                foreach (var animation in ruleset.Animations)
                {
                    if (animation == null || animation.Frames == null || animation.Frames.Count == 0)
                        continue;

                    if (animation.SheetTileIndex < 0)
                        continue;

                    if (!seen.Add(animation.SheetTileIndex))
                        continue;

                    dto.Animations.Add(new TileAnimationDto
                    {
                        SheetTileIndex = animation.SheetTileIndex,
                        Frames = animation.Frames.Where(frame => frame >= 0).ToList(),
                        Fps = animation.Fps,
                        Loop = animation.Loop,
                    });
                }
            }

            return dto;
        }
    }
}
