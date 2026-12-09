using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 6b map-level collision gate serialization: saved maps round-trip the
/// switch, and legacy map YAML without the field loads as enabled (the decided
/// default — hasCollider data is finally consumed; maps that never used it have
/// no solid cells and behave exactly as before).
/// </summary>
public class TileMapCollisionRoundTripTests
{
    private static string ScratchDir(string key)
        => Path.Combine(Path.GetTempPath(), $"t2d-p6b-{key}-{Guid.NewGuid():N}");

    private static (Map Map, string Dir) SaveNew(string key, bool collisionEnabled)
    {
        var dir = ScratchDir(key);
        Directory.CreateDirectory(dir);
        var map = new Map(4, 4)
        {
            MapName = "CollisionGate",
            CollisionEnabled = collisionEnabled,
        };
        var path = Path.Combine(dir, "CollisionGate.yaml");
        TileMapSerializer.SaveMap(map, path);
        return (map, dir);
    }

    [Fact]
    public void CollisionSwitchRoundTrips()
    {
        var (map, dir) = SaveNew("off", collisionEnabled: false);
        try
        {
            var loaded = TileMapSerializer.LoadMap(Path.Combine(dir, "CollisionGate.yaml"));
            Assert.NotNull(loaded);
            Assert.False(loaded!.CollisionEnabled);

            map.CollisionEnabled = true;
            TileMapSerializer.SaveMap(map, Path.Combine(dir, "On.yaml"));
            var reloaded = TileMapSerializer.LoadMap(Path.Combine(dir, "On.yaml"));
            Assert.True(reloaded!.CollisionEnabled);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LegacyMapYamlWithoutTheFieldLoadsCollisionEnabled()
    {
        var dir = ScratchDir("legacy");
        Directory.CreateDirectory(dir);
        try
        {
            // Handwritten legacy-style map YAML: no CollisionEnabled field.
            // Keys are PascalCase — TileMapSerializer uses NullNamingConvention.
            var yaml = """
                Version: 1
                MapName: LegacyMap
                Width: 2
                Height: 2
                TileSize: 32
                LayerOrder: 0
                TilesetPath: ''
                IsEnabled: true
                TileDatabaseName: ''
                GridFlattened: [0, 0, 0, 0]
                TileProperties: {}
                TileIndexDataDictionary: {}
                """;
            var path = Path.Combine(dir, "LegacyMap.yaml");
            File.WriteAllText(path, yaml);

            var loaded = TileMapSerializer.LoadMap(path);
            Assert.NotNull(loaded);
            Assert.True(loaded!.CollisionEnabled);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
