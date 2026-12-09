using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Shared path-BUILDING logic for the two pathfinding movement systems
    /// (<see cref="KinematicPathfindingSystem"/>,
    /// <see cref="PhysicsPathfindingSystem"/> — one component, two systems,
    /// planning decision 2). Per-frame flow:
    ///
    /// 1. Grid upkeep — the <see cref="NavigationGrid"/> walkability snapshot of
    ///    the ActiveMap is cached across frames and rebuilt ONLY when
    ///    <see cref="Map.Version"/> changes. <c>SceneMaps.Count</c> is checked
    ///    before touching <c>ActiveMap</c>: its getter falls back to a freshly
    ///    allocated throwaway Map when the scene has no maps, and that instance
    ///    must never be trusted as a cache key.
    /// 2. Path building — one pending request per agent (request id vs. the
    ///    consumed cursor): the target is clamped onto the grid, a blocked goal
    ///    is resolved via <see cref="AStarPathfinder.FindNearestWalkableCell"/>
    ///    (nothing walkable in reach → Failed + event), then
    ///    <see cref="AStarPathfinder.FindPath"/> runs with the component's LIVE
    ///    settings (decision 5: re-read every request, never cached), and the
    ///    result cells are converted to world waypoints via
    ///    <see cref="NavigationGrid.CellToWorld"/>.
    /// 3. Movement — the abstract step below. Retargeting mid-path re-paths
    ///    from the agent's CURRENT cell with no teleport reset, because every
    ///    request is built from the live <see cref="TransformComponent"/>.
    /// </summary>
    public abstract class PathfindingSystemBase : GameSystem
    {
        private NavigationGrid? _grid;
        private Map? _gridMap;
        private int _gridVersion = -1;

        public override IComponentQuery RequiredComponents { get; set; } = null!;

        /// <summary>
        /// The cached walkability snapshot, valid after a successful grid-upkeep
        /// pass (movement systems read it for e.g. local occupancy checks).
        /// </summary>
        protected NavigationGrid Grid => _grid!;

        /// <summary>
        /// Movement step of the concrete system. Called every frame after path
        /// building; concrete systems re-filter entities themselves (per-entity
        /// <c>isEnabled</c> and movement-mode checks), because the explicit
        /// movement-mode override is runtime state no component query can
        /// express.
        /// </summary>
        protected abstract void MoveAgents(HashSet<GameObject> gameObjects, float deltaTime);

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if(!UpdateNavigationGrid())
                return;

            BuildPendingPaths(gameObjects);
            MoveAgents(gameObjects, deltaTime);
        }

        // ------------------------------------------------------------------
        // 1. Grid upkeep
        // ------------------------------------------------------------------

        private bool UpdateNavigationGrid()
        {
            var scene = ContextScene;
            var maps = scene?.SceneMaps;
            if(maps == null || maps.Count == 0)
            {
                _grid = null;
                _gridMap = null;
                _gridVersion = -1;
                return false;
            }

            // Guard SceneMaps.Count FIRST (above): ActiveMap's getter allocates
            // a throwaway fallback Map when the scene has no maps — never trust
            // it blindly as a cache key.
            var map = scene!.ActiveMap;
            if(map == null)
                return false;

            if(!ReferenceEquals(_gridMap, map))
            {
                _gridMap = map;
                _grid = new NavigationGrid(map);
                _gridVersion = map.Version;
                return true;
            }

            if(_grid != null && map.Version != _gridVersion)
            {
                _gridVersion = map.Version;
                _grid.Rebuild();
            }

            return _grid != null;
        }

        // ------------------------------------------------------------------
        // 2. Path building
        // ------------------------------------------------------------------

        private void BuildPendingPaths(HashSet<GameObject> gameObjects)
        {
            var grid = _grid!;

            // Agent-overlap overlay (decision 8): only materialized when at
            // least one agent runs with AllowAgentOverlap == false. Honest
            // caveats (kept as promises, not reservations): simultaneous movers
            // can still touch for a frame, and an agent standing ON the goal
            // leaves it reachable — goal resolution runs on the base grid and
            // the standing agent itself is filtered out of the overlay.
            List<(PathfinderComponent Agent, Point Cell)>? occupants = null;

            foreach(var go in gameObjects)
            {
                var pathfinder = go.GetComponent<PathfinderComponent>();
                if(pathfinder == null || !pathfinder.isEnabled)
                    continue;

                if(pathfinder.AllowAgentOverlap)
                    continue;

                var transform = go.GetComponent<TransformComponent>();
                if(transform == null)
                    continue;

                var cell = grid.WorldToCell(transform.WorldPosition);
                if(cell.HasValue)
                    (occupants ??= new List<(PathfinderComponent, Point)>()).Add((pathfinder, cell.Value));
            }

            foreach(var go in gameObjects)
            {
                var pathfinder = go.GetComponent<PathfinderComponent>();
                if(pathfinder == null || !pathfinder.isEnabled)
                    continue;

                if(pathfinder.RequestId <= pathfinder.LastProcessedRequestId)
                    continue; // nothing pending for this agent

                BuildPath(go, pathfinder, occupants);
                pathfinder.LastProcessedRequestId = pathfinder.RequestId;
            }
        }

        private void BuildPath(GameObject go, PathfinderComponent pathfinder, List<(PathfinderComponent Agent, Point Cell)>? occupants)
        {
            var grid = _grid!;

            var transform = go.GetComponent<TransformComponent>();
            if(transform == null)
            {
                Fail(pathfinder, "agent has no TransformComponent");
                return;
            }

            // The path always starts from the agent's CURRENT cell: retargeting
            // mid-path re-paths from here, no teleport reset.
            var startCell = grid.WorldToCell(transform.WorldPosition);
            if(startCell == null)
            {
                Fail(pathfinder, "agent is off the ActiveMap grid");
                return;
            }

            var goalCell = ResolveGoalCell(grid, pathfinder.TargetPosition);

            // Blocked goal: ring-search the nearest walkable cell (decision 10 —
            // clicking "on the wall" stops the agent next to the wall). Nothing
            // walkable within reach → Failed + event.
            if(!grid.IsWalkable(goalCell.X, goalCell.Y))
            {
                var resolved = AStarPathfinder.FindNearestWalkableCell(grid, goalCell);
                if(resolved == null)
                {
                    Fail(pathfinder, $"goal cell ({goalCell.X}, {goalCell.Y}) has no walkable cell within reach");
                    return;
                }
                goalCell = resolved.Value;
            }

            var start = startCell.Value;
            // Agent stuck inside a wall (physics push, tile painted under it,
            // ...): start from the nearest walkable cell instead of failing —
            // A* requires walkable endpoints.
            if(!grid.IsWalkable(start.X, start.Y))
            {
                var resolved = AStarPathfinder.FindNearestWalkableCell(grid, start);
                if(resolved == null)
                {
                    Fail(pathfinder, $"agent cell ({start.X}, {start.Y}) has no walkable cell within reach");
                    return;
                }
                start = resolved.Value;
            }

            // Options from the component's LIVE settings on every request.
            var options = new AStarOptions
            {
                AllowDiagonals = pathfinder.AllowDiagonals,
                SmoothPath = pathfinder.PathSmoothing,
            };

            if(!pathfinder.AllowAgentOverlap && occupants != null)
                options.ExtraBlockedCells = CollectOverlay(occupants, pathfinder);

            var result = AStarPathfinder.FindPath(grid, start, goalCell, options);
            if(!result.IsSuccess)
            {
                Fail(pathfinder, $"no route from ({start.X}, {start.Y}) to ({goalCell.X}, {goalCell.Y})", result);
                return;
            }

            var waypoints = new Vector2[result.Cells.Count];
            for(var i = 0; i < result.Cells.Count; i++)
                waypoints[i] = grid.CellToWorld(result.Cells[i]);

            pathfinder.SetSystemPath(waypoints, result);
            pathfinder.SetSystemState(PathState.Following);
        }

        /// <summary>
        /// Clamps the requested scene-space target onto the grid: on-map targets
        /// map via <see cref="NavigationGrid.WorldToCell"/>, off-map points
        /// clamp into the nearest in-bounds cell (Square/DualGrid reject
        /// negative map-relative coordinates, so clamping — not truncation — is
        /// what a "click beyond the edge" wants). Blocking is resolved by the
        /// caller via the nearest-walkable ring search.
        /// </summary>
        private static Point ResolveGoalCell(NavigationGrid grid, Vector2 target)
        {
            var mapped = grid.WorldToCell(target);
            if(mapped.HasValue)
                return mapped.Value;

            var relative = target - grid.Map.Origin;
            var tile = MathF.Max(1f, grid.Map.TileSize);
            var x = Math.Clamp((int)MathF.Floor(relative.X / tile), 0, grid.Width - 1);
            var y = Math.Clamp((int)MathF.Floor(relative.Y / tile), 0, grid.Height - 1);
            return new Point(x, y);
        }

        /// <summary>Cells occupied by OTHER agents; the requesting agent's own cell is never part of its own overlay.</summary>
        private static IReadOnlyCollection<Point> CollectOverlay(List<(PathfinderComponent Agent, Point Cell)> occupants, PathfinderComponent self)
        {
            var overlay = new List<Point>(occupants.Count);
            foreach(var (agent, cell) in occupants)
            {
                if(!ReferenceEquals(agent, self))
                    overlay.Add(cell);
            }
            return overlay;
        }

        /// <summary>
        /// Marks the request failed and fires
        /// <see cref="PathfinderComponent.PathCompleted"/> with the empty result.
        /// </summary>
        private static void Fail(PathfinderComponent pathfinder, string reason, PathResult? result = null)
        {
            pathfinder.SetSystemPath(Array.Empty<Vector2>(), result ?? PathResult.Failed());
            pathfinder.SetSystemState(PathState.Failed);
            pathfinder.RaisePathCompleted();
        }
    }
}
