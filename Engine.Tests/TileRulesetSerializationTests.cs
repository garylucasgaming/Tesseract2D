using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 4a ruleset asset serialization: the smart-tiling ruleset is a standalone
/// YAML file (referenced by maps via Map.TileRulesetPath), versioned and
/// legacy-safe like the other engine DTOs.
/// </summary>
public class TileRulesetSerializationTests
{
    private static TileRuleset BuildSampleRuleset()
    {
        var ruleset = new TileRuleset { RulesetName = "TerrainRules" };

        var grass = new TileRulesetFamily
        {
            Name = "Grass",
            CustomValue = 1,
            MatchMode = TileMatchMode.Dir4,
            TemplateX = 0,
            TemplateY = 0,
            TemplateColumns = 4,
            TemplateRows = 4,
        };
        grass.Overrides.Add(new TileRuleOverride(0, 55));
        grass.Overrides.Add(new TileRuleOverride(8, 99));
        ruleset.Families.Add(grass);

        var cliff = new TileRulesetFamily
        {
            Name = "Cliff",
            CustomValue = 2,
            MatchMode = TileMatchMode.Dir8,
            TemplateX = 2,
            TemplateY = 3,
            TemplateColumns = 6,
            TemplateRows = 8,
        };
        cliff.Overrides.Add(new TileRuleOverride(28, 120));
        // Phase 4b random variants: weighted rows round-trip too.
        cliff.Variants.Add(new TileVariant(40, 1));
        cliff.Variants.Add(new TileVariant(41, 3));
        ruleset.Families.Add(cliff);

        var water = new TileRulesetFamily
        {
            Name = "Water",
            CustomValue = 3,
            MatchMode = TileMatchMode.Dual,
            TemplateX = 0,
            TemplateY = 8,
            TemplateColumns = 4,
            TemplateRows = 4,
        };
        ruleset.Families.Add(water);

        // Phase 5 animated tiles: keyed by sheet tile index, top-level.
        ruleset.Animations.Add(new TileAnimation
        {
            SheetTileIndex = 17,
            Frames = new List<int> { 17, 18, 19, 18 },
            Fps = 6f,
            Loop = true,
        });
        ruleset.Animations.Add(new TileAnimation
        {
            SheetTileIndex = 42,
            Frames = new List<int> { 42, 43 },
            Fps = 2f,
            Loop = false,
        });

        return ruleset;
    }

    private static void AssertSameRuleset(TileRuleset expected, TileRuleset actual)
    {
        Assert.Equal(expected.RulesetName, actual.RulesetName);
        Assert.Equal(expected.Families.Count, actual.Families.Count);

        for (int i = 0; i < expected.Families.Count; i++)
        {
            var expectedFamily = expected.Families[i];
            var actualFamily = actual.Families[i];
            Assert.Equal(expectedFamily.Name, actualFamily.Name);
            Assert.Equal(expectedFamily.CustomValue, actualFamily.CustomValue);
            Assert.Equal(expectedFamily.MatchMode, actualFamily.MatchMode);
            Assert.Equal(expectedFamily.TemplateX, actualFamily.TemplateX);
            Assert.Equal(expectedFamily.TemplateY, actualFamily.TemplateY);
            Assert.Equal(expectedFamily.TemplateColumns, actualFamily.TemplateColumns);
            Assert.Equal(expectedFamily.TemplateRows, actualFamily.TemplateRows);
            Assert.Equal(expectedFamily.Overrides.Count, actualFamily.Overrides.Count);

            for (int j = 0; j < expectedFamily.Overrides.Count; j++)
            {
                Assert.Equal(expectedFamily.Overrides[j], actualFamily.Overrides[j]);
            }

            Assert.Equal(expectedFamily.Variants.Count, actualFamily.Variants.Count);
            for (int j = 0; j < expectedFamily.Variants.Count; j++)
            {
                Assert.Equal(expectedFamily.Variants[j], actualFamily.Variants[j]);
            }
        }

        // Phase 5: animations round-trip key + frames + fps + loop.
        Assert.Equal(expected.Animations.Count, actual.Animations.Count);
        for (int i = 0; i < expected.Animations.Count; i++)
        {
            var expectedAnimation = expected.Animations[i];
            var actualAnimation = actual.Animations[i];
            Assert.Equal(expectedAnimation.SheetTileIndex, actualAnimation.SheetTileIndex);
            Assert.Equal(expectedAnimation.Frames, actualAnimation.Frames);
            Assert.Equal(expectedAnimation.Fps, actualAnimation.Fps);
            Assert.Equal(expectedAnimation.Loop, actualAnimation.Loop);
        }
    }

    private static string TempPath(string label)
        => Path.Combine(Path.GetTempPath(), $"t2d-ruleset-{label}-{Guid.NewGuid():N}.tilerules.yaml");

    [Fact]
    public void RulesetRoundTripsThroughYaml()
    {
        var ruleset = BuildSampleRuleset();
        var path = TempPath("roundtrip");
        try
        {
            TileRulesetSerializer.Save(ruleset, path);
            var loaded = TileRulesetSerializer.Load(path);

            Assert.NotNull(loaded);
            AssertSameRuleset(ruleset, loaded);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void LoadedRulesetStillResolvesThroughResolver()
    {
        var ruleset = BuildSampleRuleset();
        var path = TempPath("resolve");
        try
        {
            TileRulesetSerializer.Save(ruleset, path);
            var loaded = TileRulesetSerializer.Load(path);

            // Grass override for {N} must survive the file round trip.
            var grass = loaded.FindFamily(1);
            Assert.NotNull(grass);
            Assert.True(TileRulesetResolver.TryResolveSheetTileIndex(
                grass, new TileNeighbors(North: true), 8, out var tileIndex));
            Assert.Equal(99, tileIndex);

            // Water dual family: TL+BL+BR → slot 11 → row 2 (11/4), col 3 → (8+2)*8+3 = 83.
            var water = loaded.FindFamily(3);
            Assert.NotNull(water);
            Assert.True(TileRulesetResolver.TryResolveSheetTileIndex(
                water, TileNeighbors.FromDualCorners(true, false, true, true), 8, out var waterTile));
            Assert.Equal(83, waterTile);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void LegacyMinimalYamlLoadsWithSafeDefaults()
    {
        // Pre-4a shape: no Version, no MatchMode, no template fields, no overrides.
        var yaml = """
            RulesetName: OldRules
            Families:
            - Name: Legacy
              CustomValue: 7
            """;
        var path = TempPath("legacy");
        File.WriteAllText(path, yaml);

        try
        {
            var loaded = TileRulesetSerializer.Load(path);

            Assert.NotNull(loaded);
            Assert.Equal("OldRules", loaded.RulesetName);
            var family = Assert.Single(loaded.Families);
            Assert.Equal("Legacy", family.Name);
            Assert.Equal(7, family.CustomValue);
            Assert.Equal(TileMatchMode.Dir4, family.MatchMode);
            Assert.Equal(0, family.TemplateX);
            Assert.Equal(0, family.TemplateY);
            Assert.Equal(4, family.TemplateColumns);
            Assert.Equal(4, family.TemplateRows);
            Assert.Empty(family.Overrides);
            // Phase 5: a pre-animation file has no Animations field — load must
            // produce an empty list, not a failure.
            Assert.Empty(loaded.Animations);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void AnimationsRoundTripAndMalformedRowsAreSkipped()
    {
        var yaml = """
            Version: 1
            RulesetName: Animated
            Animations:
            - SheetTileIndex: 17
              Frames: [17, 18, 19]
              Fps: 6
              Loop: true
            - Frames: []
            - SheetTileIndex: -3
              Frames: [1, 2]
            - SheetTileIndex: 17
              Frames: [99]
              Fps: 1
            """;
        var path = TempPath("animations");
        File.WriteAllText(path, yaml);

        try
        {
            var loaded = TileRulesetSerializer.Load(path);

            Assert.NotNull(loaded);
            var animation = Assert.Single(loaded.Animations);
            Assert.Equal(17, animation.SheetTileIndex);
            Assert.Equal(new[] { 17, 18, 19 }, animation.Frames);
            Assert.Equal(6f, animation.Fps);
            Assert.True(animation.Loop);
            Assert.Same(animation, loaded.FindAnimation(17));
            Assert.Null(loaded.FindAnimation(42));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void UnknownFieldsAndMissingOverridesLoadCleanly()
    {
        var yaml = """
            Version: 1
            RulesetName: Forward
            SomeFutureField: 42
            Families:
            - Name: Future
              CustomValue: 4
              MatchMode: Dir8
              TemplateX: 0
              TemplateY: 0
              TemplateColumns: 6
              TemplateRows: 8
              FutureFamilyField: true
            """;
        var path = TempPath("forward");
        File.WriteAllText(path, yaml);

        try
        {
            var loaded = TileRulesetSerializer.Load(path);

            Assert.NotNull(loaded);
            var family = Assert.Single(loaded.Families);
            Assert.Equal(TileMatchMode.Dir8, family.MatchMode);
            Assert.Empty(family.Overrides);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void FutureVersionThrows()
    {
        var yaml = """
            Version: 999
            RulesetName: FromTheFuture
            """;
        var path = TempPath("version");
        File.WriteAllText(path, yaml);

        try
        {
            Assert.Throws<SerializationVersionException>(() => TileRulesetSerializer.Load(path));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void MissingFileReturnsNull()
    {
        Assert.Null(TileRulesetSerializer.Load(
            Path.Combine(Path.GetTempPath(), $"t2d-missing-{Guid.NewGuid():N}.tilerules.yaml")));
    }

    // --- map-side reference ----------------------------------------------------

    private static Map BuildMap()
    {
        var map = new Map(4, 3)
        {
            MapName = "RulesetMap",
            TileSize = 32,
            TileSetPath = "Assets/Textures/tilesettest2.png",
            TileRulesetPath = "Temp/TerrainRules.tilerules.yaml",
        };
        map.TileProperties[5] = 1;
        map.SetGridValue(0, 0, 1);
        map.SetGridValue(1, 0, 1);
        return map;
    }

    [Fact]
    public void MapRoundTripPreservesRulesetReference()
    {
        var map = BuildMap();
        var path = Path.Combine(Path.GetTempPath(), $"t2d-ruleset-map-{Guid.NewGuid():N}.yaml");
        try
        {
            TileMapSerializer.SaveMap(map, path);
            var loaded = TileMapSerializer.LoadMap(path);

            Assert.NotNull(loaded);
            Assert.Equal("Temp/TerrainRules.tilerules.yaml", loaded.TileRulesetPath);
            Assert.Equal(1, loaded.TileProperties[5]);
            Assert.Equal(1, loaded.GetGridValue(0, 0));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void LegacyMapWithoutRulesetFieldLoadsEmpty()
    {
        // Pre-4a map YAML: no TileRulesetPath member at all.
        var yaml = """
            Version: 1
            MapName: LegacyMap
            Width: 2
            Height: 2
            TileSize: 32
            LayerOrder: 0
            TilesetPath: Assets/Textures/tilesettest2.png
            IsEnabled: true
            TileDatabaseName: ""
            GridFlattened: [0, 0, 0, 0]
            TileProperties:
              5: 1
            TileIndexDataDictionary: {}
            """;
        var path = Path.Combine(Path.GetTempPath(), $"t2d-ruleset-legacy-map-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(path, yaml);

        try
        {
            var loaded = TileMapSerializer.LoadMap(path);

            Assert.NotNull(loaded);
            Assert.Equal(string.Empty, loaded.TileRulesetPath);
            Assert.Equal(1, loaded.TileProperties[5]);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
