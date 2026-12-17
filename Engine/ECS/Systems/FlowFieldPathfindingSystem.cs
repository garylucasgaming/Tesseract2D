using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Shared-flow-field group movement. Maintains one <see cref="NavigationGrid"/>
    /// snapshot (same <c>Map.Version</c> rebuild contract as
    /// <see cref="PathfindingSystemBase"/>), one cached <see cref="FlowField"/>
    /// per target cell (rebuilt when the grid changes and dropped when its last
    /// subscriber detaches), and advances followers kinematically along the
    /// field gradient. Registered after the A* pathfinding pair and before
    /// <c>ScriptComponentSystem</c>.
    /// </summary>
    public class FlowFieldPathfindingSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; } = null!;

        private NavigationGrid? _grid;
        private Map? _gridMap;
        private int _gridVersion = -1;
        private readonly Dictionary<Point, FlowField> _fields = new();
        private readonly HashSet<Point> _subscribedTargets = new();
        private readonly List<GameObject> _agents = new();

        public FlowFieldPathfindingSystem()
        {
            RequiredComponents = Query.Has<FlowFieldComponent>().And<TransformComponent>();
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
            UsedInEditor = false;
        }

        /// <summary>Currently cached fields keyed by their resolved walkable target cell (debug/minimap overlays).</summary>
        public IReadOnlyDictionary<Point, FlowField> ActiveFields => _fields;

        /// <summary>True when a field exists for the given resolved target cell.</summary>
        public bool TryGetField(Point targetCell, out FlowField field)
            => _fields.TryGetValue(targetCell, out field!);

        /// <summary>Field count after the last update (diagnostics/tests).</summary>
        public int FieldCount => _fields.Count;

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if(!UpdateNavigationGrid())
            {
                _fields.Clear();
                _subscribedTargets.Clear();
                return;
            }

            var grid = _grid!;
            _agents.Clear();
            _subscribedTargets.Clear();

            // First pass: resolve every active agent's target cell and mark
            // subscription so the shared fields can be built / kept alive.
            foreach(var go in gameObjects)
            {
                var agent = go.GetComponent<FlowFieldComponent>();
                if(agent == null || !agent.isEnabled)
                    continue;
                var transform = go.GetComponent<TransformComponent>();
                if(transform == null)
                    continue;

                if(agent.State == FlowFieldState.Idle)
                    continue;

                if(agent.RequestId <= agent.LastProcessedRequestId &&
                   agent.State == FlowFieldState.Pending)
                    continue; // cleared/consumed request, no work

                if(agent.State == FlowFieldState.Pending)
                {
                    var resolved = ResolveTargetCell(grid, agent);
                    if(resolved == null)
                    {
                        agent.LastProcessedRequestId = agent.RequestId;
                        agent.SetSystemState(FlowFieldState.Failed);
                        continue;
                    }
                    agent.SetResolvedTarget(FindWalkable(grid, resolved.Value), Vector2.Zero);
                    agent.LastProcessedRequestId = agent.RequestId;
                    agent.SetSystemState(FlowFieldState.Following);
                }
                else if(agent.State == FlowFieldState.Following && agent.HasWorldTarget)
                {
                    // World targets track the living grid (target can become blocked/unblocked).
                    var resolved = ResolveTargetCell(grid, agent);
                    if(resolved != null)
                        agent.SetResolvedTarget(FindWalkable(grid, resolved.Value), agent.CurrentDirection);
                }

                if(agent.State != FlowFieldState.Following && agent.State != FlowFieldState.Completed)
                    continue;

                var key = agent.ResolvedTargetCell;
                _subscribedTargets.Add(key);
                _agents.Add(go);
            }

            // Drop fields no longer referenced by any follower.
            if(_fields.Count > 0)
            {
                List<Point>? stale = null;
                foreach(var key in _fields.Keys)
                {
                    if(!_subscribedTargets.Contains(key))
                        (stale ??= new List<Point>()).Add(key);
                }
                if(stale != null)
                {
                    foreach(var key in stale)
                        _fields.Remove(key);
                }
            }

            // Build one field per target cell on demand.
            foreach(var key in _subscribedTargets)
            {
                if(_fields.ContainsKey(key))
                    continue;
                var options = new FlowFieldOptions { AllowDiagonals = true };
                foreach(var go in _agents)
                {
                    var candidate = go.GetComponent<FlowFieldComponent>();
                    if(candidate != null && candidate.ResolvedTargetCell == key)
                    {
                        options.AllowDiagonals = candidate.AllowDiagonals;
                        break;
                    }
                }
                var field = FlowFieldPathfinder.BuildField(grid, key, options);
                if(field != null)
                    _fields[key] = field;
            }

            // Second pass: move followers down the shared gradients.
            foreach(var go in _agents)
            {
                var agent = go.GetComponent<FlowFieldComponent>();
                if(agent == null || !agent.isEnabled)
                    continue;

                if(agent.State == FlowFieldState.Completed)
                    continue;

                var transform = go.GetComponent<TransformComponent>();
                if(transform == null)
                    continue;

                if(!_fields.TryGetValue(agent.ResolvedTargetCell, out var field))
                {
                    agent.SetSystemState(FlowFieldState.Failed);
                    continue;
                }

                var targetWorld = grid.CellToWorld(field.Target);
                var position = transform.WorldPosition;
                var toTarget = targetWorld - position;
                var distance = toTarget.Length();
                var stopping = MathF.Max(0f, agent.StoppingDistance);

                if(distance <= stopping)
                {
                    transform.WorldPosition = targetWorld;
                    agent.SetDirection(Vector2.Zero);
                    agent.SetSystemState(FlowFieldState.Completed);
                    continue;
                }

                var cell = grid.WorldToCell(position);
                if(cell == null)
                {
                    // Off-grid: steer straight toward the target cell as a recovery.
                    var step = MathF.Max(0f, agent.MoveSpeed) * deltaTime;
                    if(step >= distance)
                    {
                        transform.WorldPosition = targetWorld;
                        agent.SetDirection(Vector2.Zero);
                        agent.SetSystemState(FlowFieldState.Completed);
                    }
                    else if(distance > 0.0001f)
                    {
                        var dir = toTarget / distance;
                        transform.WorldPosition = position + dir * step;
                        agent.SetDirection(dir);
                    }
                    continue;
                }

                // Reached the target cell: finish on the cell centre so a
                // completed agent is not re-targeted by gradient noise.
                if(cell.Value == field.Target)
                {
                    transform.WorldPosition = targetWorld;
                    agent.SetDirection(Vector2.Zero);
                    agent.SetSystemState(FlowFieldState.Completed);
                    continue;
                }

                var direction = field.DirectionAt(cell.Value);
                if(direction.LengthSquared() < 0.0001f)
                {
                    // No gradient (unreachable / blocked start): fail cleanly.
                    agent.SetDirection(Vector2.Zero);
                    agent.SetSystemState(FlowFieldState.Failed);
                    continue;
                }

                var move = MathF.Max(0f, agent.MoveSpeed) * deltaTime;
                var next = position + direction * move;
                transform.WorldPosition = next;
                agent.SetDirection(direction);
            }
        }

        private bool UpdateNavigationGrid()
        {
            var scene = ContextScene;
            var maps = scene?.SceneMaps;
            if(maps == null || maps.Count == 0)
            {
                _grid = null;
                _gridMap = null;
                _gridVersion = -1;
                _fields.Clear();
                return false;
            }

            var map = scene!.ActiveMap;
            if(map == null)
                return false;

            var changed = false;
            if(!ReferenceEquals(_gridMap, map))
            {
                _gridMap = map;
                _grid = new NavigationGrid(map);
                _gridVersion = map.Version;
                changed = true;
            }
            else if(_grid != null && map.Version != _gridVersion)
            {
                _gridVersion = map.Version;
                _grid.Rebuild();
                changed = true;
            }

            // Living grid: every cached field is invalidated when the grid version bumps.
            if(changed)
                _fields.Clear();

            return _grid != null;
        }

        private static Point? ResolveTargetCell(NavigationGrid grid, FlowFieldComponent agent)
        {
            if(agent.HasWorldTarget)
            {
                var mapped = grid.WorldToCell(agent.WorldTarget);
                if(mapped.HasValue)
                    return mapped.Value;

                var relative = agent.WorldTarget - grid.Map.Origin;
                var tile = MathF.Max(1f, grid.Map.TileSize);
                var x = Math.Clamp((int)MathF.Floor(relative.X / tile), 0, grid.Width - 1);
                var y = Math.Clamp((int)MathF.Floor(relative.Y / tile), 0, grid.Height - 1);
                return new Point(x, y);
            }

            var target = agent.TargetCell;
            if((uint)target.X >= (uint)grid.Width || (uint)target.Y >= (uint)grid.Height)
                return null;
            return target;
        }

        private static Point FindWalkable(NavigationGrid grid, Point cell)
        {
            if(grid.IsWalkable(cell.X, cell.Y))
                return cell;
            var resolved = AStarPathfinder.FindNearestWalkableCell(grid, cell);
            return resolved ?? cell;
        }
    }
}
