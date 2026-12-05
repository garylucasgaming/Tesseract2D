using System.Diagnostics;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Managers;
using Engine.Core.Runtime;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;
using Log = Engine.Core.Utilities.Log;

namespace Engine.Tests;

/// <summary>
/// A17 (AX4) baseline + planner measurements. The planner must resolve the same
/// entity sets as the scan; the timings recorded here went into
/// `docs/archive/14-alpha-todo.md` (measure first, no blind refactor).
/// </summary>
public sealed class QueryPlannerTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public QueryPlannerTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
    }

    private sealed class PositionLikeComponent : GameComponent { }

    public class VelocityLikeComponent : GameComponent { }

    private sealed class HealthLikeComponent : GameComponent { }

    private sealed class DerivedVelocityComponent : VelocityLikeComponent { }

    private static (GameScene Scene, List<IComponentQuery> Queries) BuildScratchScene(int entityCount)
    {
        var context = new EngineContext();
        var scene = new GameScene(context);
        for (var index = 0; index < entityCount; index++)
        {
            var entity = scene.Spawn($"Entity{index}", index % 50, index % 40);
            entity.AddComponent<PositionLikeComponent>();
            switch (index % 3)
            {
                case 0:
                    entity.AddComponent<VelocityLikeComponent>();
                    break;
                case 1:
                    entity.AddComponent<DerivedVelocityComponent>();
                    break;
                case 2:
                    entity.AddComponent<HealthLikeComponent>();
                    break;
            }
        }

        // The three shapes that matter: single exact/base query and the common
        // And-of-Has system shape.
        var queries = new List<IComponentQuery>
        {
            Query.Has<PositionLikeComponent>(),
            Query.Has<VelocityLikeComponent>(),
            Query.Has<PositionLikeComponent>().And<VelocityLikeComponent>(),
            Query.Has<PositionLikeComponent>().Not<HealthLikeComponent>(),
        };
        return (scene, queries);
    }

    [Fact]
    public void PlannerResolvesTheSameEntitySetsAsTheScan()
    {
        var (scene, queries) = BuildScratchScene(300);

        foreach (var query in queries)
        {
            var scan = ResolveByScan(scene.Entities, query);
            var planner = scene.Entities.GetQuery(query);
            Assert.Equal(
                scan.Select(entity => entity.Id).OrderBy(id => id),
                planner.Select(entity => entity.Id).OrderBy(id => id));
        }
    }

    [Fact]
    public void PlannerMatchesPolymorphicBaseTypeQueries()
    {
        var (scene, _) = BuildScratchScene(300);

        var scan = ResolveByScan(scene.Entities, Query.Has<VelocityLikeComponent>())
            .Select(entity => entity.Id)
            .OrderBy(id => id);
        var actual = scene.Entities.GetQuery(Query.Has<VelocityLikeComponent>())
            .Select(entity => entity.Id)
            .OrderBy(id => id);

        // The scan is polymorphic: both the concrete bucket and the derived
        // bucket must appear. This pins the equality the planner must keep.
        Assert.Equal(scan, actual);
        Assert.Equal(200, actual.Count()); // 100 concrete + 100 derived
    }

    [Fact]
    public void GetQueryResolutionThroughput()
    {
        var (scene, queries) = BuildScratchScene(2000);

        // Warm-up (buckets, JIT) so the measurement compares resolution, not warm-up cost.
        foreach (var query in queries)
        {
            _ = scene.Entities.GetQuery(query);
        }

        const int resolutions = 100;
        var stopwatch = Stopwatch.StartNew();
        for (var index = 0; index < resolutions; index++)
        {
            foreach (var query in queries)
            {
                _ = scene.Entities.GetQuery(query);
            }
        }

        stopwatch.Stop();
        var total = resolutions * queries.Count;
        var throughputLine = $"[QueryPlanner] {total} resolutions over {scene.Entities.EntityCount} entities: "
            + $"{stopwatch.ElapsedMilliseconds} ms total, {stopwatch.ElapsedMilliseconds / (double)total:F4} ms/resolution";
        _output.WriteLine(throughputLine);

        // Selective same-workload comparison: the planner reads two buckets; the
        // scan tests every entity with a LINQ-Any per entity.
        var selective = Query.Has<HealthLikeComponent>();
        var selectiveScan = Stopwatch.StartNew();
        for (var index = 0; index < resolutions; index++)
        {
            _ = ResolveByScan(scene.Entities, selective);
        }

        selectiveScan.Stop();
        var selectivePlanner = Stopwatch.StartNew();
        for (var index = 0; index < resolutions; index++)
        {
            _ = scene.Entities.GetQuery(selective);
        }

        selectivePlanner.Stop();
        var selectiveLine = $"[QueryPlanner] selective Has<Health> over {scene.Entities.EntityCount} entities, {resolutions} resolutions: "
            + $"scan {selectiveScan.ElapsedMilliseconds} ms vs planner {selectivePlanner.ElapsedMilliseconds} ms";
        _output.WriteLine(selectiveLine);
        Assert.True(stopwatch.ElapsedMilliseconds >= 0);
    }

    private static List<GameObject> ResolveByScan(EntityManager entities, IComponentQuery query)
    {
        var matching = new List<GameObject>();
        foreach (var entity in entities.GetSerializableEntities())
        {
            if (entity.isActive && query.IsMatched(entity))
            {
                matching.Add(entity);
            }
        }

        return matching;
    }
}
