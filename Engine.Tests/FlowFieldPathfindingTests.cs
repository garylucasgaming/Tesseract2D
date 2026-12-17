using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using System.ComponentModel;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Headless coverage for the doc-32 engine additions: pure flow-field builds
/// (integration costs, direction vectors, chokepoint routing), the shared
/// <see cref="FlowFieldPathfindingSystem"/> movement contract, kinematic
/// <see cref="AgentAvoidanceSystem"/> spacing, and the A* per-frame path
/// request budget.
/// </summary>
public sealed class FlowFieldPathfindingTests
{
    private const float Tile = 16f;
    private const float Dt = 1f / 60f;

    private static (GameScene Scene, Map Map, TileDataComponent Wall) CreateScene(int width, int height, params (int X, int Y)[] walls)
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);

        var wall = new TileDataComponent
        {
            AssetID = Guid.NewGuid(),
            DisplayName = "Wall",
            TileSize = (int)Tile,
            hasCollider = true,
        };
        var database = new Database
        {
            Name = "FlowFieldTestDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[wall.AssetID] = wall;

        var map = new Map(width, height) { MapName = "FlowFieldTest", ContextScene = scene, TileSize = (int)Tile };
        map.TileDatabase = database;
        scene.SceneMaps = new BindingList<Map> { map };

        foreach(var (x, y) in walls)
            map.SetTileData(x, y, (DataComponent)wall.Clone());

        return (scene, map, wall);
    }

    private static Vector2 CellCenter(int x, int y) => new(x * Tile + Tile * 0.5f, y * Tile + Tile * 0.5f);

    // ------------------------------------------------------------------
    // Pure field math
    // ------------------------------------------------------------------

    [Fact]
    public void BuildField_OpenGrid_HasExactCostsAndGradientDirections()
    {
        var (_, map, _) = CreateScene(6, 5);
        var grid = new NavigationGrid(map);
        var field = FlowFieldPathfinder.BuildField(grid, new Point(5, 0));

        Assert.NotNull(field);
        Assert.Equal(new Point(5, 0), field!.Target);
        Assert.Equal(0f, field.CostAt(5, 0), 3);
        Assert.Equal(1f, field.CostAt(4, 0), 3);
        Assert.Equal(2f, field.CostAt(3, 0), 3);
        Assert.Equal(0f, field.DirectionAt(5, 0).Length(), 3);
        Assert.Equal(new Vector2(1f, 0f), field.DirectionAt(4, 0));
        Assert.Equal(new Vector2(1f, 0f), field.DirectionAt(2, 0));

        // Target (5,0) → (4,1) is one diagonal step; (3,1) is diag + orthogonal (2.414 < 2*diag).
        Assert.Equal(FlowFieldPathfinder.DiagonalCost, field.CostAt(4, 1), 3);
        Assert.Equal(FlowFieldPathfinder.DiagonalCost + FlowFieldPathfinder.OrthogonalCost, field.CostAt(3, 1), 3);
        Assert.True(field.IsReachable(0, 4));

        // Out of bounds is unreachable / zero direction.
        Assert.False(field.IsReachable(-1, 0));
        Assert.False(field.IsReachable(6, 0));
        Assert.Equal(Vector2.Zero, field.DirectionAt(-1, 0));
    }

    [Fact]
    public void BuildField_RoutesThroughOnlyGapInWall()
    {
        // 9x5 map, vertical wall at x=4 with a single gap at y=2 (the "ford").
        var walls = new List<(int, int)>();
        for(var y = 0; y < 5; y++)
            if(y != 2)
                walls.Add((4, y));
        var (_, map, _) = CreateScene(9, 5, walls.ToArray());
        var grid = new NavigationGrid(map);

        var field = FlowFieldPathfinder.BuildField(grid, new Point(8, 0));
        Assert.NotNull(field);

        // Wall cells are unreachable.
        Assert.False(field!.IsReachable(4, 0));
        Assert.False(field.IsReachable(4, 4));

        // Walk a simulated agent by sampling the field from (0,0); it must pass through the gap (4,2).
        var cell = new Point(0, 0);
        var visitedGap = false;
        for(var step = 0; step < 40 && cell != field.Target; step++)
        {
            if(cell == new Point(4, 2))
                visitedGap = true;
            var dir = field.DirectionAt(cell);
            Assert.NotEqual(Vector2.Zero, dir);
            var next = new Point(
                cell.X + Math.Sign(MathF.Round(dir.X)),
                cell.Y + Math.Sign(MathF.Round(dir.Y)));
            Assert.True(grid.IsWalkable(next.X, next.Y));
            cell = next;
        }
        Assert.True(visitedGap);
        Assert.Equal(field.Target, cell);
    }

    [Fact]
    public void BuildField_BlockedTarget_ResolvesNearestWalkableAndNullOffGrid()
    {
        var (_, map, _) = CreateScene(5, 5, (2, 2));
        var grid = new NavigationGrid(map);

        var field = FlowFieldPathfinder.BuildField(grid, new Point(2, 2));
        Assert.NotNull(field);
        Assert.NotEqual(new Point(2, 2), field!.Target);
        Assert.True(grid.IsWalkable(field.Target.X, field.Target.Y));

        Assert.Null(FlowFieldPathfinder.BuildField(grid, new Point(-1, 0)));
        Assert.Null(FlowFieldPathfinder.BuildField(grid, new Point(5, 0)));
    }

    // ------------------------------------------------------------------
    // FlowFieldPathfindingSystem (shared fields + movement)
    // ------------------------------------------------------------------

    private static GameObject SpawnFlowAgent(GameScene scene, string name, int cellX, int cellY)
    {
        var go = scene.Spawn(name, cellX * Tile + Tile * 0.5f, cellY * Tile + Tile * 0.5f);
        go.AddComponent(new FlowFieldComponent());
        return go;
    }

    [Fact]
    public void SharedFollowers_BuildOneFieldAndAllArriveAtTarget()
    {
        var (scene, _, _) = CreateScene(12, 8);
        var agents = new List<(GameObject Go, FlowFieldComponent Flow)>();
        for(var i = 0; i < 4; i++)
        {
            var go = SpawnFlowAgent(scene, $"Agent{i}", 1 + i, 1);
            agents.Add((go, go.GetComponent<FlowFieldComponent>()!));
        }

        var target = CellCenter(10, 6);
        foreach(var (_, flow) in agents)
        {
            flow.MoveSpeed = 200f;
            flow.RequestWorldTarget(target);
        }

        scene.Update(Dt, playModeActive: true);
        var system = scene.Systems.GetSystem<FlowFieldPathfindingSystem>()!;
        Assert.Equal(1, system.FieldCount);
        Assert.Equal(FlowFieldState.Following, agents[0].Flow.State);

        for(var frame = 0; frame < 600; frame++)
            scene.Update(Dt, playModeActive: true);

        foreach(var (go, flow) in agents)
        {
            Assert.Equal(FlowFieldState.Completed, flow.State);
            Assert.Equal(target, go.GetComponent<TransformComponent>()!.WorldPosition);
        }

        // Last follower detaches → field is killed.
        foreach(var (_, flow) in agents)
            flow.ClearTarget();
        scene.Update(Dt, playModeActive: true);
        Assert.Equal(0, system.FieldCount);
    }

    [Fact]
    public void MapVersionChange_RebuildsActiveField()
    {
        var (scene, map, wall) = CreateScene(11, 7);
        var wallCells = new List<(int, int)>();
        for(var y = 0; y < 7; y++)
        {
            if(y == 3) continue;
            wallCells.Add((5, y));
            map.SetTileData(5, y, (DataComponent)wall.Clone());
        }

        var agent = SpawnFlowAgent(scene, "Runner", 0, 0);
        var flow = agent.GetComponent<FlowFieldComponent>()!;
        flow.MoveSpeed = 160f;
        flow.RequestWorldTarget(CellCenter(10, 0));

        scene.Update(Dt, playModeActive: true);
        var system = scene.Systems.GetSystem<FlowFieldPathfindingSystem>()!;
        Assert.Equal(1, system.FieldCount);

        // Close the existing gap: grid version bumps, cached fields drop, and
        // the field is rebuilt on the next frame (routing through the new gap).
        map.SetTileData(5, 3, (DataComponent)wall.Clone());
        map.SetTileData(5, 2, null);
        scene.Update(Dt, playModeActive: true);
        Assert.Equal(1, system.FieldCount);
        Assert.False(system.ActiveFields.Values.First().IsReachable(5, 3));
    }

    // ------------------------------------------------------------------
    // AgentAvoidanceSystem
    // ------------------------------------------------------------------

    [Fact]
    public void Avoidance_PushesOverlappingAgentsApart_RespectsWeightsAndLeavesClearAgentsAlone()
    {
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session);

        var a = scene.Spawn("A", 100f, 100f);
        a.AddComponent<AgentAvoidanceComponent>();
        a.GetComponent<AgentAvoidanceComponent>()!.Radius = 10f;
        var aTransform = a.GetComponent<TransformComponent>()!;

        var b = scene.Spawn("B", 105f, 100f);
        b.AddComponent<AgentAvoidanceComponent>();
        b.GetComponent<AgentAvoidanceComponent>()!.Radius = 10f;
        var bTransform = b.GetComponent<TransformComponent>()!;

        var far = scene.Spawn("Far", 500f, 500f);
        far.AddComponent<AgentAvoidanceComponent>();
        far.GetComponent<AgentAvoidanceComponent>()!.Radius = 10f;
        var farTransform = far.GetComponent<TransformComponent>()!;

        scene.Update(Dt, playModeActive: true);

        // Equal weights → each moves half the overlap: distance becomes 20 (radius sum).
        Assert.Equal(20f, Vector2.Distance(aTransform.WorldPosition, bTransform.WorldPosition), 2);
        Assert.Equal(new Vector2(500f, 500f), farTransform.WorldPosition);

        // Immovable weight 0 stays put while the other takes the full push.
        var wall = scene.Spawn("Wall", 200f, 200f);
        wall.AddComponent<AgentAvoidanceComponent>();
        wall.GetComponent<AgentAvoidanceComponent>()!.Radius = 10f;
        wall.GetComponent<AgentAvoidanceComponent>()!.Weight = 0f;
        var wallTransform = wall.GetComponent<TransformComponent>()!;
        var mover = scene.Spawn("Mover", 202f, 200f);
        mover.AddComponent<AgentAvoidanceComponent>();
        mover.GetComponent<AgentAvoidanceComponent>()!.Radius = 10f;
        var moverTransform = mover.GetComponent<TransformComponent>()!;

        scene.Update(Dt, playModeActive: true);
        Assert.Equal(200f, wallTransform.X, 2);
        Assert.Equal(200f, wallTransform.Y, 2);
        Assert.True(Vector2.Distance(moverTransform.WorldPosition, wallTransform.WorldPosition) >= 19.9f);
    }

    [Fact]
    public void Avoidance_GroupThroughOneChokepoint_EndsSpacedAndDoesNotStall()
    {
        // 15x7 map, wall at x=7 with one gap at y=3.
        var walls = new List<(int, int)>();
        for(var y = 0; y < 7; y++)
            if(y != 3)
                walls.Add((7, y));
        var (scene, _, _) = CreateScene(15, 7, walls.ToArray());

        var agents = new List<(GameObject Go, FlowFieldComponent Flow)>();
        for(var i = 0; i < 6; i++)
        {
            var go = scene.Spawn($"Unit{i}", 1.5f * Tile + (i % 2) * 2f, 1.5f * Tile + (i / 2) * 10f);
            var flow = go.AddComponent<FlowFieldComponent>();
            flow.MoveSpeed = 120f;
            flow.StoppingDistance = 1f;
            go.AddComponent<AgentAvoidanceComponent>();
            go.GetComponent<AgentAvoidanceComponent>()!.Radius = 4f;
            agents.Add((go, flow));
        }

        var target = CellCenter(13, 3);
        foreach(var (_, flow) in agents)
            flow.RequestWorldTarget(target);

        var arrived = 0;
        for(var frame = 0; frame < 1800; frame++)
        {
            scene.Update(Dt, playModeActive: true);
            arrived = agents.Count(a => a.Flow.State == FlowFieldState.Completed);
            if(arrived == agents.Count)
                break;
        }

        Assert.Equal(agents.Count, arrived);

        // Every agent is near the target cluster; none are stalled back across the ford.
        var positions = agents.Select(a => a.Go.GetComponent<TransformComponent>()!.WorldPosition).ToList();
        foreach(var pos in positions)
            Assert.True(pos.X > 7 * Tile, $"Agent stalled at {pos}");

        // After settling, no pair overlaps closer than the avoidance radius.
        for(var frame = 0; frame < 180; frame++)
            scene.Update(Dt, playModeActive: true);
        positions = agents.Select(a => a.Go.GetComponent<TransformComponent>()!.WorldPosition).ToList();

        for(var i = 0; i < positions.Count; i++)
        {
            for(var j = i + 1; j < positions.Count; j++)
            {
                var distance = Vector2.Distance(positions[i], positions[j]);
                Assert.True(distance >= 7.5f, $"Pair ({i},{j}) spacing {distance:F2} below separation radius");
            }
        }
    }

    // ------------------------------------------------------------------
    // A* per-frame path-request budget
    // ------------------------------------------------------------------

    [Fact]
    public void PathRequestBudget_ProcessesAtMostBudgetPerFrame_FifoRemainderNextFrame()
    {
        var (scene, _, _) = CreateScene(20, 20);
        var agents = new List<PathfinderComponent>();
        for(var i = 0; i < 10; i++)
        {
            var pos = CellCenter(1, i + 2);
            var go = scene.Spawn($"PathAgent{i}", pos.X, pos.Y);
            var pathfinder = go.AddComponent<PathfinderComponent>();
            pathfinder.RequestPath(CellCenter(18, i + 2));
            agents.Add(pathfinder);
        }

        var kinematic = scene.Systems.kinematicPathfindingSystem;
        Assert.Equal(8, kinematic.MaxPathRequestsPerFrame);

        // Frame 1: 8 requests processed, 2 remain Pending.
        scene.Update(Dt, playModeActive: true);
        Assert.Equal(8, agents.Count(a => a.State != PathState.Pending));
        Assert.Equal(2, agents.Count(a => a.State == PathState.Pending));

        // Frame 2: remaining 2 drained.
        scene.Update(Dt, playModeActive: true);
        Assert.Equal(0, agents.Count(a => a.State == PathState.Pending));
        Assert.All(agents, a => Assert.Equal(PathState.Following, a.State));

        // Unlimited budget processes everything in one frame.
        scene.Systems.kinematicPathfindingSystem.MaxPathRequestsPerFrame = 0;
        var bulk = new List<PathfinderComponent>();
        for(var i = 0; i < 12; i++)
        {
            var pos = CellCenter(1, 15);
            var go = scene.Spawn($"BulkAgent{i}", pos.X, pos.Y);
            var pathfinder = go.AddComponent<PathfinderComponent>();
            pathfinder.RequestPath(CellCenter(18, 15));
            bulk.Add(pathfinder);
        }
        scene.Update(Dt, playModeActive: true);
        Assert.All(bulk, a => Assert.NotEqual(PathState.Pending, a.State));
    }
}
