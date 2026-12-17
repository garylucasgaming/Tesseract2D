using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Tests;

/// <summary>
/// Phase 3 serialization coverage for <see cref="PathfinderComponent"/>:
/// the six inspector settings survive a GameObject round trip, the runtime
/// state (State / CurrentPath / TargetPosition / RequestId) is never exported,
/// and <see cref="Map.Version"/> stays a live-session-only counter — a
/// serialized map always loads with a fresh (zeroed) version.
/// </summary>
public class PathfindingComponentRoundTripTests
{
    [Fact]
    public void SettingsRoundTrip_RuntimeStateIsNotExported()
    {
        var source = new GameObject { Name = "Agent" };
        source.AddComponent(new TransformComponent());
        source.AddComponent(new PathfinderComponent
        {
            MoveSpeed = 123.5f,
            MovementMode = PathMovementMode.PhysicsBody,
            AllowDiagonals = false,
            StoppingDistance = 9f,
            PathSmoothing = false,
            AllowAgentOverlap = false,
            NavMapName = "Caverns",
        });
        var pathfinder = source.GetComponent<PathfinderComponent>()!;

        // Populate runtime state the serializer must NOT persist.
        pathfinder.RequestPath(new Vector2(55f, 66f));
        Assert.Equal(PathState.Pending, pathfinder.State);

        var dto = GameObjectSerializer.ExportGameObject(source);
        var exportedPathfinder = Assert.IsType<Dictionary<string, object>>(dto.Components[nameof(PathfinderComponent)]);

        foreach(var runtimeKey in new[] { "State", "CurrentPath", "TargetPosition", "RequestId" })
            Assert.False(exportedPathfinder.ContainsKey(runtimeKey), $"runtime state '{runtimeKey}' must not be serialized");

        var imported = GameObjectSerializer.ImportGameObject(dto);
        var restored = imported.GetComponent<PathfinderComponent>();

        Assert.NotNull(restored);
        Assert.Equal(123.5f, restored.MoveSpeed);
        Assert.Equal(PathMovementMode.PhysicsBody, restored.MovementMode);
        Assert.False(restored.AllowDiagonals);
        Assert.Equal(9f, restored.StoppingDistance);
        Assert.False(restored.PathSmoothing);
        Assert.False(restored.AllowAgentOverlap);
        Assert.Equal("Caverns", restored.NavMapName);
        Assert.Equal(string.Empty, new PathfinderComponent().NavMapName);

        // Runtime state resets to fresh defaults on load.
        Assert.Equal(PathState.Idle, restored.State);
        Assert.Empty(restored.CurrentPath);
        Assert.Equal(default, restored.TargetPosition);
        Assert.Equal(0, restored.RequestId);
    }

    [Fact]
    public void SerializedMap_LoadsWithFreshVersionCounter()
    {
        string dir = Path.Combine(Path.GetTempPath(), "t2d-pathfinding-roundtrip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var map = new Map(4, 4) { MapName = "VersionedPathMap" };
            // Distinctive live-session version (several real bumps) that must
            // never survive a save/load round trip.
            map.SetGridValue(0, 0, 3);
            map.SetGridValue(1, 1, 2);
            map.SetGridValue(2, 2, 1);
            var liveVersion = map.Version;
            Assert.True(liveVersion >= 3);

            string path = Path.Combine(dir, "VersionedPathMap.yaml");
            TileMapSerializer.SaveMap(map, path);

            var scene = new GameScene();
            var loaded = TileMapSerializer.LoadMap(path, scene);

            Assert.NotNull(loaded);
            // [YamlIgnore]: the counter is live-session-only; a loaded map
            // starts over from its own load-path bumps, never from the saved
            // value.
            Assert.NotEqual(liveVersion, loaded.Version);
            Assert.Equal(3, loaded.GetGridValue(0, 0));
            Assert.Equal(2, loaded.GetGridValue(1, 1));
            Assert.Equal(1, loaded.GetGridValue(2, 2));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
