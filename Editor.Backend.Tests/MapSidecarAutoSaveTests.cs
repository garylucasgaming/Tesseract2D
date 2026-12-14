using System.Text.Json;
using Editor.Backend.Maps;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Save-on-mutation for map sidecars: dispatched map mutations persist the
/// mutated map's <c>&lt;Scene&gt;_&lt;Map&gt;.yaml</c> sidecar (the same file
/// SceneSerializer writes at scene.save) so a mid-session crash loses at most
/// the last edit. Covers the immediate write (top-level dispatch) and the
/// batch-deferred write (one flush after command.batch closes its scope).
/// </summary>
public sealed class MapSidecarAutoSaveTests
{
    [Fact]
    public void BulkTileMutationWritesMapSidecarImmediately()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);

        var result = MapCommandsTests.Dispatch(
            harness.Dispatcher,
            "map.tile.values.set",
            new
            {
                x0 = 1,
                y0 = 1,
                rows = new[] { new[] { 7, 7 }, new[] { 0, 7 } },
            }).Result;
        Assert.True(result.Success, result.Error);

        var sidecarPath = SidecarPath(fixture.RootPath, "Main", "TestMap");
        Assert.True(File.Exists(sidecarPath), "the mutation should have written the map sidecar");
        Assert.False(File.Exists(sidecarPath + ".autosave.tmp"), "the temp write must not linger");

        var scene = harness.Session.RequireActiveScene();
        var reloaded = TileMapSerializer.LoadMap(sidecarPath, scene);
        Assert.Equal(7, reloaded.GetGridValue(1, 1));
        Assert.Equal(7, reloaded.GetGridValue(2, 2));
        Assert.Equal(0, reloaded.GetGridValue(1, 2));
    }

    [Fact]
    public void BatchedMutationsPersistOnceAfterTheBatchFlush()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        var harness = MapCommandsTests.CreateHarness(fixture);

        var batch = MapCommandsTests.Dispatch(
            harness.Dispatcher,
            "command.batch",
            new
            {
                requests = new object[]
                {
                    new
                    {
                        command = "map.tile.values.set",
                        input = new { x0 = 0, y0 = 0, rows = new[] { new[] { 7 } } },
                    },
                    new
                    {
                        command = "map.tile.values.set",
                        input = new { x0 = 3, y0 = 3, rows = new[] { new[] { 11 } } },
                    },
                },
            }).Result;
        Assert.True(batch.Success, batch.Message);

        var sidecarPath = SidecarPath(fixture.RootPath, "Main", "TestMap");
        Assert.True(File.Exists(sidecarPath), "the batch flush should have written the map sidecar");
        Assert.False(File.Exists(sidecarPath + ".autosave.tmp"), "the temp write must not linger");

        var scene = harness.Session.RequireActiveScene();
        var reloaded = TileMapSerializer.LoadMap(sidecarPath, scene);
        Assert.Equal(7, reloaded.GetGridValue(0, 0));
        Assert.Equal(11, reloaded.GetGridValue(3, 3));
    }

    private static string SidecarPath(string rootPath, string sceneName, string mapName)
    {
        var fileName = SceneSerializer.GetMapFileName(sceneName, mapName);
        return Path.Combine(
            rootPath,
            "Content",
            "Assets",
            "Scenes",
            fileName.Replace('/', Path.DirectorySeparatorChar));
    }
}
