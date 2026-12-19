#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Grid-snapped base building for the Survival multi-z template. Validates
/// tech unlock, footprint bounds/occupancy in the logical world source and
/// inventory cost, then paints the footprint as collider Wall tiles through
/// the source (invalidating that layer's layered nav grid + displayed maps)
/// and spawns a building entity (station + optional PointLight2D).
/// </summary>
public class BuildPlacer : ScriptComponent
{
    public string SelectedBuilding { get; set; } = "Wall";
    public float StationSearchRadius { get; set; } = 96f;
    public string LastMessage { get; private set; } = string.Empty;
    public int PlacedCount { get; private set; }
    public int PlacedBuildingCount => GetPlacedBuildings().Count;
    public int FinalWallSlice { get; set; } = 21;

    private bool _started;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
        _started = true;
    }

    private void EnsureStarted()
    {
        if(!_started)
            Start();
    }

    public List<BuildingDataComponent> GetBuildingRows()
    {
        var rows = SurvivalRuntimeUtil.AllRows<BuildingDataComponent>(gameObject?.ContextScene, "Buildings", out _);
        return rows.OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Requirement check for one building row: tech unlock and inventory cost.</summary>
    public bool CanBuildNow(BuildingDataComponent row, out string reason)
    {
        reason = string.Empty;
        var scene = gameObject?.ContextScene;
        if(row == null)
        {
            reason = "Unknown building";
            return false;
        }
        var tech = SurvivalRuntimeUtil.FindComponent<TechController>(scene);
        if(tech != null && !tech.IsBuildingUnlocked(row.DisplayName))
        {
            reason = string.IsNullOrWhiteSpace(row.RequiredTech)
                ? $"Building '{row.DisplayName}' is locked"
                : $"Requires tech {row.RequiredTech}";
            return false;
        }
        var inventory = SurvivalRuntimeUtil.FindComponent<InventoryController>(scene);
        if(inventory == null || !inventory.HasIngredients(row.CostItems, row.CostCounts))
        {
            reason = $"Missing building cost for {row.DisplayName}";
            return false;
        }
        return true;
    }

    public void SelectBuilding(string buildingName)
    {
        EnsureStarted();
        var row = SurvivalRuntimeUtil.FindRow<BuildingDataComponent>(gameObject?.ContextScene, "Buildings", buildingName);
        if(row != null)
        {
            SelectedBuilding = row.DisplayName;
            LastMessage = $"Selected building: {SelectedBuilding}";
        }
    }

    public void CycleBuilding(int direction)
    {
        var rows = GetBuildingRows();
        if(rows.Count == 0)
            return;
        var names = rows.Select(r => r.DisplayName).ToList();
        var current = names.FindIndex(n => string.Equals(n, SelectedBuilding, StringComparison.OrdinalIgnoreCase));
        var next = current < 0 ? 0 : (current + (direction >= 0 ? 1 : -1) + names.Count) % names.Count;
        SelectedBuilding = names[next];
        LastMessage = $"Selected building: {SelectedBuilding}";
    }

    public Point? GetPlacementCell(Vector2 logicalPosition, int z)
    {
        var source = SurvivalRuntimeUtil.GetWorldSource(gameObject?.ContextScene);
        if(source == null || z < 0 || z >= SurvivalWorldSource.LayerCount)
            return null;
        return source.WorldToCell(logicalPosition);
    }

    public List<Point> GetFootprintCells(BuildingDataComponent row, int cellX, int cellY)
    {
        var cells = new List<Point>();
        var w = Math.Max(1, row.FootprintW);
        var h = Math.Max(1, row.FootprintH);
        for(var dy = 0; dy < h; dy++)
        {
            for(var dx = 0; dx < w; dx++)
                cells.Add(new Point(cellX + dx, cellY + dy));
        }
        return cells;
    }

    public bool CanPlace(string? buildingName, Vector2 logicalPosition, int z, out string reason)
    {
        EnsureStarted();
        reason = string.Empty;
        var scene = gameObject?.ContextScene;
        var source = SurvivalRuntimeUtil.GetWorldSource(scene);
        if(source == null || z < 0 || z >= SurvivalWorldSource.LayerCount)
        {
            reason = $"Invalid z level {z}";
            return false;
        }

        var row = SurvivalRuntimeUtil.FindRow<BuildingDataComponent>(scene, "Buildings", buildingName);
        if(row == null)
        {
            reason = $"Unknown building '{buildingName}'";
            return false;
        }

        var tech = SurvivalRuntimeUtil.FindComponent<TechController>(scene);
        if(tech != null && !tech.IsBuildingUnlocked(row.DisplayName))
        {
            reason = string.IsNullOrWhiteSpace(row.RequiredTech)
                ? $"Building '{row.DisplayName}' is locked"
                : $"Requires tech {row.RequiredTech}";
            return false;
        }

        var cell = source.WorldToCell(logicalPosition);
        if(cell == null)
        {
            reason = "Placement is outside the map";
            return false;
        }

        var footprint = GetFootprintCells(row, cell.Value.X, cell.Value.Y);
        var placed = GetPlacedBuildings();
        foreach(var point in footprint)
        {
            if(point.X < 0 || point.X >= source.Width || point.Y < 0 || point.Y >= source.Height)
            {
                reason = "Footprint is outside the map";
                return false;
            }
            var tile = source.GetTile(point.X, point.Y, z);
            if(tile == null)
            {
                reason = $"Cell ({point.X}, {point.Y}) has no terrain";
                return false;
            }
            if(tile.hasCollider)
            {
                reason = $"Cell ({point.X}, {point.Y}) is blocked";
                return false;
            }
            if(SurvivalRuntimeUtil.ContainsIgnoreCase(tile.Tags, "water") ||
               SurvivalRuntimeUtil.ContainsIgnoreCase(tile.Tags, "lava") ||
               SurvivalRuntimeUtil.ContainsIgnoreCase(tile.Tags, "wall") ||
               tile.IsSlope ||
               SurvivalRuntimeUtil.ContainsIgnoreCase(tile.Tags, "slope"))
            {
                reason = $"Cannot build on {string.Join("/", tile.Tags)} at ({point.X}, {point.Y})";
                return false;
            }
            foreach(var building in placed)
            {
                if(building.Z != z)
                    continue;
                if(point.X >= building.CellX && point.X < building.CellX + building.FootprintW &&
                   point.Y >= building.CellY && point.Y < building.CellY + building.FootprintH)
                {
                    reason = $"Cell ({point.X}, {point.Y}) is occupied by {building.RowName}";
                    return false;
                }
            }
        }

        return true;
    }

    public bool TryPlace(string? buildingName, Vector2 logicalPosition, int z = -1)
    {
        EnsureStarted();
        var scene = gameObject?.ContextScene;
        var source = SurvivalRuntimeUtil.GetWorldSource(scene);
        if(scene == null || source == null)
            return false;
        if(z < 0)
            z = SurvivalRuntimeUtil.GetPlayerZ(scene);

        if(!CanPlace(buildingName, logicalPosition, z, out var reason))
        {
            LastMessage = reason;
            return false;
        }

        var row = SurvivalRuntimeUtil.FindRow<BuildingDataComponent>(scene, "Buildings", buildingName)!;
        var inventory = SurvivalRuntimeUtil.FindComponent<InventoryController>(scene);
        if(inventory == null || !inventory.TryConsume(row.CostItems, row.CostCounts))
        {
            LastMessage = $"Missing building cost for {row.DisplayName}";
            return false;
        }

        var cell = source.WorldToCell(logicalPosition)!.Value;
        var footprint = GetFootprintCells(row, cell.X, cell.Y);
        var wallRow = SurvivalRuntimeUtil.FindRow<TileDataComponent>(scene, "TerrainTiles", "Wall");

        // Record the original terrain rows before painting so the building
        // can be torn down (raider destruction) without losing the ground.
        var originalTiles = new List<string>(footprint.Count);
        foreach(var point in footprint)
            originalTiles.Add(source.GetTile(point.X, point.Y, z)?.DisplayName ?? string.Empty);

        foreach(var point in footprint)
        {
            if(wallRow != null)
                source.SetCell(point.X, point.Y, z, FinalWallSlice, wallRow);
        }
        SurvivalRuntimeUtil.NotifyWorldCellsChanged(scene, z);

        var w = Math.Max(1, row.FootprintW);
        var h = Math.Max(1, row.FootprintH);
        var anchor = SurvivalRuntimeUtil.LogicalCellCenter(cell.X, cell.Y, source.TileSize);
        var offset = new Vector2((w - 1) * source.TileSize * 0.5f, (h - 1) * source.TileSize * 0.5f);
        var position = anchor + offset;

        var entity = SurvivalRuntimeUtil.SpawnSpriteEntity(
            scene,
            $"Building_{row.DisplayName}_{z}_{cell.X}_{cell.Y}",
            position,
            z,
            string.IsNullOrWhiteSpace(row.IconSheet) ? "nodes" : row.IconSheet,
            row.IconSlice,
            row.TintR,
            row.TintG,
            row.TintB);

        var instance = entity.AddComponent<BuildingInstanceComponent>();
        instance.RowName = row.DisplayName;
        instance.Z = z;
        instance.CellX = cell.X;
        instance.CellY = cell.Y;
        instance.FootprintW = w;
        instance.FootprintH = h;
        instance.MaxHp = Math.Max(1, row.MaxHp);
        instance.CurrentHp = instance.MaxHp;
        instance.Station = row.Station;
        instance.OriginalTileRows = originalTiles;

        if(row.ProvidesLight)
        {
            var light = entity.AddComponent<PointLight2D>();
            light.Color = new Vector3(1f, 0.72f, 0.38f);
            light.Intensity = 1.35f;
            light.Radius = 96f;
            light.FalloffPower = 2f;
            light.BlendMode = LightBlendMode.Additive;
        }

        PlacedCount++;
        LastMessage = $"Placed {row.DisplayName} at ({cell.X}, {cell.Y}) on z{z}";
        SurvivalRuntimeUtil.FindEntity(scene, "SfxBuild")?.GetComponent<AudioComponent>()?.Play();
        return true;
    }

    public bool TryPlaceNearPlayer() => TryPlaceNearPlayer(null);

    /// <summary>
    /// Places the chosen building (default SelectedBuilding) at the nearest
    /// valid free footprint around the player on the player's real layer.
    /// Used by the Build menu's clickable building buttons.
    /// </summary>
    public bool TryPlaceNearPlayer(string? buildingName)
    {
        EnsureStarted();
        var scene = gameObject?.ContextScene;
        var source = SurvivalRuntimeUtil.GetWorldSource(scene);
        var player = SurvivalRuntimeUtil.GetPlayer(scene);
        if(scene == null || source == null || player == null)
            return false;

        var requested = string.IsNullOrWhiteSpace(buildingName) ? SelectedBuilding : buildingName;
        var row = SurvivalRuntimeUtil.FindRow<BuildingDataComponent>(scene, "Buildings", requested);
        if(row == null)
        {
            LastMessage = $"Unknown building '{requested}'";
            return false;
        }
        SelectedBuilding = row.DisplayName;

        if(!CanBuildNow(row, out var buildReason))
        {
            LastMessage = buildReason;
            return false;
        }

        var playerZ = SurvivalRuntimeUtil.GetPlayerZ(scene);
        var logical = SurvivalRuntimeUtil.GetPlayerLogicalPosition(scene);
        var cell = source.WorldToCell(logical) ?? new Point(0, 0);
        var candidates = new List<(int Dx, int Dy, int Distance)>();
        for(var dy = -7; dy <= 7; dy++)
        {
            for(var dx = -7; dx <= 7; dx++)
                candidates.Add((dx, dy, dx * dx + dy * dy));
        }
        foreach(var offset in candidates.OrderBy(c => c.Distance).ThenBy(c => c.Dy).ThenBy(c => c.Dx))
        {
            var tx = cell.X + offset.Dx;
            var ty = cell.Y + offset.Dy;
            var footprint = GetFootprintCells(row, tx, ty);
            if(footprint.Any(p => p.X == cell.X && p.Y == cell.Y))
                continue;
            var target = SurvivalRuntimeUtil.LogicalCellCenter(tx, ty, source.TileSize);
            if(CanPlace(row.DisplayName, target, playerZ, out _))
                return TryPlace(row.DisplayName, target, playerZ);
        }
        LastMessage = $"No room to build {row.DisplayName} near player";
        return false;
    }

    public List<BuildingInstanceComponent> GetPlacedBuildings()
    {
        var scene = gameObject?.ContextScene;
        var result = new List<BuildingInstanceComponent>();
        if(scene?.Entities == null)
            return result;
        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var building = entity.GetComponent<BuildingInstanceComponent>();
            if(building != null)
                result.Add(building);
        }
        return result;
    }

    public bool HasStationNearPlayer(string? station, float radius = 96f)
    {
        if(string.IsNullOrWhiteSpace(station) || string.Equals(station, "None", StringComparison.OrdinalIgnoreCase))
            return true;

        var scene = gameObject?.ContextScene;
        var player = SurvivalRuntimeUtil.GetPlayer(scene);
        if(player == null)
            return false;
        var playerZ = SurvivalRuntimeUtil.GetPlayerZ(scene);
        var playerPos = SurvivalRuntimeUtil.GetPlayerLogicalPosition(scene);
        var search = radius > 0f ? radius : StationSearchRadius;
        var searchSq = search * search;

        foreach(var entity in scene!.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var building = entity.GetComponent<BuildingInstanceComponent>();
            if(building == null || building.Z != playerZ)
                continue;
            if(!string.Equals(building.Station, station, StringComparison.OrdinalIgnoreCase))
                continue;
            var logical = SurvivalRuntimeUtil.GetEntityLogicalPosition(entity);
            if(Vector2.DistanceSquared(logical, playerPos) <= searchSq)
                return true;
        }
        return false;
    }
}
