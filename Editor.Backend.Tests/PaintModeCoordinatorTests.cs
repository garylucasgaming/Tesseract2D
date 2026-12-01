using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// The coordinator only clears a stale paint request. It never turns paint on:
/// enabling remains the explicit map.paint.mode.set command's job.
/// </summary>
public sealed class PaintModeCoordinatorTests
{
    [Fact]
    public async Task ClosingTilemapResetsRequestedPaintMode()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        using var harness = MapCommandsTests.CreateHarness(fixture);
        var enabled = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        Assert.True(harness.Service.EffectivePaintMode);

        harness.Tools.Close(BuiltInToolIds.Tilemap);
        Publish(harness, EditorEventTypes.ToolClosed, new { id = BuiltInToolIds.Tilemap });

        Assert.False(harness.Service.EffectivePaintMode);
        Assert.False(LastModePayload(harness).GetProperty("paintMode").GetBoolean());
        var list = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.list", new { });
        Assert.False(list.Output.GetProperty("picker").GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task LeavingTilePaintResetsRequestedPaintMode()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        using var harness = MapCommandsTests.CreateHarness(fixture);
        var enabled = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);

        harness.Modes.Set(ViewportToolModes.Scale);
        Publish(harness, EditorEventTypes.ViewportModeChanged, new { mode = ViewportToolModes.Scale });

        Assert.False(harness.Service.EffectivePaintMode);
        Assert.False(LastModePayload(harness).GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task EnteringPlayingResetsRequestedPaintMode()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        using var harness = MapCommandsTests.CreateHarness(fixture);
        var enabled = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        var playing = harness.Session.Play();
        Assert.Equal(SimulationModes.Playing, playing.Mode);

        Publish(harness, EditorEventTypes.SimulationStateChanged, new { mode = SimulationModes.Playing });

        Assert.False(harness.Service.EffectivePaintMode);
        Assert.False(LastModePayload(harness).GetProperty("paintMode").GetBoolean());
    }

    [Fact]
    public async Task CoordinatorIgnoresUnrelatedToolCloseAndPausedState()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        using var harness = MapCommandsTests.CreateHarness(fixture);
        var enabled = await MapCommandsTests.Dispatch(harness.Dispatcher, "map.paint.mode.set", new { enabled = true });
        Assert.True(enabled.Success, enabled.Error);
        var modeEventsBefore = ModeEvents(harness).Count;

        Publish(harness, EditorEventTypes.ToolClosed, new { id = BuiltInToolIds.Hierarchy });
        Publish(harness, EditorEventTypes.SimulationStateChanged, new { mode = SimulationModes.Paused });

        Assert.True(harness.Service.EffectivePaintMode);
        Assert.Equal(modeEventsBefore, ModeEvents(harness).Count);
    }

    [Fact]
    public void CoordinatorNeverEnablesPaintOnItsOwn()
    {
        using var fixture = new MapCommandsTests.MapFixture();
        using var harness = MapCommandsTests.CreateHarness(fixture);

        harness.Tools.Close(BuiltInToolIds.Tilemap);
        Publish(harness, EditorEventTypes.ToolClosed, new { id = BuiltInToolIds.Tilemap });
        harness.Modes.Set(ViewportToolModes.Translate);
        Publish(harness, EditorEventTypes.ViewportModeChanged, new { mode = ViewportToolModes.Translate });

        // Positive transitions must not resurrect paint either.
        harness.Modes.Set(ViewportToolModes.TilePaint);
        Publish(harness, EditorEventTypes.ViewportModeChanged, new { mode = ViewportToolModes.TilePaint });
        harness.Tools.Open(BuiltInToolIds.Tilemap);
        Publish(harness, EditorEventTypes.ToolOpened, new { id = BuiltInToolIds.Tilemap });
        Publish(harness, EditorEventTypes.SimulationStateChanged, new { mode = SimulationModes.Editor });

        Assert.False(harness.Service.EffectivePaintMode);
        Assert.DoesNotContain(ModeEvents(harness), item => item.Payload.GetProperty("paintMode").GetBoolean());
    }

    private static IReadOnlyList<EditorEvent> ModeEvents(MapCommandsTests.MapHarness harness)
        => harness.Published.Where(item => item.Type == EditorEventTypes.MapPaintModeChanged).ToArray();

    private static JsonElement LastModePayload(MapCommandsTests.MapHarness harness)
    {
        var events = ModeEvents(harness);
        Assert.NotEmpty(events);
        return events[^1].Payload;
    }

    private static void Publish(MapCommandsTests.MapHarness harness, string type, object payload)
        => harness.EventBus.Publish(new EditorEvent(
            type,
            JsonSerializer.SerializeToElement(payload),
            "test"));
}
