using Engine.Core.Collections;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// R1 raycast sector data model: the four Map sector fields round-trip through
/// TileMapSerializer, legacy map YAML without them loads with the locked
/// defaults (not raycast geometry, floor 0, no ceiling, 32 px ceiling), and the
/// TileDataComponent RaycastRole enum round-trips through database serialization.
/// </summary>
public class SectorRoundTripTests
{
    private static string ScratchDir(string key)
        => Path.Combine(Path.GetTempPath(), $"t2d-r1-{key}-{Guid.NewGuid():N}");

    [Fact]
    public void DefaultSectorFieldsRoundTrip()
    {
        var dir = ScratchDir("defaults");
        Directory.CreateDirectory(dir);
        try
        {
            var map = new Map(4, 4) { MapName = "SectorDefaults" };
            Assert.False(map.IsRaycastGeometry);
            Assert.Equal(0f, map.FloorHeight);
            Assert.False(map.HasCeiling);
            Assert.Equal(Map.DefaultCeilingHeight, map.CeilingHeight);
            Assert.Equal(32f, map.CeilingHeight);

            var path = Path.Combine(dir, "SectorDefaults.yaml");
            TileMapSerializer.SaveMap(map, path);
            var yaml = File.ReadAllText(path);
            Assert.Contains("IsRaycastGeometry: false", yaml);
            Assert.Contains("FloorHeight: 0", yaml);
            Assert.Contains("HasCeiling: false", yaml);
            Assert.Contains("CeilingHeight: 32", yaml);

            var loaded = TileMapSerializer.LoadMap(path);
            Assert.NotNull(loaded);
            Assert.False(loaded!.IsRaycastGeometry);
            Assert.Equal(0f, loaded.FloorHeight);
            Assert.False(loaded.HasCeiling);
            Assert.Equal(32f, loaded.CeilingHeight);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void LegacyMapYamlWithoutSectorFieldsLoadsLockedDefaults()
    {
        var dir = ScratchDir("legacy");
        Directory.CreateDirectory(dir);
        try
        {
            // Handwritten legacy-style map YAML: no R1 sector fields.
            var yaml = """
                Version: 1
                MapName: LegacySector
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
            var path = Path.Combine(dir, "LegacySector.yaml");
            File.WriteAllText(path, yaml);

            var loaded = TileMapSerializer.LoadMap(path);
            Assert.NotNull(loaded);
            Assert.False(loaded!.IsRaycastGeometry);
            Assert.Equal(0f, loaded.FloorHeight);
            Assert.False(loaded.HasCeiling);
            Assert.Equal(32f, loaded.CeilingHeight);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void AllSectorFieldsRoundTrip()
    {
        var dir = ScratchDir("all");
        Directory.CreateDirectory(dir);
        try
        {
            var map = new Map(4, 4)
            {
                MapName = "SectorAll",
                Origin = new Vector2(128.5f, -64.25f),
                IsRaycastGeometry = true,
                FloorHeight = 48.75f,
                HasCeiling = true,
                CeilingHeight = 192.25f,
            };

            var path = Path.Combine(dir, "SectorAll.yaml");
            TileMapSerializer.SaveMap(map, path);
            var yaml = File.ReadAllText(path);
            Assert.Contains("IsRaycastGeometry: true", yaml);
            Assert.Contains("FloorHeight: 48.75", yaml);
            Assert.Contains("HasCeiling: true", yaml);
            Assert.Contains("CeilingHeight: 192.25", yaml);

            var loaded = TileMapSerializer.LoadMap(path);
            Assert.NotNull(loaded);
            Assert.True(loaded!.IsRaycastGeometry);
            Assert.Equal(new Vector2(128.5f, -64.25f), loaded.Origin);
            Assert.Equal(48.75f, loaded.FloorHeight);
            Assert.True(loaded.HasCeiling);
            Assert.Equal(192.25f, loaded.CeilingHeight);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void RaycastRoleEnumRoundTripsThroughDatabase()
    {
        var database = new Database
        {
            Name = "RaycastRolesDb",
            DatabaseType = nameof(TileDataComponent),
        };
        var roles = new[]
        {
            RaycastRole.None,
            RaycastRole.Wall,
            RaycastRole.Floor,
            RaycastRole.Ceiling,
        };
        var ids = new Dictionary<RaycastRole, Guid>();
        foreach (var role in roles)
        {
            var row = new TileDataComponent
            {
                AssetID = Guid.NewGuid(),
                DisplayName = $"Tile_{role}",
                TileSize = 32,
                TileType = TileType.Stone,
                hasCollider = role == RaycastRole.Wall,
                RaycastRole = role,
            };
            ids[role] = row.AssetID;
            database.ComponentDatabase[row.AssetID] = row;
        }

        var path = Path.Combine(Path.GetTempPath(), $"t2d-r1-roles-{Guid.NewGuid():N}.database");
        try
        {
            DatabaseSerializer.SaveDatabase(database, path);
            var yaml = File.ReadAllText(path);
            Assert.Contains("RaycastRole: Wall", yaml);
            Assert.Contains("RaycastRole: Floor", yaml);
            Assert.Contains("RaycastRole: Ceiling", yaml);

            var loaded = DatabaseSerializer.LoadDatabase(path);
            Assert.NotNull(loaded);
            foreach (var role in roles)
            {
                var loadedTile = Assert.IsType<TileDataComponent>(loaded!.GetComponent(ids[role]));
                Assert.Equal(role, loadedTile.RaycastRole);
            }
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }
}
