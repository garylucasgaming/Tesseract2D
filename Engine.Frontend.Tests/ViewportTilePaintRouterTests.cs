using System.Text.Json;
using Editor.Backend.Events;
using Engine.Frontend.Viewport;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// The native paint router is input policy only: it follows editor paint-mode events
/// and never touches an engine Map or scene.
/// </summary>
public sealed class ViewportTilePaintRouterTests
{
    [Fact]
    public void PaintRouterIgnoresClicksUntilModeEnabled()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);
        router.Controller.Configure(16, 2, 8, 4, 10, 8);

        Assert.False(router.Controller.Enabled);
        Assert.False(router.Controller.TryPaint(8 + 2 * 32 + 5, 4 + 1 * 32 + 3));
        Assert.Empty(sent);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            ModePayload(true),
            "map.paint.mode.set"));

        Assert.True(router.Controller.Enabled);
        Assert.True(router.Controller.TryPaint(8 + 2 * 32 + 5, 4 + 1 * 32 + 3));
        var request = Assert.Single(sent);
        Assert.Equal("map.tile.paint", request.CommandId);
        Assert.Equal(2, request.X);
        Assert.Equal(1, request.Y);
    }

    [Fact]
    public void PaintRouterDisablesWhenModeTurnsOff()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);
        router.Controller.Configure(16, 1, 0, 0, 4, 4);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            ModePayload(true),
            "map.paint.mode.set"));
        Assert.True(router.Controller.Enabled);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            ModePayload(false),
            "map.paint.mode.set"));
        Assert.False(router.Controller.Enabled);
        Assert.False(router.Controller.TryPaint(16 + 4, 16 + 4));
        Assert.Empty(sent);
    }

    [Fact]
    public void PaintRouterIgnoresMalformedModePayload()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);
        router.Controller.Configure(16, 1, 0, 0, 4, 4);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            JsonSerializer.SerializeToElement(42),
            "test"));
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            JsonSerializer.SerializeToElement(new { paintMode = "yes" }),
            "test"));

        Assert.False(router.Controller.Enabled);
        Assert.False(router.Controller.TryPaint(16 + 4, 16 + 4));
        Assert.Empty(sent);
    }

    [Fact]
    public void PaintRouterIgnoresPaintModeFromMapTileChanged()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new
            {
                paintMode = true,
                tileSize = 16,
                gridWidth = 4,
                gridHeight = 3,
            }),
            "map.tile.size"));

        Assert.False(router.Controller.Enabled);
        Assert.False(router.Controller.TryPaint(16 + 4, 16 + 4));
        Assert.Empty(sent);

        // The same event still refreshes grid geometry; only paintMode is ignored.
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            ModePayload(true),
            "map.paint.mode.set"));
        Assert.True(router.Controller.TryPaint(16 + 4, 16 + 4));
        var request = Assert.Single(sent);
        Assert.Equal(1, request.X);
        Assert.Equal(1, request.Y);
    }

    [Fact]
    public void PaintRouterKeepsModeEnabledWhenMapTileChangedPayloadOmitsPaintMode()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            ModePayload(true),
            "map.paint.mode.set"));
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new
            {
                tileSize = 16,
                gridWidth = 4,
                gridHeight = 3,
            }),
            "map.tile.paint"));

        Assert.True(router.Controller.Enabled);
        Assert.True(router.Controller.TryPaint(16 + 4, 16 + 4));
        var request = Assert.Single(sent);
        Assert.Equal("map.tile.paint", request.CommandId);
        Assert.Equal(1, request.X);
        Assert.Equal(1, request.Y);
    }

    [Fact]
    public void PaintRouterKeepsModeEnabledForMalformedPaintModePayloads()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            ModePayload(true),
            "map.paint.mode.set"));
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            JsonSerializer.SerializeToElement(new { paintMode = "yes" }),
            "test"));
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new
            {
                paintMode = "yes",
                tileSize = 16,
                gridWidth = 4,
                gridHeight = 3,
            }),
            "test"));

        Assert.True(router.Controller.Enabled);
        Assert.True(router.Controller.TryPaint(16 + 4, 16 + 4));
        Assert.Single(sent);
    }

    private static ViewportTilePaintRouter CreateRouter(
        EventBus bus,
        List<ViewportTilePaintRequest> sent)
        => new(bus, request =>
        {
            sent.Add(request);
            return Task.CompletedTask;
        });

    private static JsonElement ModePayload(bool enabled)
        => JsonSerializer.SerializeToElement(new { paintMode = enabled });
}
