using System.Text.Json;
using Editor.Backend.Maps;
using Engine.Core.Collections;
using Engine.Core.GamePlay;
using Engine.Core.ECS.Components;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Phase 6b editor plumbing: the map-level collision switch command and the
/// per-cell GameEvent fields in the cell-data editor payloads.
/// </summary>
public sealed class MapCollisionCommandTests
{
    private const string TileRowId = "11111111-1111-4111-8111-111111111111";

    private static (MapCommandsTests.MapHarness Harness, Map Map) CreateHarness(
        MapCommandsTests.MapFixture fixture)
    {
        var harness = MapCommandsTests.CreateHarness(fixture);
        var map = harness.Session.RequireActiveScene().ActiveMap;
        var row = new TileDataComponent
        {
            AssetID = Guid.Parse(TileRowId),
            DisplayName = "Stone",
            TileSize = 32,
            TileType = TileType.Stone,
        };
        var database = new Database
        {
            Name = "CollisionToolDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[row.AssetID] = row;
        map.TileDatabase = database;
        map.TileIndexDataDictionary[1] = row;
        map.RebuildTileDataGrid();

        var selected = MapCommandsTests.Dispatch(harness.Dispatcher, "map.tile.select", new { tileIndex = 1 });
        selected.GetAwaiter().GetResult();
        return (harness, map);
    }

    [Fact]
    public void CollisionSwitchCommandTogglesTheMapGateAndListCarriesIt()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, map) = CreateHarness(fixture);

        // Legacy-safe default: a fresh map is collision-enabled.
        Assert.True(map.CollisionEnabled);
        Assert.Contains(harness.Service.List().Maps, m => m.Name == map.MapName && m.CollisionEnabled);

        var off = MapCommandsTests.Dispatch(
            harness.Dispatcher, "map.collision.setEnabled", new { mapName = map.MapName, enabled = false });
        var offResult = off.GetAwaiter().GetResult();
        Assert.True(offResult.Success, offResult.Error);
        Assert.False(map.CollisionEnabled);
        Assert.Contains(harness.Service.List().Maps, m => m.Name == map.MapName && !m.CollisionEnabled);

        var on = MapCommandsTests.Dispatch(
            harness.Dispatcher, "map.collision.setEnabled", new { mapName = map.MapName, enabled = true });
        var onResult = on.GetAwaiter().GetResult();
        Assert.True(onResult.Success, onResult.Error);
        Assert.True(map.CollisionEnabled);
    }

    [Fact]
    public void RaycastSectorCommandsWriteFieldsAndListCarriesThem()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, map) = CreateHarness(fixture);

        // Legacy-safe defaults: not raycast geometry, floor 0, no ceiling,
        // ceiling height at one standard 32 px tile.
        Assert.False(map.IsRaycastGeometry);
        Assert.Equal(0f, map.FloorHeight);
        Assert.False(map.HasCeiling);
        Assert.Equal(32f, map.CeilingHeight);

        var geometry = MapCommandsTests.Dispatch(
            harness.Dispatcher, "map.raycastGeometry.setEnabled", new { mapName = map.MapName, enabled = true })
            .GetAwaiter().GetResult();
        Assert.True(geometry.Success, geometry.Error);
        Assert.True(map.IsRaycastGeometry);

        var sector = MapCommandsTests.Dispatch(
            harness.Dispatcher,
            "map.sector.set",
            new
            {
                mapName = map.MapName,
                originX = 64.5,
                originY = -32.25,
                floorHeight = 48.0,
                hasCeiling = true,
                ceilingHeight = 160.0,
            }).GetAwaiter().GetResult();
        Assert.True(sector.Success, sector.Error);
        Assert.Equal(64.5f, map.Origin.X);
        Assert.Equal(-32.25f, map.Origin.Y);
        Assert.Equal(48f, map.FloorHeight);
        Assert.True(map.HasCeiling);
        Assert.Equal(160f, map.CeilingHeight);

        var summary = Assert.Single(harness.Service.List().Maps, m => m.Name == map.MapName);
        Assert.True(summary.IsRaycastGeometry);
        Assert.Equal(64.5, summary.OriginX);
        Assert.Equal(-32.25, summary.OriginY);
        Assert.Equal(48.0, summary.FloorHeight);
        Assert.True(summary.HasCeiling);
        Assert.Equal(160.0, summary.CeilingHeight);
    }

    [Fact]
    public void CollisionSwitchCommandRejectsUnknownMaps()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, _) = CreateHarness(fixture);

        var result = MapCommandsTests.Dispatch(
            harness.Dispatcher, "map.collision.setEnabled", new { mapName = "No Such Map", enabled = false })
            .GetAwaiter().GetResult();

        Assert.False(result.Success);
        Assert.True(harness.Session.RequireActiveScene().ActiveMap.CollisionEnabled);
    }

    private static void Paint(MapCommandsTests.MapHarness harness, int x, int y)
    {
        harness.Service.SetPaintMode(true);
        harness.Service.Paint(new CellRequest { X = x, Y = y });
    }

    [Fact]
    public void CellDataPayloadsCarryAndWriteTheGameEventTriple()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var (harness, map) = CreateHarness(fixture);
        Paint(harness, 2, 2);

        // Defaults: no event.
        var before = harness.Service.GetCellData(new CellRequest { X = 2, Y = 2 });
        Assert.Equal(string.Empty, before.TileEventTargetId);
        Assert.Equal(string.Empty, before.TileEventComponentType);
        Assert.Equal(string.Empty, before.TileEventMethod);

        const string targetId = "44444444-4444-4444-8444-444444444444";
        var set = harness.Service.SetCellData(new CellDataRequest
        {
            X = 2,
            Y = 2,
            TileEventTargetId = targetId,
            TileEventComponentType = "TriggerProbeComponent",
            TileEventMethod = "Ping",
        });

        Assert.Equal(targetId, set.TileEventTargetId);
        Assert.Equal("TriggerProbeComponent", set.TileEventComponentType);
        Assert.Equal("Ping", set.TileEventMethod);

        var edited = Assert.IsType<TileDataComponent>(map.TileDataGrid[2, 2]);
        Assert.Equal(targetId, edited.TileEventTargetId);
        Assert.Equal("TriggerProbeComponent", edited.TileEvent.TargetComponentTypeName);
        Assert.Equal("Ping", edited.TileEvent.MethodName);

        // Absent fields keep the values; clearing the target empties the key.
        var keep = harness.Service.SetCellData(new CellDataRequest
        {
            X = 2,
            Y = 2,
            TileEventMethod = "Pong",
        });
        Assert.Equal(targetId, keep.TileEventTargetId);
        Assert.Equal("TriggerProbeComponent", keep.TileEventComponentType);
        Assert.Equal("Pong", keep.TileEventMethod);

        var clear = harness.Service.SetCellData(new CellDataRequest
        {
            X = 2,
            Y = 2,
            TileEventTargetId = string.Empty,
        });
        Assert.Equal(string.Empty, clear.TileEventTargetId);
    }
}
