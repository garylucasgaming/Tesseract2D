using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using System.ComponentModel;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 3 kinematic pathfinding end-to-end coverage: request → stepped
/// <see cref="GameScene.Update"/> → path built the NEXT frame → transform
/// reaches the target at <see cref="PathfinderComponent.MoveSpeed"/>, plus
/// mid-path retargeting, blocked/unreachable goals, the agent-overlap toggle,
/// <see cref="PathfinderComponent.ClearTarget"/> cancellation and the
/// ScriptComponentSystem "request in frame N, built frame N+1" contract.
/// Scene/map construction follows the TileMapColliderSystemTests fixture
/// pattern; movement is driven through <c>GameScene.Update</c> (the
/// pathfinding systems run in the FrameUpdate bucket).
/// </summary>
public class PathfindingIntegrationTests
{
    private const float Tile = 32f;
    private const float Dt = 1f / 60f;

    private static (GameScene Scene, Map Map, TileDataComponent Wall) CreateScene(int width = 10, int height = 10)
    {
        var scene = new GameScene();

        var wall = new TileDataComponent
        {
            AssetID = Guid.NewGuid(),
            DisplayName = "Wall",
            TileSize = (int)Tile,
            hasCollider = true,
        };
        var database = new Database
        {
            Name = "PathIntegrationDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[wall.AssetID] = wall;

        var map = new Map(width, height) { MapName = "PathIntegration", ContextScene = scene };
        map.TileDatabase = database;
        scene.SceneMaps = new BindingList<Map> { map };

        return (scene, map, wall);
    }

    private static void PaintWall(Map map, TileDataComponent wall, int x, int y)
        => map.SetTileData(x, y, (DataComponent)wall.Clone());

    private static Vector2 CellCenter(int x, int y) => new(x * Tile + Tile * 0.5f, y * Tile + Tile * 0.5f);

    private static GameObject SpawnAgent(GameScene scene, string name, int cellX, int cellY)
    {
        var go = scene.Spawn(name, cellX * Tile + Tile * 0.5f, cellY * Tile + Tile * 0.5f);
        go.AddComponent(new PathfinderComponent());
        return go;
    }

    private static PathfinderComponent Pathfinder(GameObject go) => go.GetComponent<PathfinderComponent>()!;

    private static TransformComponent Transform(GameObject go) => go.GetComponent<TransformComponent>()!;

    /// <summary>Steps <c>GameScene.Update</c> until the state changes away from <paramref name="from"/>, with a hard cap.</summary>
    private static int RunUntil(GameScene scene, PathfinderComponent pathfinder, PathState from, int maxFrames)
    {
        for(var frames = 0; frames < maxFrames; frames++)
        {
            scene.Update(Dt, playModeActive: true);
            if(pathfinder.State != from)
                return frames + 1;
        }
        return maxFrames + 1; // caller asserts state; timeout shows up as a state mismatch
    }

    [Fact]
    public void RequestPath_BuildsNextFrame_AgentArrivesAtTargetAtMoveSpeed()
    {
        var (scene, _, _) = CreateScene();
        var agent = SpawnAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent);
        var target = CellCenter(8, 1); // (272, 48): 224 px of straight travel

        PathResult? completed = null;
        pathfinder.PathCompleted += result => completed = result;

        // Idle warm-up frame: no pending request yet.
        scene.Update(Dt, playModeActive: true);

        pathfinder.RequestPath(target);
        Assert.Equal(PathState.Pending, pathfinder.State);
        Assert.Empty(pathfinder.CurrentPath);

        // Frame N+1: path built, movement starts, no teleport.
        scene.Update(Dt, playModeActive: true);
        Assert.Equal(PathState.Following, pathfinder.State);
        Assert.NotEmpty(pathfinder.CurrentPath);
        Assert.Equal(CellCenter(1, 1), pathfinder.CurrentPath[0]);
        Assert.InRange(Transform(agent).WorldPosition.X, CellCenter(1, 1).X, CellCenter(1, 1).X + 2f);

        // Travel-time semantics: 224 px at 100 px/s ≈ 2.24 s ≈ 134 frames.
        var frames = RunUntil(scene, pathfinder, PathState.Following, 600);

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(target, Transform(agent).WorldPosition);
        Assert.InRange(frames, 128, 145);
        Assert.NotNull(completed);
        Assert.True(completed!.IsSuccess);
    }

    [Fact]
    public void MidPathRetarget_RepathsFromCurrentCell_NoTeleport_ArrivesAtNewTarget()
    {
        var (scene, _, _) = CreateScene();
        var agent = SpawnAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent);

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(8, 1));
        scene.Update(Dt, playModeActive: true);
        Assert.Equal(PathState.Following, pathfinder.State);

        // Walk ~1 s down the first path so the agent is mid-route (cell 4 area).
        for(var i = 0; i < 60; i++)
            scene.Update(Dt, playModeActive: true);
        var positionBefore = Transform(agent).WorldPosition;

        // Retarget while Following → Pending, rebuilt from the CURRENT cell.
        pathfinder.RequestPath(CellCenter(1, 8));
        Assert.Equal(PathState.Pending, pathfinder.State);

        var maxStep = 100f * Dt * 1.05f;
        var current = positionBefore;
        for(var frames = 0; frames < 600 && pathfinder.State != PathState.Completed; frames++)
        {
            var wasFollowing = pathfinder.State == PathState.Following;
            scene.Update(Dt, playModeActive: true);
            var now = Transform(agent).WorldPosition;
            // The arrival frame snaps to the final waypoint (up to
            // StoppingDistance); every pure movement frame must be bounded.
            if(wasFollowing && pathfinder.State == PathState.Following)
                Assert.True(Vector2.Distance(now, current) <= maxStep,
                    $"teleport detected: {current} → {now}");
            current = now;
        }

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(CellCenter(1, 8), Transform(agent).WorldPosition);

        // The rebuilt path starts at the agent's own cell center (current cell).
        var grid = new NavigationGrid(scene.ActiveMap);
        var startCell = grid.WorldToCell(positionBefore)!.Value;
        Assert.Equal(grid.CellToWorld(startCell), pathfinder.CurrentPath[0]);
    }

    [Fact]
    public void BlockedGoal_StopsNextToWall_AndFiresCompleted()
    {
        var (scene, map, wall) = CreateScene();
        PaintWall(map, wall, 4, 1);

        var agent = SpawnAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent);
        var wallCenter = CellCenter(4, 1);

        PathResult? completed = null;
        pathfinder.PathCompleted += result => completed = result;

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(wallCenter);
        scene.Update(Dt, playModeActive: true);
        Assert.Equal(PathState.Following, pathfinder.State);

        RunUntil(scene, pathfinder, PathState.Following, 600);

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.NotNull(completed);
        Assert.True(completed!.IsSuccess);

        // Ends on a walkable cell right next to the wall (nearest-walkable
        // ring search), never inside the blocked cell itself.
        var grid = new NavigationGrid(map);
        var finalCell = grid.WorldToCell(Transform(agent).WorldPosition)!.Value;
        Assert.NotEqual(new Point(4, 1), finalCell);
        Assert.True(grid.IsWalkable(finalCell.X, finalCell.Y));
        Assert.InRange(Math.Abs(finalCell.X - 4) + Math.Abs(finalCell.Y - 1), 1, 2);
        Assert.InRange(Vector2.Distance(Transform(agent).WorldPosition, wallCenter), 0f, Tile * 1.5f + 4f);
    }

    [Fact]
    public void UnreachableGoal_FailsAndFiresEvent_AgentDoesNotMove()
    {
        var (scene, map, wall) = CreateScene();
        // Full vertical wall splits the map: cells (4,0..9) solid.
        for(var y = 0; y < 10; y++)
            PaintWall(map, wall, 4, y);

        var agent = SpawnAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent);

        var failures = new List<PathResult>();
        pathfinder.PathCompleted += result => failures.Add(result);

        var position = Transform(agent).WorldPosition;
        scene.Update(Dt, playModeActive: true);

        pathfinder.RequestPath(CellCenter(8, 5));
        scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Failed, pathfinder.State);
        Assert.Empty(pathfinder.CurrentPath);
        Assert.Single(failures);
        Assert.False(failures[0].IsSuccess);

        for(var i = 0; i < 10; i++)
            scene.Update(Dt, playModeActive: true);
        Assert.Equal(position, Transform(agent).WorldPosition);
        Assert.Equal(PathState.Failed, pathfinder.State);
    }

    [Fact]
    public void AllowAgentOverlapFalse_ParkedAgentCellIsAvoided()
    {
        var (scene, _, _) = CreateScene();
        var parked = SpawnAgent(scene, "Parked", 4, 1);
        Pathfinder(parked).AllowAgentOverlap = false; // counts as an occupant

        var agent = SpawnAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent);
        pathfinder.AllowAgentOverlap = false;

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(8, 1));
        scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Following, pathfinder.State);
        var occupiedCenter = CellCenter(4, 1);
        Assert.DoesNotContain(occupiedCenter, pathfinder.CurrentPath);

        RunUntil(scene, pathfinder, PathState.Following, 600);

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(CellCenter(8, 1), Transform(agent).WorldPosition);
        Assert.Equal(CellCenter(4, 1), Transform(parked).WorldPosition); // parked agent untouched
    }

    [Fact]
    public void AllowAgentOverlapTrue_AgentWalksStraightThroughOccupiedCell()
    {
        var (scene, _, _) = CreateScene();
        var parked = SpawnAgent(scene, "Parked", 4, 1);

        var agent = SpawnAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent);
        // AllowAgentOverlap stays true (default).

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(8, 1));
        scene.Update(Dt, playModeActive: true);

        var grid = new NavigationGrid(scene.ActiveMap);
        var passedThrough = false;
        for(var frames = 0; frames < 600 && pathfinder.State != PathState.Completed; frames++)
        {
            scene.Update(Dt, playModeActive: true);
            var cell = grid.WorldToCell(Transform(agent).WorldPosition);
            if(cell == new Point(4, 1))
                passedThrough = true;
        }

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(CellCenter(8, 1), Transform(agent).WorldPosition);
        Assert.True(passedThrough, "overlap-enabled agent never entered the parked agent's cell");
        Assert.Equal(CellCenter(4, 1), Transform(parked).WorldPosition);
    }

    [Fact]
    public void ClearTarget_CancelsPendingRequest_AgentStaysIdle()
    {
        var (scene, _, _) = CreateScene();
        var agent = SpawnAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent);

        var events = new List<PathResult>();
        pathfinder.PathCompleted += result => events.Add(result);

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(8, 1));
        Assert.Equal(PathState.Pending, pathfinder.State);

        pathfinder.ClearTarget();
        Assert.Equal(PathState.Idle, pathfinder.State);
        Assert.Empty(pathfinder.CurrentPath);

        for(var i = 0; i < 10; i++)
            scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Idle, pathfinder.State);
        Assert.Equal(CellCenter(1, 1), Transform(agent).WorldPosition);
        Assert.Empty(events); // a cancelled pending request never fires
    }

    /// <summary>
    /// Script-substitute for the motivating "click → RequestPath" user flow
    /// (no natural example-script home exists in this repo and MockGame is a
    /// frozen sentinel): a tiny ScriptComponent that requests a path in
    /// Start(), proving via ScriptComponentSystem that a request made during
    /// frame N is built in frame N+1.
    /// </summary>
    private sealed class ClickToMoveScript : ScriptComponent
    {
        public Vector2 ClickTarget;

        public override void Start()
        {
            gameObject.GetComponent<PathfinderComponent>()?.RequestPath(ClickTarget);
        }
    }

    [Fact]
    public void ScriptRequestInFrameN_IsBuiltFrameNPlus1_AndAgentArrives()
    {
        var (scene, _, _) = CreateScene();
        var agent = SpawnAgent(scene, "Agent", 1, 1);
        agent.AddComponent(new ClickToMoveScript { ClickTarget = CellCenter(8, 1) });
        var pathfinder = Pathfinder(agent);

        PathResult? completed = null;
        pathfinder.PathCompleted += result => completed = result;

        // Frame N: ScriptComponentSystem (registered AFTER the pathfinding
        // systems) runs Start() and queues the request — the pathfinding
        // systems already ran this frame, so the state stays Pending.
        scene.Update(Dt, playModeActive: true);
        Assert.Equal(PathState.Pending, pathfinder.State);

        // Frame N+1: path built, movement begins.
        scene.Update(Dt, playModeActive: true);
        Assert.Equal(PathState.Following, pathfinder.State);
        Assert.NotEmpty(pathfinder.CurrentPath);

        RunUntil(scene, pathfinder, PathState.Following, 600);

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(CellCenter(8, 1), Transform(agent).WorldPosition);
        Assert.NotNull(completed);
        Assert.True(completed!.IsSuccess);
    }

    // ------------------------------------------------------------------
    // Phase 4: LOS smoothing default-on validation (component
    // PathSmoothing defaults to true → AStarOptions.SmoothPath)
    // ------------------------------------------------------------------

    [Fact]
    public void PathSmoothingDefaultOn_OpenCorridorYieldsReducedWaypoints()
    {
        var (scene, _, _) = CreateScene();
        var agent = SpawnAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent); // PathSmoothing stays true (default)

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(8, 8));
        scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Following, pathfinder.State);

        // Same query with smoothing off for comparison: the raw staircase.
        var grid = new NavigationGrid(scene.ActiveMap);
        var raw = AStarPathfinder.FindPath(grid, new Point(1, 1), new Point(8, 8));
        Assert.True(raw.IsSuccess);
        Assert.True(pathfinder.CurrentPath.Count < raw.Cells.Count,
            $"expected reduced waypoints, got {pathfinder.CurrentPath.Count} vs raw {raw.Cells.Count}");
        // The whole diagonal staircase collapses to start + goal.
        Assert.Equal(2, pathfinder.CurrentPath.Count);
        Assert.Equal(CellCenter(1, 1), pathfinder.CurrentPath[0]);
        Assert.Equal(CellCenter(8, 8), pathfinder.CurrentPath[^1]);

        // Smoothing must not change the outcome: still arrives at the target.
        RunUntil(scene, pathfinder, PathState.Following, 600);
        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(CellCenter(8, 8), Transform(agent).WorldPosition);
    }

    [Fact]
    public void PathSmoothingOn_RoutesAroundWall_NoClippingOfBlockedCells()
    {
        var (scene, map, wall) = CreateScene();
        for (var y = 0; y <= 6; y++)
            PaintWall(map, wall, 4, y); // vertical wall, opening below row 6

        var agent = SpawnAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent); // smoothing stays on (default)

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(8, 1));
        scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Following, pathfinder.State);

        // Structural: every merged straight segment may only step through
        // walkable base-grid cells (waypoints are cell centers, so converting
        // them back yields the exact segment cells).
        var grid = new NavigationGrid(scene.ActiveMap);
        var wallCell = grid.WorldToCell(CellCenter(4, 1));
        Assert.NotNull(wallCell);
        Assert.False(grid.IsWalkable(wallCell!.Value.X, wallCell.Value.Y), "wall setup broken");
        for (var i = 0; i < pathfinder.CurrentPath.Count - 1; i++)
        {
            var a = grid.WorldToCell(pathfinder.CurrentPath[i])!.Value;
            var b = grid.WorldToCell(pathfinder.CurrentPath[i + 1])!.Value;
            foreach (var cell in BresenhamCells(a, b))
                Assert.True(grid.IsWalkable(cell.X, cell.Y),
                    $"smoothed segment {a}→{b} clips blocked cell {cell}");
        }

        // Behavioral: the agent never stands inside a wall while following.
        for (var frames = 0; frames < 900 && pathfinder.State == PathState.Following; frames++)
        {
            scene.Update(Dt, playModeActive: true);
            var cell = grid.WorldToCell(Transform(agent).WorldPosition);
            if (cell.HasValue)
                Assert.True(grid.IsWalkable(cell.Value.X, cell.Value.Y),
                    $"agent entered blocked cell {cell.Value}");
        }

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(CellCenter(8, 1), Transform(agent).WorldPosition);
    }

    /// <summary>Bresenham cell walk between two cells, endpoints included.</summary>
    private static IEnumerable<Point> BresenhamCells(Point a, Point b)
    {
        var x = a.X;
        var y = a.Y;
        var dx = Math.Abs(b.X - a.X);
        var dy = Math.Abs(b.Y - a.Y);
        var sx = a.X < b.X ? 1 : -1;
        var sy = a.Y < b.Y ? 1 : -1;
        var error = dx - dy;
        while (true)
        {
            yield return new Point(x, y);
            if (x == b.X && y == b.Y)
                yield break;

            var doubled = 2 * error;
            if (doubled > -dy)
            {
                error -= dy;
                x += sx;
            }

            if (doubled < dx)
            {
                error += dx;
                y += sy;
            }
        }
    }

    // ------------------------------------------------------------------
    // Phase 4: overlap-toggle edge cases (AllowAgentOverlap == false)
    // ------------------------------------------------------------------

    [Fact]
    public void AllowAgentOverlapFalse_TwoSimultaneousMoversTargetingEachOthersCells_NoCrashNoSoftlock()
    {
        var (scene, _, _) = CreateScene();
        var a = SpawnAgent(scene, "A", 1, 1);
        var b = SpawnAgent(scene, "B", 8, 1);
        var pathA = Pathfinder(a);
        var pathB = Pathfinder(b);
        pathA.AllowAgentOverlap = false;
        pathB.AllowAgentOverlap = false;

        scene.Update(Dt, playModeActive: true);
        pathA.RequestPath(CellCenter(8, 1));
        pathB.RequestPath(CellCenter(1, 1));

        // Decision-8 caveat: there are NO cell reservations, so simultaneous
        // movers may touch (even swap through each other) for a frame. What
        // must hold: no crash, no softlock, and both agents eventually
        // complete at their requested targets.
        for (var frames = 0; frames < 900 &&
             (pathA.State != PathState.Completed || pathB.State != PathState.Completed); frames++)
        {
            scene.Update(Dt, playModeActive: true);
            Assert.True(pathA.State is PathState.Following or PathState.Pending or PathState.Completed,
                $"agent A stranded in {pathA.State}");
            Assert.True(pathB.State is PathState.Following or PathState.Pending or PathState.Completed,
                $"agent B stranded in {pathB.State}");
        }

        Assert.Equal(PathState.Completed, pathA.State);
        Assert.Equal(PathState.Completed, pathB.State);
        Assert.Equal(CellCenter(8, 1), Transform(a).WorldPosition);
        Assert.Equal(CellCenter(1, 1), Transform(b).WorldPosition);
    }

    [Fact]
    public void AllowAgentOverlapFalse_AgentStandingOnRequestedGoal_GoalStaysEnterable()
    {
        var (scene, _, _) = CreateScene();
        var parked = SpawnAgent(scene, "Parked", 8, 1);
        Pathfinder(parked).AllowAgentOverlap = false; // counts as an occupant

        var agent = SpawnAgent(scene, "Agent", 1, 1);
        var pathfinder = Pathfinder(agent);
        pathfinder.AllowAgentOverlap = false;

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(8, 1));
        scene.Update(Dt, playModeActive: true);

        // Decision-8 caveat as implemented: goal resolution runs on the BASE
        // grid (before any overlay exists) and the overlay exempts the goal
        // cell, so a standing agent does NOT trigger the nearest-walkable
        // fallback — the goal stays enterable (no reservations) and the mover
        // paths onto the occupied goal cell.
        Assert.Equal(PathState.Following, pathfinder.State);
        Assert.Equal(CellCenter(8, 1), pathfinder.CurrentPath[^1]);

        RunUntil(scene, pathfinder, PathState.Following, 600);

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(CellCenter(8, 1), Transform(agent).WorldPosition);
        Assert.Equal(CellCenter(8, 1), Transform(parked).WorldPosition);
    }

    [Fact]
    public void RequestPathToOwnCurrentCell_CompletesImmediately()
    {
        var (scene, _, _) = CreateScene();
        var agent = SpawnAgent(scene, "Agent", 3, 3);
        var pathfinder = Pathfinder(agent);
        pathfinder.AllowAgentOverlap = false; // self cell is filtered from its own overlay

        PathResult? completed = null;
        pathfinder.PathCompleted += result => completed = result;

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(3, 3));
        scene.Update(Dt, playModeActive: true); // build + arrival in one frame

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(CellCenter(3, 3), Transform(agent).WorldPosition);
        Assert.NotNull(completed);
        Assert.True(completed!.IsSuccess);
    }
}
