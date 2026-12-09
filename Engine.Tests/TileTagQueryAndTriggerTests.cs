using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 6b tag queries (pure O(w×h) enumeration, no Engine.Core tag
/// semantics), the TileDataComponent GameEvent reference (clone independence),
/// and the TileEventTrigger resolve-then-Invoke semantics.
/// </summary>
public class TileTagQueryAndTriggerTests
{
    private static Map NewMap(int width = 4, int height = 4) => new(width, height);

    private static void Stamp(Map map, int x, int y, params string[] tags)
    {
        var data = new TileDataComponent { TileSize = 32 };
        data.Tags.AddRange(tags);
        map.TileDataGrid[x, y] = data;
    }

    // --- tag queries ---------------------------------------------------------

    [Fact]
    public void EmptyMapQueryYieldsNothing()
    {
        var map = NewMap();
        Assert.Empty(map.GetCellsWithTag("solid"));
        Assert.Null(map.FirstCellWithTag("solid"));
    }

    [Fact]
    public void MissYieldsNothing()
    {
        var map = NewMap();
        Stamp(map, 1, 1, "hazard");
        Assert.Empty(map.GetCellsWithTag("solid"));
        Assert.Null(map.FirstCellWithTag("solid"));
    }

    [Fact]
    public void HitReturnsTheCell()
    {
        var map = NewMap();
        Stamp(map, 2, 1, "solid");
        Assert.Equal(new[] { (2, 1) }, map.GetCellsWithTag("solid"));
        Assert.Equal((2, 1), map.FirstCellWithTag("solid"));
    }

    [Fact]
    public void MultipleHitsEnumerateInXThenYScanOrder()
    {
        var map = NewMap();
        Stamp(map, 3, 0, "solid");
        Stamp(map, 0, 1, "solid");
        Stamp(map, 1, 1, "other");
        Stamp(map, 2, 3, "solid");

        Assert.Equal(new[] { (3, 0), (0, 1), (2, 3) }, map.GetCellsWithTag("solid"));
        // First hit = smallest y, then smallest x.
        Assert.Equal((3, 0), map.FirstCellWithTag("solid"));
    }

    [Fact]
    public void TagMatchIsOrdinalAndEmptyQueriesYieldNothing()
    {
        var map = NewMap();
        Stamp(map, 0, 0, "Solid");
        Assert.Empty(map.GetCellsWithTag("solid")); // ordinal, case-sensitive
        Assert.Null(map.FirstCellWithTag(string.Empty));
        Assert.Null(map.FirstCellWithTag(null!));
        Assert.Empty(map.GetCellsWithTag(string.Empty));
    }

    [Fact]
    public void NonTileDataRowsAndOtherRowsAreIgnored()
    {
        var map = NewMap();
        map.TileDataGrid[0, 0] = new FixtureProbeData(); // DataComponent, not TileDataComponent
        Assert.Empty(map.GetCellsWithTag("solid"));
    }

    // --- TileEvent field + clone independence --------------------------------

    [Fact]
    public void CloneGivesEachCellItsOwnGameEventInstance()
    {
        var row = new TileDataComponent
        {
            TileEvent = new GameEvent { MethodName = "Ping", TargetComponentTypeName = "ProbeComponent" },
            TileEventTargetId = "22222222-2222-4222-8222-222222222222",
        };
        row.Tags.Add("solid");

        var copy = (TileDataComponent)row.Clone();

        Assert.NotSame(row.TileEvent, copy.TileEvent);
        Assert.Equal("Ping", copy.TileEvent.MethodName);
        Assert.Equal(row.TileEventTargetId, copy.TileEventTargetId);
        Assert.Equal(new[] { "solid" }, copy.Tags);

        // Mutating the clone must not leak into the row.
        copy.TileEvent.MethodName = "Pong";
        copy.TileEventTargetId = "changed";
        Assert.Equal("Ping", row.TileEvent.MethodName);
        Assert.NotEqual("changed", row.TileEventTargetId);
    }

    // --- trigger -------------------------------------------------------------

    [Fact]
    public void TriggerResolvesTargetByIdAndInvokesTheMethod()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);
        var entity = scene.Spawn("Hero");
        var probe = entity.AddComponent<TriggerProbeComponent>();

        var map = new Map(2, 2);
        map.ContextScene = scene;
        Stamp(map, 1, 1);
        var data = (TileDataComponent)map.TileDataGrid[1, 1]!;
        data.TileEventTargetId = entity.Id.ToString("D");
        data.TileEvent.MethodName = "Ping";
        data.TileEvent.TargetComponentTypeName = nameof(TriggerProbeComponent);

        Assert.True(TileEventTrigger.Trigger(map, 1, 1));
        Assert.Equal(1, probe.PingCount);
        // The reference is re-bound after resolution, so a second fire hits the
        // cached delegate path.
        Assert.Same(entity, data.TileEvent.TargetGameObject);
        Assert.True(TileEventTrigger.Trigger(map, 1, 1));
        Assert.Equal(2, probe.PingCount);
    }

    [Fact]
    public void TriggerWithLiveTargetSkipsIdResolution()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);
        var entity = scene.Spawn("Hero");
        var probe = entity.AddComponent<TriggerProbeComponent>();

        var map = new Map(2, 2);
        map.ContextScene = scene;
        Stamp(map, 0, 0);
        var data = (TileDataComponent)map.TileDataGrid[0, 0]!;
        data.TileEvent.TargetGameObject = entity; // resolved at authoring time
        data.TileEvent.MethodName = "Ping";
        data.TileEvent.TargetComponentTypeName = nameof(TriggerProbeComponent);

        Assert.True(TileEventTrigger.Trigger(map, 0, 0));
        Assert.Equal(1, probe.PingCount);
    }

    [Fact]
    public void TriggerIsANoOpWithoutDataTargetOrEntity()
    {
        var context = new EngineContext { PlayState = true };
        var scene = new GameScene(context);
        scene.Spawn("Hero");

        var map = new Map(2, 2);
        map.ContextScene = scene;

        // Empty cell.
        Assert.False(TileEventTrigger.Trigger(map, 0, 0));

        // Data without a target.
        Stamp(map, 0, 0);
        Assert.False(TileEventTrigger.Trigger(map, 0, 0));

        // Target id that no longer exists in the scene.
        var data = (TileDataComponent)map.TileDataGrid[0, 0]!;
        data.TileEventTargetId = Guid.Parse("33333333-3333-4333-8333-333333333333").ToString("D");
        data.TileEvent.MethodName = "Ping";
        Assert.False(TileEventTrigger.Trigger(map, 0, 0));
    }
}

/// <summary>Probe component with the parameterless method GameEvents call.</summary>
public class TriggerProbeComponent : GameComponent
{
    public int PingCount { get; private set; }

    public void Ping() => PingCount++;
}

/// <summary>Non-tile DataComponent used to prove tag queries ignore other rows.</summary>
public class FixtureProbeData : DataComponent
{
    public override string DisplayName { get; set; } = "Probe";
}
