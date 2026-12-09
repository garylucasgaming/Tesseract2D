using System.Text.Json;
using Editor.Backend.Events;
using Engine.Core.Gameplay;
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
    public void PaintRouterSyncsGridTypeFromPickerPayloads()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        // Geometry + grid type ride the same picker DTO as tile size/origin;
        // paintMode inside MapTileChanged must not enable painting.
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new
            {
                paintMode = true,
                tileSize = 32,
                gridWidth = 10,
                gridHeight = 10,
                gridType = "Isometric",
            }),
            "map.gridType.set"));
        Assert.Equal(MapGridType.Isometric, router.Controller.GridType);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            ModePayload(true),
            "map.paint.mode.set"));

        // Center of diamond (1, 0): (x−y)·w/2 + w/2, (x+y)·h/2 + h/2 = (32, 32).
        Assert.True(router.Controller.TryPaint(32, 32));
        var request = Assert.Single(sent);
        Assert.Equal(1, request.X);
        Assert.Equal(0, request.Y);
    }

    [Fact]
    public void PaintRouterParsesGridTypeCaseInsensitivelyAndKeepsSquareFallback()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new { tileSize = 32, gridWidth = 10, gridHeight = 10, gridType = "dualgrid" }),
            "map.gridType.set"));
        Assert.Equal(MapGridType.DualGrid, router.Controller.GridType);

        // Unrecognized values fall back to Square so legacy payloads stay safe.
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new { tileSize = 32, gridWidth = 10, gridHeight = 10, gridType = "Hex" }),
            "map.gridType.set"));
        Assert.Equal(MapGridType.Square, router.Controller.GridType);

        // Payloads without gridType never clobber a manually configured type.
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new { tileSize = 32, gridWidth = 10, gridHeight = 10 }),
            "map.tile.size"));
        Assert.Equal(MapGridType.Square, router.Controller.GridType);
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

    [Fact]
    public void PaintRouterSyncsToolAndBrushFromPickerPayloads()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        // Tool-state commands (map.tool.set/map.tool.brush) emit MapTileChanged
        // with the refreshed picker; the controller must mirror it, or the next
        // paint intent clobbers the backend tool state back to Brush/1.
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new
            {
                tileSize = 16,
                gridWidth = 4,
                gridHeight = 3,
                tool = "eraser",
                brushSize = 3,
            }),
            "map.tool.set"));
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            ModePayload(true),
            "map.paint.mode.set"));

        Assert.Equal(MapViewportTool.Eraser, router.Controller.Tool);
        Assert.Equal(3, router.Controller.BrushSize);
        Assert.True(router.Controller.TryPaint(16 + 4, 16 + 4));
        var request = Assert.Single(sent);
        Assert.Equal(MapViewportTool.Eraser, request.Tool);
        Assert.Equal(3, request.BrushSize);
    }

    [Fact]
    public void PaintRouterSyncsToolFromPaintModePayloadToo()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        // The paint-mode event carries the same picker DTO; the tool state must
        // sync from either event type.
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            JsonSerializer.SerializeToElement(new
            {
                paintMode = true,
                tileSize = 16,
                gridWidth = 4,
                gridHeight = 3,
                tool = "line",
                brushSize = 2,
            }),
            "map.paint.mode.set"));

        Assert.Equal(MapViewportTool.Line, router.Controller.Tool);
        Assert.Equal(2, router.Controller.BrushSize);
    }

    [Fact]
    public void PaintRouterKeepsControllerToolForLegacyAndMalformedPayloads()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new { tool = "line" }),
            "map.tool.set"));
        Assert.Equal(MapViewportTool.Line, router.Controller.Tool);

        // Legacy payloads without tool/brushSize never clobber the controller;
        // unrecognized tool text keeps the previous value as well.
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new { tileSize = 16, gridWidth = 4, gridHeight = 3 }),
            "map.tile.paint"));
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new { tool = "Hex" }),
            "map.tool.set"));

        Assert.Equal(MapViewportTool.Line, router.Controller.Tool);
    }

    [Fact]
    public void PaintRouterToolEchoDoesNotClearStrokePreview()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);
        router.Controller.Configure(16, 1, 0, 0, 10, 10);
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            ModePayload(true),
            "map.paint.mode.set"));
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new { tool = "rectangleFill" }),
            "map.tool.set"));

        // Open a rect drag, then receive a picker payload echoing the same tool
        // back (every paint edit does): re-applying the tool would drop the
        // in-flight preview the overlay is drawing. (Shape-tool drags send no
        // intent — TryPaint returns false — but still update the preview.)
        Assert.True(router.Controller.TryPaint(16 + 8, 16 + 8, MapStrokePhase.Press));
        router.Controller.TryPaint(16 * 4 + 8, 16 * 3 + 8, MapStrokePhase.Drag);
        Assert.NotNull(router.Controller.PreviewRect);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new { tool = "rectangleFill" }),
            "map.tile.paint"));

        Assert.NotNull(router.Controller.PreviewRect);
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
