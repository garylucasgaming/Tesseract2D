using System.Text.Json;
using Editor.Backend.Events;
using Editor.Backend.Maps;
using Engine.Core.Gameplay;
using Engine.Frontend.Viewport;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Phase 3b controller tool-state tests: brush size clamping, stroke-phase
/// sends per tool, shape-tool previews, and the router's tool-state snapshot
/// (tool / brush size).
/// </summary>
public sealed class ViewportTilePaintControllerToolTests
{
    private static ViewportTilePaintController CreateController(
        List<ViewportTilePaintRequest> sent,
        MapGridType gridType = MapGridType.Square)
    {
        var controller = new ViewportTilePaintController(
            sent.Add,
            32,
            1,
            0,
            0,
            8,
            6,
            gridType);
        controller.SetPaintMode(true);
        return controller;
    }

    private static float CellCenter(int cell, int tileSize = 32)
        => cell * tileSize + tileSize / 2f;

    [Fact]
    public void BrushSizeClampsToValidRangeAndRidesTheIntent()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var controller = CreateController(sent);

        controller.SetBrushSize(9);
        Assert.Equal(4, controller.BrushSize);
        Assert.True(controller.TryPaint(CellCenter(1), CellCenter(1)));
        Assert.Equal(4, sent.Single().BrushSize);

        controller.SetBrushSize(0);
        Assert.Equal(1, controller.BrushSize);
    }

    [Fact]
    public void RectangleToolSendsPressAndReleaseWithPreviewInBetween()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var controller = CreateController(sent);
        controller.SetTool(MapViewportTool.RectangleFill);

        // Press sets the anchor; no preview yet at the same cell.
        Assert.True(controller.TryPaint(CellCenter(1), CellCenter(1), MapStrokePhase.Press));
        Assert.Equal(MapStrokePhase.Press, sent.Single().Phase);

        // Drags never hit the backend; the local preview grows instead.
        Assert.False(controller.TryPaint(CellCenter(3), CellCenter(2), MapStrokePhase.Drag));
        Assert.Single(sent);
        var preview = controller.PreviewRect;
        Assert.NotNull(preview);
        Assert.Equal(1, preview.Value.X);
        Assert.Equal(1, preview.Value.Y);
        Assert.Equal(3, preview.Value.Width);
        Assert.Equal(2, preview.Value.Height);

        // Release completes the shape on the backend.
        Assert.True(controller.TryPaint(CellCenter(3), CellCenter(2), MapStrokePhase.Release));
        Assert.Equal(2, sent.Count);
        Assert.Equal(MapStrokePhase.Release, sent.Last().Phase);
        Assert.Equal(MapViewportTool.RectangleFill, sent.Last().Tool);
        Assert.Null(controller.PreviewRect);
    }

    [Fact]
    public void BrushDragDeduplicatesSameCellAndSendsPerCellChange()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var controller = CreateController(sent);

        Assert.True(controller.TryPaint(CellCenter(2), CellCenter(2), MapStrokePhase.Press));
        Assert.False(controller.TryPaint(CellCenter(2), CellCenter(2), MapStrokePhase.Drag));
        Assert.True(controller.TryPaint(CellCenter(3), CellCenter(2), MapStrokePhase.Drag));
        Assert.True(controller.TryPaint(CellCenter(3), CellCenter(3), MapStrokePhase.Drag));

        Assert.Equal(3, sent.Count);
        Assert.All(sent, request => Assert.Equal(MapViewportTool.Brush, request.Tool));
        Assert.Equal((3, 3), (sent.Last().X, sent.Last().Y));
    }

    [Fact]
    public void LineToolPreviewFollowsBresenham()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var controller = CreateController(sent);
        controller.SetTool(MapViewportTool.Line);

        Assert.True(controller.TryPaint(CellCenter(0), CellCenter(0), MapStrokePhase.Press));
        // Shape-tool drags stay local: no backend send, but the preview updates.
        Assert.False(controller.TryPaint(CellCenter(3), CellCenter(3), MapStrokePhase.Drag));

        var preview = controller.PreviewCells;
        Assert.Equal(4, preview.Count);
        Assert.Equal(new MapCell(0, 0), preview[0]);
        Assert.Equal(new MapCell(3, 3), preview[3]);
        Assert.Single(sent); // only the press

        Assert.True(controller.TryPaint(CellCenter(3), CellCenter(3), MapStrokePhase.Release));
        Assert.Equal(MapStrokePhase.Release, sent.Last().Phase);
        Assert.Empty(controller.PreviewCells);
    }

    [Fact]
    public void DisabledControllerStillDropsAllToolIntents()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var controller = CreateController(sent);
        controller.SetPaintMode(false);
        controller.SetTool(MapViewportTool.Line);

        Assert.False(controller.TryPaint(CellCenter(1), CellCenter(1), MapStrokePhase.Press));
        Assert.Empty(sent);
    }

    [Fact]
    public void RouterSnapshotCarriesToolState()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new
            {
                tool = "eraser",
                brushSize = 3,
                eraseActive = true,
            }),
            "map.tool.set"));

        var snapshot = router.OverlayState.Snapshot;
        Assert.Equal(MapViewportTool.Eraser, snapshot.Tool);
        Assert.True(snapshot.EraseActive);
        Assert.Equal(3, snapshot.BrushSize);
    }

    [Fact]
    public void RouterSnapshotDescendsIntoNestedPickerPayloads()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        // map.undo / map.redo outputs wrap the refreshed picker.
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new
            {
                undone = true,
                picker = new { tool = "line", brushSize = 2 },
            }),
            "map.undo"));

        var snapshot = router.OverlayState.Snapshot;
        Assert.Equal(MapViewportTool.Line, snapshot.Tool);
        Assert.Equal(2, snapshot.BrushSize);
    }

    [Fact]
    public void FrontendFrameForwardsToolStateForTheOverlay()
    {
        // The frame is composed by FrontendGame from the snapshot + controller;
        // verify the record's defaults keep legacy constructors on the brush.
        var frame = new TilemapOverlayFrame(
            true,
            false,
            MapGridType.Square,
            4,
            4,
            32,
            0,
            0,
            null,
            null,
            null,
            1,
            null,
            Array.Empty<TilemapOverlayMapInfo>(),
            new System.Numerics.Vector2(0, 0),
            false,
            null,
            0f);
        Assert.Equal(MapViewportTool.Brush, frame.Tool);
        Assert.Equal(1, frame.BrushSize);
    }

    private static ViewportTilePaintRouter CreateRouter(
        EventBus eventBus,
        List<ViewportTilePaintRequest> sent)
        => new(eventBus, request =>
        {
            sent.Add(request);
            return Task.CompletedTask;
        });
}
