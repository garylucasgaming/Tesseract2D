#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Building placement: grid-snapped ghost with green/red validity (cells free,
/// walkable, no units/buildings), LMB confirm / RMB cancel, crystal cost
/// deduction, construction-site prefab spawn and Worker build order.
/// </summary>
public class RtsBuildPlacer : ScriptComponent
{
    public string DatabaseName = "Buildings";
    public string GhostEntityName = "BuildGhost";

    public bool IsPlacing { get; private set; }
    public bool PlacementValid { get; private set; }
    public string BuildingRowName { get; private set; } = string.Empty;
    public Point PlacementCell { get; private set; }
    public int FootprintW { get; private set; }
    public int FootprintH { get; private set; }
    public GameObject? LastPlacedEntity { get; private set; }
    public GameObject? PlacingWorker { get; private set; }

    public RtsBuildingDataComponent? Row => _row;

    private RtsBuildingDataComponent? _row;
    private GameObject? _worker;
    private GameObject? _ghost;
    private SpriteComponent? _ghostSprite;
    private TransformComponent? _ghostTransform;
    private float _denySfxTimer;

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        RtsRuntime.Ensure(gameObject?.ContextScene);
        ResolveGhost();
    }

    private void ResolveGhost()
    {
        var scene = gameObject?.ContextScene;
        if (scene == null) return;
        _ghost = RtsRuntimeUtil.FindEntity(scene, GhostEntityName);
        _ghostSprite = _ghost?.GetComponent<SpriteComponent>();
        _ghostTransform = _ghost?.GetComponent<TransformComponent>();
        if (!IsPlacing && _ghostTransform != null)
            _ghostTransform.ScaleX = _ghostTransform.ScaleY = 0f;
    }

    public bool BeginPlacement(string buildingRowName, GameObject? worker = null)
    {
        var scene = gameObject?.ContextScene;
        if (scene == null) return false;
        var runtime = RtsRuntime.Ensure(scene)!;
        if (runtime.Phase != RtsPhase.Playing) return false;

        var row = RtsRuntimeUtil.FindRow(scene, DatabaseName, buildingRowName) as RtsBuildingDataComponent;
        if (row == null) return false;
        _row = row;
        BuildingRowName = row.DisplayName;
        FootprintW = Math.Max(1, row.FootprintW);
        FootprintH = Math.Max(1, row.FootprintH);

        if (worker == null)
        {
            var selection = RtsRuntimeUtil.FindComponent<SelectionManager>(scene);
            if (selection != null)
            {
                foreach (var go in selection.Selected)
                {
                    var unit = go?.GetComponent<UnitController>();
                    if (unit != null && unit.IsPlayer && !unit.IsDead &&
                        string.Equals(unit.Role, "Worker", StringComparison.OrdinalIgnoreCase))
                    {
                        worker = go;
                        break;
                    }
                }
            }
        }
        if (worker == null)
        {
            RtsRuntimeUtil.ShowMessage(scene, "Select a Worker to build");
            return false;
        }
        if (runtime.Crystals < row.Cost)
        {
            RtsRuntimeUtil.ShowMessage(scene, $"Need {row.Cost} crystals for {row.DisplayName}");
            RtsRuntimeUtil.PlaySfx(scene, "SfxDenied");
            return false;
        }

        ResolveGhost();
        PlacingWorker = worker;
        IsPlacing = true;
        PlacementValid = false;
        UpdateGhostVisual();
        RtsRuntimeUtil.ShowMessage(scene, $"Place {row.DisplayName}: LMB confirm | RMB cancel");
        return true;
    }

    public void CancelPlacement()
    {
        IsPlacing = false;
        PlacementValid = false;
        _worker = null;
        PlacingWorker = null;
        if (_ghostTransform != null)
            _ghostTransform.ScaleX = _ghostTransform.ScaleY = 0f;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true) return;
        if (RtsRuntimeUtil.IsPaused(scene)) return; // shell pause gates placement
        var runtime = RtsRuntime.Ensure(scene)!;

        if (!IsPlacing)
        {
            if (_ghostTransform != null && _ghostTransform.ScaleX != 0f)
                _ghostTransform.ScaleX = _ghostTransform.ScaleY = 0f;
            return;
        }

        if (runtime.Phase != RtsPhase.Playing)
        {
            CancelPlacement();
            return;
        }

        if (PlacingWorker == null || !PlacingWorker.gameObjectAlive() ||
            PlacingWorker.GetComponent<UnitController>() is not { IsDead: false })
        {
            CancelPlacement();
            return;
        }

        if (Input.WasPressed("Cancel"))
        {
            CancelPlacement();
            RtsRuntimeUtil.ShowMessage(scene, "Placement cancelled");
            return;
        }

        var input = Input.Current;
        if (input == null) return;
        var world = RtsRuntimeUtil.ScreenToWorld(scene, input.MousePosition);
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map == null) return;

        var hovered = RtsRuntimeUtil.WorldToCell(map, world);
        var topLeft = new Point(hovered.X - FootprintW / 2, hovered.Y - FootprintH / 2);
        PlacementCell = topLeft;
        PlacementValid = IsPlacementCellValid(topLeft.X, topLeft.Y, FootprintW, FootprintH) && runtime.Crystals >= (_row?.Cost ?? 0);
        UpdateGhostVisual();

        if (RtsRuntimeUtil.CommandPressedEdge() && !RtsRuntimeUtil.IsPointerOverHud(scene, input.MousePosition))
        {
            CancelPlacement();
            RtsRuntimeUtil.ShowMessage(scene, "Placement cancelled");
            return;
        }

        if (RtsRuntimeUtil.SelectPressedEdge() && !RtsRuntimeUtil.IsPointerOverHud(scene, input.MousePosition))
        {
            if (PlacementValid)
                TryPlaceAtCell(topLeft.X, topLeft.Y);
            else
            {
                _denySfxTimer -= 1f;
                RtsRuntimeUtil.ShowMessage(scene, "Cannot build there");
                RtsRuntimeUtil.PlaySfx(scene, "SfxDenied");
            }
        }
    }

    private void UpdateGhostVisual()
    {
        ResolveGhost();
        var scene = gameObject?.ContextScene;
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (_ghost == null || _ghostTransform == null || _ghostSprite == null || map == null) return;

        _ghostTransform.ScaleX = 1f;
        _ghostTransform.ScaleY = 1f;
        _ghostTransform.SizeX = FootprintW * map.TileSize;
        _ghostTransform.SizeY = FootprintH * map.TileSize;
        _ghostTransform.WorldPosition = RtsRuntimeUtil.FootprintCenter(map, PlacementCell.X, PlacementCell.Y, FootprintW, FootprintH);
        if (_row != null)
        {
            _ghostSprite.SpriteSheetPath = _row.SpriteSheet;
            // Construction-site slice (3) previews what will appear while building.
            _ghostSprite.SliceIndex = Math.Min(3, _row.SpriteSlice);
        }
        _ghostSprite.Colour = PlacementValid ? new Vector3(110f, 240f, 130f) : new Vector3(245f, 95f, 90f);
    }

    /// <summary>True when every footprint cell is in-bounds, walkable/collider-free, and free of units/buildings/nodes.</summary>
    public bool IsPlacementCellValid(int topLeftX, int topLeftY, int width, int height)
    {
        var scene = gameObject?.ContextScene;
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map == null) return false;
        if (topLeftX < 0 || topLeftY < 0 || topLeftX + width > map.Width || topLeftY + height > map.Height)
            return false;

        for (var y = topLeftY; y < topLeftY + height; y++)
        {
            for (var x = topLeftX; x < topLeftX + width; x++)
            {
                if (map.IsCellColliderSolid(x, y))
                    return false;
                if (map.TileDataGrid[x, y] is TileDataComponent tile)
                {
                    if (tile.Tags != null)
                    {
                        if (tile.Tags.Contains("water") || tile.Tags.Contains("rock") || tile.Tags.Contains("resource") || tile.Tags.Contains("building"))
                            return false;
                    }
                }
            }
        }

        var left = map.Origin.X + topLeftX * map.TileSize;
        var top = map.Origin.Y + topLeftY * map.TileSize;
        var right = left + width * map.TileSize;
        var bottom = top + height * map.TileSize;

        if (scene?.Entities != null)
        {
            foreach (var entity in scene.Entities.GetSerializableEntities())
            {
                if (entity == null || !entity.isActive || entity._isDestroyed) continue;
                var transform = entity.GetComponent<TransformComponent>();
                if (transform == null) continue;
                var pos = transform.WorldPosition;

                if (entity.GetComponent<UnitController>() is { IsDead: false })
                {
                    if (pos.X >= left && pos.X <= right && pos.Y >= top && pos.Y <= bottom)
                        return false;
                }
                else if (entity.GetComponent<CrystalNode>() is { IsDepleted: false })
                {
                    if (pos.X >= left && pos.X <= right && pos.Y >= top && pos.Y <= bottom)
                        return false;
                }
                else if (entity.GetComponent<Producer>() is { IsDestroyed: false } producer && entity != _ghost)
                {
                    var otherLeft = producer.PlacementCellX >= 0 ? map.Origin.X + producer.PlacementCellX * map.TileSize : pos.X - map.TileSize;
                    var otherTop = producer.PlacementCellY >= 0 ? map.Origin.Y + producer.PlacementCellY * map.TileSize : pos.Y - map.TileSize;
                    var otherRight = otherLeft + producer.FootprintW * map.TileSize;
                    var otherBottom = otherTop + producer.FootprintH * map.TileSize;
                    if (left < otherRight && right > otherLeft && top < otherBottom && bottom > otherTop)
                        return false;
                }
            }
        }
        return true;
    }

    public bool TryPlaceAtCell(int topLeftX, int topLeftY)
    {
        var scene = gameObject?.ContextScene;
        if (scene == null || _row == null) return false;
        if (!IsPlacementCellValid(topLeftX, topLeftY, FootprintW, FootprintH))
            return false;

        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map == null) return false;
        var runtime = RtsRuntime.Ensure(scene)!;
        var center = RtsRuntimeUtil.FootprintCenter(map, topLeftX, topLeftY, FootprintW, FootprintH);

        // Spawn the site BEFORE committing crystals: a missing/failed prefab
        // must leave resources untouched, and a failed spend must not leave a
        // stray site behind (doc 35 §6.6 — refund, never consume).
        var prefabName = _row.DisplayName + "Site";
        var site = RtsRuntimeUtil.SpawnPrefab(scene, prefabName, center);
        if (site == null)
            site = RtsRuntimeUtil.SpawnPrefab(scene, _row.DisplayName, center);
        if (site == null)
        {
            RtsRuntimeUtil.ShowMessage(scene, $"Missing prefab for {_row.DisplayName}");
            return false;
        }

        if (!runtime.Spend(_row.Cost))
        {
            site.Destroy();
            RtsRuntimeUtil.ShowMessage(scene, "Not enough crystals");
            RtsRuntimeUtil.PlaySfx(scene, "SfxDenied");
            return false;
        }

        var producer = site.GetComponent<Producer>();
        producer?.SetPlacementCell(topLeftX, topLeftY);
        var siteTransform = site.GetComponent<TransformComponent>();
        if (siteTransform != null)
            siteTransform.WorldPosition = center;

        var workerGo = PlacingWorker;
        var workerUnit = workerGo?.GetComponent<UnitController>();
        if (workerUnit != null && !workerUnit.IsDead)
            workerUnit.OrderBuild(site);

        LastPlacedEntity = site;
        IsPlacing = false;
        if (_ghostTransform != null)
            _ghostTransform.ScaleX = _ghostTransform.ScaleY = 0f;
        PlacingWorker = null;
        RtsRuntimeUtil.PlaySfx(scene, "SfxPlace");
        RtsRuntimeUtil.ShowMessage(scene, $"{_row.DisplayName} site placed - worker en route");
        return true;
    }
}
