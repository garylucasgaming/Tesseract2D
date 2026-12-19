#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Gameplay.Pathfinding;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Point-and-click player movement over the multi-z Survival world. Left click
/// converts screen -> world through the active camera, picks the displayed
/// slice/cell under the cursor (top slice first), runs layered A* from the
/// player's real (x, y, z) to the clicked (x, y, z) and walks the waypoint
/// list. Moving between non-adjacent z levels requires slope cells flagged
/// with <see cref="TileDataComponent.IsSlope"/> (set during worldgen), so the
/// player's real z changes only while walking a slope, never when the view z
/// changes via <see cref="ZLevelController"/>.
/// <para>
/// UI pointer capture (doc 35 §2.5): a press edge that landed inside an
/// interactive UI element is consumed by <c>UIInputSystem</c> and ignored here,
/// so clicking the HUD never also moves the player.
/// </para>
/// </summary>
public class ClickMoveController : ScriptComponent
{
    public float MoveSpeed { get; set; } = 120f;

    public bool Moving { get; private set; }
    public int DestinationZ { get; private set; } = -1;
    public Point DestinationCell { get; private set; }
    public string LastMessage { get; private set; } = string.Empty;
    public List<LayeredCell> CurrentPath { get; private set; } = new();

    private GameObject? PlayerEntity => SurvivalRuntimeUtil.GetPlayer(gameObject?.ContextScene);

    public int PlayerZ => PlayerEntity?.GetComponent<ZLevelComponent>()?.Z ?? SurvivalWorldSource.SurfaceZ;
    public int PathCellCount => CurrentPath.Count;
    public int PathIndex => _pathIndex;

    private float FrameDt => DeltaTime;
    private bool _started;
    private List<LayeredCell> _path = new();
    private int _pathIndex;
    private StatsController? _statsController;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
        _started = true;
        ResyncFromComponent();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Context?.PlayState != true)
            return;

        // Professional shell (plan doc 35 §8): no move orders or movement
        // while the pause overlay owns gameplay.
        if(SurvivalRuntimeUtil.IsPaused(scene))
            return;
        if(!_started)
            Start();

        // A press edge consumed by UI hit-testing (Input.WasPointerConsumedByUI,
        // doc 35 §2.5) never reaches the world: clicking a HUD element must not
        // also issue a move order.
        if(Input.WasPressed(MouseButton.Left) && !Input.WasPointerConsumedByUI(MouseButton.Left))
            HandleClickAtMouse();

        StepMovement(FrameDt);
    }

    public void ResyncFromComponent()
    {
        var player = PlayerEntity;
        var zLevel = player?.GetComponent<ZLevelComponent>();
        if(zLevel == null)
            return;
        if(zLevel.Z == 0 && zLevel.LogicalPosition == Vector2.Zero && player != null)
        {
            var transform = player.GetComponent<TransformComponent>();
            if(transform != null)
                zLevel.LogicalPosition = transform.WorldPosition;
        }
        _path.Clear();
        CurrentPath = new List<LayeredCell>();
        _pathIndex = 0;
        Moving = false;
    }

    public void Stop()
    {
        _path.Clear();
        _pathIndex = 0;
        Moving = false;
    }

    /// <summary>Simulated/scripted click in display-world coordinates.</summary>
    public bool MoveToWorldPoint(Vector2 displayWorldPoint)
    {
        if(!TryResolveClickedCell(displayWorldPoint, out var x, out var y, out var z))
        {
            LastMessage = "Click was outside the displayed slice stack";
            return false;
        }
        return MoveToCell(x, y, z);
    }

    /// <summary>
    /// Resolves the displayed slice/cell under a world point. Checks stack
    /// slots top (current view z) to bottom so exposed lower-slice edges are
    /// clickable.
    /// </summary>
    public bool TryResolveClickedCell(Vector2 displayWorldPoint, out int cellX, out int cellY, out int cellZ)
    {
        cellX = cellY = cellZ = 0;
        var scene = gameObject?.ContextScene;
        var source = SurvivalRuntimeUtil.GetWorldSource(scene);
        if(scene?.SceneMaps == null || source == null)
            return false;

        var slotCount = Math.Min(ZLevelController.DefaultDisplaySlotCount, scene.SceneMaps.Count);
        for(var slot = 0; slot < slotCount; slot++)
        {
            var map = scene.SceneMaps[slot];
            if(map == null || !map.IsEnabled || map.TileSource != source)
                continue;
            var relative = displayWorldPoint - map.Origin;
            var tile = MathF.Max(1f, map.TileSize);
            var x = (int)MathF.Floor(relative.X / tile);
            var y = (int)MathF.Floor(relative.Y / tile);
            if(x < 0 || x >= source.Width || y < 0 || y >= source.Height)
                continue;
            var z = map.SliceZ;
            if(z < 0 || z >= SurvivalWorldSource.LayerCount)
                continue;
            cellX = x;
            cellY = y;
            cellZ = z;
            return true;
        }
        return false;
    }

    private bool HandleClickAtMouse()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null)
            return false;
        var session = scene.Session;
        var camera = scene.HasActiveCamera ? scene.ActiveCamera : session?.EditorCamera;
        var viewport = session?.Viewport;
        if(camera == null || viewport == null || viewport.Value.Width <= 0 || viewport.Value.Height <= 0)
        {
            LastMessage = "No active camera/viewport for click";
            return false;
        }
        var world = camera.ScreenToWorld(Input.MousePosition, viewport.Value);
        return MoveToWorldPoint(world);
    }

    /// <summary>Point-and-click destination in logical cells/layer; runs layered A*.</summary>
    public bool MoveToCell(int x, int y, int z)
    {
        var scene = gameObject?.ContextScene;
        var source = SurvivalRuntimeUtil.GetWorldSource(scene);
        var zLevel = PlayerEntity?.GetComponent<ZLevelComponent>();
        if(scene == null || source == null || zLevel == null)
            return false;

        if(!source.InBounds(x, y, z))
        {
            LastMessage = $"Destination ({x}, {y}) z{z} is outside the world";
            return false;
        }
        if(!source.IsWalkable(x, y, z))
        {
            LastMessage = $"Destination ({x}, {y}) z{z} is not walkable";
            return false;
        }

        var startCell = source.WorldToCell(zLevel.LogicalPosition)
            ?? new Point(Math.Clamp(x, 0, source.Width - 1), Math.Clamp(y, 0, source.Height - 1));
        var start = new LayeredCell(startCell.X, startCell.Y, zLevel.Z);
        var goal = new LayeredCell(x, y, z);
        if(!source.InBounds(start.X, start.Y, start.Z) || !source.IsWalkable(start.X, start.Y, start.Z))
        {
            LastMessage = $"Player cell ({start.X}, {start.Y}) z{start.Z} is not walkable";
            return false;
        }

        var navigation = source.GetNavigationGrid();
        var path = navigation.FindPath(start, goal);
        if(path == null || path.Count == 0)
        {
            LastMessage = $"No path from ({start.X}, {start.Y}) z{start.Z} to ({x}, {y}) z{z}";
            Stop();
            return false;
        }

        _path = path;
        CurrentPath = new List<LayeredCell>(path);
        _pathIndex = 0;
        DestinationCell = new Point(x, y);
        DestinationZ = z;
        Moving = path.Count > 1;
        LastMessage = Moving
            ? $"Moving to ({x}, {y}) z{z} ({path.Count} cells)"
            : $"Already at ({x}, {y}) z{z}";
        return true;
    }

    private void StepMovement(float deltaTime)
    {
        if(!Moving || _path.Count == 0)
            return;

        var scene = gameObject?.ContextScene;
        var source = SurvivalRuntimeUtil.GetWorldSource(scene);
        var player = PlayerEntity;
        var zLevel = player?.GetComponent<ZLevelComponent>();
        if(scene == null || source == null || zLevel == null || player == null)
        {
            Stop();
            return;
        }

        var logical = zLevel.LogicalPosition;
        // doc 35 §6.4: purchased MoveSpeed stat drives effective movement.
        // The stat is an absolute px/s value (Stats.database MoveSpeed starts
        // at 120, matching the authored fallback); the cached StatsController
        // avoids a per-frame scene scan.
        var stats = _statsController;
        if(stats == null || stats.gameObject == null || stats.gameObject._isDestroyed)
        {
            stats = SurvivalRuntimeUtil.FindComponent<StatsController>(scene);
            _statsController = stats;
        }
        var statSpeed = stats?.MoveSpeed ?? 0f;
        var speed = statSpeed > 0f ? statSpeed : MathF.Max(0f, MoveSpeed);
        var remaining = speed * deltaTime;
        while(remaining > 0f && _pathIndex < _path.Count)
        {
            var waypoint = _path[_pathIndex];
            var target = SurvivalRuntimeUtil.LogicalCellCenter(waypoint.X, waypoint.Y, source.TileSize);
            var delta = target - logical;
            var distance = delta.Length();
            if(distance <= 0.001f)
            {
                zLevel.Z = waypoint.Z;
                _pathIndex++;
                continue;
            }

            var step = MathF.Min(remaining, distance);
            logical += delta / distance * step;
            remaining -= step;
            if(step >= distance - 0.001f)
            {
                logical = target;
                zLevel.Z = waypoint.Z;
                _pathIndex++;
            }
        }

        zLevel.LogicalPosition = logical;
        SurvivalRuntimeUtil.ApplyDisplay(scene, player, zLevel.Z, logical);
        if(_pathIndex >= _path.Count)
        {
            Moving = false;
            LastMessage = $"Arrived at ({DestinationCell.X}, {DestinationCell.Y}) z{DestinationZ}";
        }
    }
}
