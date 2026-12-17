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
/// Multi-map (per-level) pathfinding coverage: an agent whose
/// <see cref="PathfinderComponent.NavMapName"/> names a non-active scene map
/// builds and follows its path on THAT map (cell math against that map's
/// origin/grid), per-map grid caches rebuild only when their own
/// <see cref="Map.Version"/> changes, unknown map names fail gracefully, and
/// the empty-name ActiveMap behavior stays backward compatible.
/// </summary>
public class MultiMapPathfindingTests
{
    private const float Tile = 32f;
    private const float Dt = 1f / 60f;

    private static (GameScene Scene, Map Surface, Map Caverns, TileDataComponent Wall) CreateTwoMapScene(
        int width = 10,
        int height = 10,
        Vector2? cavernsOrigin = null)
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
            Name = "MultiMapPathDb",
            DatabaseType = nameof(TileDataComponent),
        };
        database.ComponentDatabase[wall.AssetID] = wall;

        var surface = new Map(width, height) { MapName = "Surface", ContextScene = scene };
        surface.TileDatabase = database;

        var caverns = new Map(width, height)
        {
            MapName = "Caverns",
            ContextScene = scene,
            Origin = cavernsOrigin ?? Vector2.Zero,
        };
        caverns.TileDatabase = database;

        scene.SceneMaps = new BindingList<Map> { surface, caverns };
        scene.ActiveMapIndex = 0;

        return (scene, surface, caverns, wall);
    }

    private static void PaintWall(Map map, TileDataComponent wall, int x, int y)
        => map.SetTileData(x, y, (DataComponent)wall.Clone());

    private static Vector2 CellCenter(Map map, int x, int y)
        => map.Origin + new Vector2(x * Tile + Tile * 0.5f, y * Tile + Tile * 0.5f);

    private static GameObject SpawnAgent(GameScene scene, string name, Map map, int cellX, int cellY, string? navMapName = null)
    {
        var world = CellCenter(map, cellX, cellY);
        var go = scene.Spawn(name, world.X, world.Y);
        var pathfinder = new PathfinderComponent();
        if(navMapName != null)
            pathfinder.NavMapName = navMapName;
        go.AddComponent(pathfinder);
        return go;
    }

    private static PathfinderComponent Pathfinder(GameObject go) => go.GetComponent<PathfinderComponent>()!;

    private static TransformComponent Transform(GameObject go) => go.GetComponent<TransformComponent>()!;

    private static int RunUntil(GameScene scene, PathfinderComponent pathfinder, PathState from, int maxFrames)
    {
        for(var frames = 0; frames < maxFrames; frames++)
        {
            scene.Update(Dt, playModeActive: true);
            if(pathfinder.State != from)
                return frames + 1;
        }
        return maxFrames + 1;
    }

    [Fact]
    public void AgentOnNonActiveMap_BuildsAndFollowsPathOnItsNavMap()
    {
        // Offset the Caverns map like stacked z-levels so active-map cell math
        // cannot accidentally land on a Caverns cell.
        var (scene, surface, caverns, wall) = CreateTwoMapScene(cavernsOrigin: new Vector2(4096f, 0f));

        // Make the active map unusable for this route as well.
        for(var y = 0; y < 10; y++)
            PaintWall(surface, wall, 4, y);

        var agent = SpawnAgent(scene, "CaveCrawler", caverns, 1, 1, "Caverns");
        var pathfinder = Pathfinder(agent);

        PathResult? completed = null;
        pathfinder.PathCompleted += result => completed = result;

        scene.Update(Dt, playModeActive: true); // idle warm-up
        Assert.Equal(0, scene.ActiveMapIndex);
        Assert.Same(surface, scene.ActiveMap);

        var target = CellCenter(caverns, 8, 1);
        pathfinder.RequestPath(target);
        scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Following, pathfinder.State);
        Assert.NotEmpty(pathfinder.CurrentPath);

        var cavernsGrid = new NavigationGrid(caverns);
        Assert.Equal(cavernsGrid.CellToWorld(new Point(1, 1)), pathfinder.CurrentPath[0]);
        Assert.Equal(target, pathfinder.CurrentPath[^1]);

        var frames = RunUntil(scene, pathfinder, PathState.Following, 600);

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(target, Transform(agent).WorldPosition);
        Assert.InRange(frames, 128, 145);
        Assert.NotNull(completed);
        Assert.True(completed!.IsSuccess);
    }

    [Fact]
    public void AgentOverlapOverlay_IsPerMap_AgentsOnOtherMapsDoNotBlock()
    {
        var (scene, surface, caverns, _) = CreateTwoMapScene();

        // Parked Surface agent occupies cell (4, 1) on the active map.
        var parked = SpawnAgent(scene, "SurfaceParked", surface, 4, 1);
        Pathfinder(parked).AllowAgentOverlap = false;

        var agent = SpawnAgent(scene, "CaveAgent", caverns, 1, 1, "Caverns");
        var pathfinder = Pathfinder(agent);
        pathfinder.AllowAgentOverlap = false;
        pathfinder.PathSmoothing = false; // inspect the raw cell path

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(caverns, 8, 1));
        scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Following, pathfinder.State);
        // The Surface occupant's cell must not be injected into Caverns' overlay.
        Assert.Contains(CellCenter(caverns, 4, 1), pathfinder.CurrentPath);

        RunUntil(scene, pathfinder, PathState.Following, 600);
        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(CellCenter(caverns, 8, 1), Transform(agent).WorldPosition);
    }

    [Fact]
    public void SetTileDataOnOneMap_RebuildsOnlyThatMapsCachedGrid()
    {
        var (scene, surface, caverns, wall) = CreateTwoMapScene();

        var agent = SpawnAgent(scene, "CaveAgent", caverns, 1, 1, "Caverns");
        var pathfinder = Pathfinder(agent);

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(caverns, 8, 1));
        scene.Update(Dt, playModeActive: true);
        Assert.Equal(PathState.Following, pathfinder.State);

        var system = scene.Systems.kinematicPathfindingSystem;
        Assert.NotNull(system);
        Assert.True(system.GridCache.ContainsKey(surface), "active map grid should be cached");
        Assert.True(system.GridCache.ContainsKey(caverns), "non-active target map grid should be cached");

        var surfaceEntryBefore = system.GridCache[surface];
        var cavernsEntryBefore = system.GridCache[caverns];
        Assert.Equal(surface.Version, surfaceEntryBefore.Version);
        Assert.Equal(caverns.Version, cavernsEntryBefore.Version);
        Assert.False(surfaceEntryBefore.Grid.IsBlocked(3, 3));
        Assert.False(cavernsEntryBefore.Grid.IsBlocked(3, 3));

        // A tile write bumps ONLY Caverns' Version.
        caverns.SetTileData(3, 3, (DataComponent)wall.Clone());
        Assert.True(caverns.Version > cavernsEntryBefore.Version);
        Assert.Equal(surfaceEntryBefore.Version, surface.Version);

        scene.Update(Dt, playModeActive: true);

        var surfaceEntryAfter = system.GridCache[surface];
        var cavernsEntryAfter = system.GridCache[caverns];

        // Surface cache entry stayed on the same snapshot/version.
        Assert.Same(surfaceEntryBefore.Grid, surfaceEntryAfter.Grid);
        Assert.Equal(surfaceEntryBefore.Version, surfaceEntryAfter.Version);
        Assert.Equal(surface.Version, surfaceEntryAfter.Version);
        Assert.False(surfaceEntryAfter.Grid.IsBlocked(3, 3));

        // Caverns' cached grid rebuilt in place and picked up the new wall.
        Assert.Same(cavernsEntryBefore.Grid, cavernsEntryAfter.Grid);
        Assert.Equal(caverns.Version, cavernsEntryAfter.Version);
        Assert.NotEqual(cavernsEntryBefore.Version, cavernsEntryAfter.Version);
        Assert.True(cavernsEntryAfter.Grid.IsBlocked(3, 3));
    }

    [Fact]
    public void UnknownNavMapName_FailsGracefully_WithoutThrowing()
    {
        var (scene, surface, _, _) = CreateTwoMapScene();
        var agent = SpawnAgent(scene, "LostAgent", surface, 1, 1, "MissingLevel");
        var pathfinder = Pathfinder(agent);
        var startPosition = Transform(agent).WorldPosition;

        var results = new List<PathResult>();
        pathfinder.PathCompleted += result => results.Add(result);

        scene.Update(Dt, playModeActive: true);
        pathfinder.RequestPath(CellCenter(surface, 8, 1));

        var exception = Record.Exception(() => scene.Update(Dt, playModeActive: true));

        Assert.Null(exception);
        Assert.Equal(PathState.Failed, pathfinder.State);
        Assert.Empty(pathfinder.CurrentPath);
        Assert.Single(results);
        Assert.False(results[0].IsSuccess);
        Assert.Equal(startPosition, Transform(agent).WorldPosition);
    }

    [Fact]
    public void EmptyNavMapName_UsesActiveMap_BackwardCompatibleBehavior()
    {
        var (scene, surface, _, _) = CreateTwoMapScene();
        var agent = SpawnAgent(scene, "SurfaceAgent", surface, 1, 1);
        var pathfinder = Pathfinder(agent);
        Assert.Equal(string.Empty, pathfinder.NavMapName);

        PathResult? completed = null;
        pathfinder.PathCompleted += result => completed = result;

        scene.Update(Dt, playModeActive: true);
        var target = CellCenter(surface, 8, 1);
        pathfinder.RequestPath(target);
        scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Following, pathfinder.State);
        RunUntil(scene, pathfinder, PathState.Following, 600);

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(target, Transform(agent).WorldPosition);
        Assert.NotNull(completed);
        Assert.True(completed!.IsSuccess);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyOrWhitespaceNavMapName_ResolvesToCurrentActiveMap(string navMapName)
    {
        var (scene, _, caverns, _) = CreateTwoMapScene(cavernsOrigin: new Vector2(4096f, 0f));
        scene.ActiveMapIndex = 1; // Caverns becomes active after spawn setup

        var agent = SpawnAgent(scene, "ActiveAgent", caverns, 1, 1, navMapName);
        var pathfinder = Pathfinder(agent);

        scene.Update(Dt, playModeActive: true);
        var target = CellCenter(caverns, 8, 1);
        pathfinder.RequestPath(target);
        scene.Update(Dt, playModeActive: true);

        Assert.Equal(PathState.Following, pathfinder.State);
        RunUntil(scene, pathfinder, PathState.Following, 600);

        Assert.Equal(PathState.Completed, pathfinder.State);
        Assert.Equal(target, Transform(agent).WorldPosition);
    }
}
