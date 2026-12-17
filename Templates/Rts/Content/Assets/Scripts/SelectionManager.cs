#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Mouse selection: LMB click select, LMB drag-box multi-select, Shift add/toggle.
/// Selection is a world-space rect/text test over Blue units and Blue buildings.
/// </summary>
public class SelectionManager : ScriptComponent
{
    public float DragThresholdPixels = 6f;
    public float ClickPickRadius = 14f;

    public static SelectionManager? Active { get; private set; }

    public IReadOnlyList<GameObject> Selected => _selected;
    public int SelectedCount => _selected.Count;
    public bool IsDragging => _dragging;
    public Vector2 DragStartWorld => _dragStartWorld;
    public Vector2 DragCurrentWorld => _dragCurrentWorld;
    public RectF SelectionRectWorld => new(
        MathF.Min(_dragStartWorld.X, _dragCurrentWorld.X),
        MathF.Min(_dragStartWorld.Y, _dragCurrentWorld.Y),
        MathF.Abs(_dragCurrentWorld.X - _dragStartWorld.X),
        MathF.Abs(_dragCurrentWorld.Y - _dragStartWorld.Y));

    private readonly List<GameObject> _selected = new();
    private bool _pendingClick;
    private bool _dragging;
    private bool _pointerOverHud;
    private Vector2 _dragStartScreen;
    private Vector2 _dragStartWorld;
    private Vector2 _dragCurrentWorld;

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        RtsRuntime.EnsureScene(gameObject?.ContextScene);
        Active = this;
    }

    public override void OnDisable()
    {
        if (ReferenceEquals(Active, this)) Active = null;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true) return;
        RtsRuntime.EnsureScene(scene);
        PruneSelection();
        if (RtsRuntime.Phase != RtsPhase.Playing)
        {
            _pendingClick = false;
            _dragging = false;
            return;
        }

        var input = Engine.Core.Runtime.Input.Current;
        if (input == null) return;
        var mouseScreen = input.MousePosition;
        var buildPlacer = RtsRuntimeUtil.FindComponent<RtsBuildPlacer>(scene);
        var placing = buildPlacer != null && buildPlacer.IsPlacing;

        if (RtsRuntimeUtil.LeftPressedEdge())
        {
            _pointerOverHud = RtsRuntimeUtil.IsPointerOverHud(scene, mouseScreen);
            if (!_pointerOverHud && !placing)
            {
                _pendingClick = true;
                _dragging = false;
                _dragStartScreen = mouseScreen;
                _dragStartWorld = RtsRuntimeUtil.ScreenToWorld(scene, mouseScreen);
                _dragCurrentWorld = _dragStartWorld;
            }
        }

        if (_pendingClick && input.IsLeftButtonDown)
        {
            var world = RtsRuntimeUtil.ScreenToWorld(scene, mouseScreen);
            _dragCurrentWorld = world;
            if (Vector2.Distance(mouseScreen, _dragStartScreen) > DragThresholdPixels)
                _dragging = true;
        }

        if (_pendingClick && RtsRuntimeUtil.LeftReleasedEdge())
        {
            var world = RtsRuntimeUtil.ScreenToWorld(scene, mouseScreen);
            _dragCurrentWorld = world;
            var additive = RtsRuntimeUtil.IsShiftDown();
            if (_dragging || Vector2.Distance(mouseScreen, _dragStartScreen) > DragThresholdPixels)
                SelectInRect(SelectionRectWorld, additive);
            else
                SelectClickAtWorld(world, additive);
            _pendingClick = false;
            _dragging = false;
            _pointerOverHud = false;
        }
    }

    private void PruneSelection()
    {
        for (var i = _selected.Count - 1; i >= 0; i--)
        {
            var go = _selected[i];
            if (!IsSelectable(go))
            {
                SetSelectedVisual(go, false);
                _selected.RemoveAt(i);
            }
        }
    }

    public static bool IsSelectable(GameObject? go)
    {
        if (go == null || go._isDestroyed || !go.isActive) return false;
        var unit = go.GetComponent<UnitController>();
        if (unit != null) return unit.IsPlayer && !unit.IsDead;
        var producer = go.GetComponent<Producer>();
        if (producer != null) return producer.IsPlayer && !producer.IsDestroyed && !producer.UnderConstruction;
        return false;
    }

    private static void SetSelectedVisual(GameObject? go, bool selected)
    {
        if (go == null) return;
        go.GetComponent<UnitController>()?.SetSelected(selected);
        go.GetComponent<Producer>()?.SetSelected(selected);
    }

    public void ClearSelection()
    {
        foreach (var go in _selected)
            SetSelectedVisual(go, false);
        _selected.Clear();
    }

    public void SetSelection(IEnumerable<GameObject> entities)
    {
        ClearSelection();
        foreach (var go in entities)
        {
            if (!IsSelectable(go) || _selected.Contains(go)) continue;
            _selected.Add(go);
            SetSelectedVisual(go, true);
        }
    }

    public void SelectSingle(GameObject go, bool additive = false)
    {
        if (!IsSelectable(go)) return;
        if (!additive) ClearSelection();
        if (_selected.Contains(go))
        {
            if (additive)
            {
                _selected.Remove(go);
                SetSelectedVisual(go, false);
            }
            return;
        }
        _selected.Add(go);
        SetSelectedVisual(go, true);
    }

    public GameObject? FindSelectableAtWorld(Vector2 world)
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Entities == null) return null;

        GameObject? bestUnit = null;
        var bestUnitDist = ClickPickRadius * ClickPickRadius;
        GameObject? bestBuilding = null;
        var bestBuildingDist = float.MaxValue;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (!IsSelectable(entity)) continue;
            var transform = entity.GetComponent<TransformComponent>();
            if (transform == null) continue;
            // Units win over buildings when overlapping.
            if (entity.GetComponent<UnitController>() != null)
            {
                var dist = Vector2.DistanceSquared(world, transform.WorldPosition);
                if (dist <= bestUnitDist)
                {
                    bestUnitDist = dist;
                    bestUnit = entity;
                }
            }
            else
            {
                var producer = entity.GetComponent<Producer>();
                if (producer == null) continue;
                var map = RtsRuntimeUtil.GetActiveMap(scene);
                if (map != null && producer.PlacementCellX >= 0 && producer.PlacementCellY >= 0)
                {
                    var left = map.Origin.X + producer.PlacementCellX * map.TileSize;
                    var top = map.Origin.Y + producer.PlacementCellY * map.TileSize;
                    var right = left + producer.FootprintW * map.TileSize;
                    var bottom = top + producer.FootprintH * map.TileSize;
                    if (world.X >= left && world.X <= right && world.Y >= top && world.Y <= bottom)
                    {
                        var dist = Vector2.DistanceSquared(world, transform.WorldPosition);
                        if (dist < bestBuildingDist)
                        {
                            bestBuildingDist = dist;
                            bestBuilding = entity;
                        }
                    }
                }
                else
                {
                    var dist = Vector2.DistanceSquared(world, transform.WorldPosition);
                    if (dist <= ClickPickRadius * ClickPickRadius && dist < bestBuildingDist)
                    {
                        bestBuildingDist = dist;
                        bestBuilding = entity;
                    }
                }
            }
        }
        return bestUnit ?? bestBuilding;
    }

    public void SelectClickAtWorld(Vector2 world, bool additive)
    {
        var scene = gameObject?.ContextScene;
        var picked = FindSelectableAtWorld(world);
        if (picked != null)
        {
            SelectSingle(picked, additive);
            RtsRuntimeUtil.PlaySfx(scene, "SfxSelect");
            return;
        }

        if (!additive)
        {
            ClearSelection();
            return;
        }

        // Shift-click on ground adds buildings? No - keep selection.
    }

    public void SelectInRect(RectF worldRect, bool additive)
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Entities == null) return;

        var found = new List<GameObject>();
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (!IsSelectable(entity)) continue;
            var transform = entity.GetComponent<TransformComponent>();
            if (transform == null) continue;
            var pos = transform.WorldPosition;
            if (entity.GetComponent<Producer>() != null && entity.GetComponent<UnitController>() == null)
            {
                // Buildings select when their footprint overlaps the box.
                var producer = entity.GetComponent<Producer>()!;
                var map = RtsRuntimeUtil.GetActiveMap(scene);
                if (map != null && producer.PlacementCellX >= 0)
                {
                    var left = map.Origin.X + producer.PlacementCellX * map.TileSize;
                    var top = map.Origin.Y + producer.PlacementCellY * map.TileSize;
                    var rect = new RectF(left, top, producer.FootprintW * map.TileSize, producer.FootprintH * map.TileSize);
                    if (rect.Intersects(worldRect)) found.Add(entity);
                }
                continue;
            }
            if (worldRect.Contains(pos)) found.Add(entity);
        }

        if (!additive)
        {
            ClearSelection();
            foreach (var go in found)
            {
                if (_selected.Contains(go)) continue;
                _selected.Add(go);
                SetSelectedVisual(go, true);
            }
        }
        else
        {
            foreach (var go in found)
            {
                if (_selected.Contains(go))
                {
                    _selected.Remove(go);
                    SetSelectedVisual(go, false);
                }
                else
                {
                    _selected.Add(go);
                    SetSelectedVisual(go, true);
                }
            }
        }

        if (found.Count > 0)
            RtsRuntimeUtil.PlaySfx(scene, "SfxSelect");
    }

    public override void OnDestroy()
    {
        if (ReferenceEquals(Active, this)) Active = null;
    }
}

public readonly struct RectF
{
    public float X { get; }
    public float Y { get; }
    public float Width { get; }
    public float Height { get; }
    public float Right => X + Width;
    public float Bottom => Y + Height;

    public RectF(float x, float y, float width, float height)
    {
        X = x; Y = y; Width = width; Height = height;
    }

    public bool Contains(Vector2 p) => p.X >= X && p.X <= Right && p.Y >= Y && p.Y <= Bottom;

    public bool Intersects(RectF other)
        => X <= other.Right && Right >= other.X && Y <= other.Bottom && Bottom >= other.Y;
}
