using System.Text.Json;
using Editor.Backend.Events;
using Engine.Core.Gameplay;
using Engine.Frontend.Viewport;
using Microsoft.Xna.Framework;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Phase 3a tilemap grid overlay: pure geometry/culling (all conventions from
/// MapGridMath), the flash registry, the router's picker-payload snapshot, and
/// the minimal wiring source contracts.
/// </summary>
public sealed class TilemapOverlayModelTests
{
    private const float Tile = 32f;

    [Fact]
    public void MapWorldBoundsSquareIsThePaintedRect()
    {
        var (min, max) = TilemapOverlayModel.MapWorldBounds(MapGridType.Square, 4, 3, Tile, Tile);
        Assert.Equal(Vector2.Zero, min);
        Assert.Equal(new Vector2(4 * Tile, 3 * Tile), max);
    }

    [Fact]
    public void MapWorldBoundsIsometricExtendsLeftAndUpOfTheOrigin()
    {
        // Cells (0,0), (3,0), (0,2), (3,2): the left diamond reaches x<0 and the
        // bottom row reaches y = (cols+rows)·h/2.
        var (min, max) = TilemapOverlayModel.MapWorldBounds(MapGridType.Isometric, 4, 3, Tile, Tile);
        Assert.Equal(-((3 - 1) * Tile * 0.5f), min.X);
        Assert.Equal(0f, min.Y);
        Assert.Equal((4 + 1) * Tile * 0.5f, max.X);
        Assert.Equal((4 + 3) * Tile * 0.5f, max.Y);
    }

    [Fact]
    public void MapWorldBoundsDualGridCoversTheInclusiveDisplayRange()
    {
        var (min, max) = TilemapOverlayModel.MapWorldBounds(MapGridType.DualGrid, 4, 3, Tile, Tile);
        Assert.Equal(new Vector2(-0.5f * Tile, -0.5f * Tile), min);
        Assert.Equal(new Vector2((4 + 0.5f) * Tile, (3 + 0.5f) * Tile), max);
    }

    [Fact]
    public void SquareLatticeEmitsOnlyVisibleLines()
    {
        // 100×100 map, one screen of cells (320/32 = 10 → 11 lines per axis,
        // borders included): NOT 2×101 lines for the whole map.
        var lines = TilemapOverlayModel.CollectGridLines(
            MapGridType.Square, 100, 100, Tile, Tile, 0, 0, 320, 320);
        Assert.Equal(22, lines.Count);
        foreach (var line in lines)
        {
            Assert.InRange(Math.Min(line.Start.X, line.End.X), 0, 320);
            Assert.InRange(Math.Min(line.Start.Y, line.End.Y), 0, 320);
        }
    }

    [Fact]
    public void SquareLatticeCullsEverythingWhenTheMapIsOffScreen()
    {
        var lines = TilemapOverlayModel.CollectGridLines(
            MapGridType.Square, 100, 100, Tile, Tile, -3200, -3200, -1000, -1000);
        Assert.Empty(lines);
    }

    [Fact]
    public void SquareLatticeClampsToMapBounds()
    {
        // Visible rect beyond the map's right/bottom edge: lines stop at the
        // map bounds (k ≤ count).
        var lines = TilemapOverlayModel.CollectGridLines(
            MapGridType.Square, 4, 4, Tile, Tile, 0, 0, 4000, 4000);
        Assert.Equal(10, lines.Count); // (4+1) verticals + (4+1) horizontals
        Assert.Contains(lines, line => line.Start.X == 4 * Tile && line.Start.Y == 0 && line.End.Y == 4 * Tile);
    }

    [Fact]
    public void IsometricLatticeCullsALargeMapToOneScreenOfEdges()
    {
        // 100×100 iso map: the full lattice would be ~2·100·101 ≈ 20k edges; a
        // 320×320 visible window must stay orders of magnitude smaller while
        // still covering the window (grown by one tile diagonal).
        var lines = TilemapOverlayModel.CollectGridLines(
            MapGridType.Isometric, 100, 100, Tile, Tile, 0, 0, 320, 320);
        Assert.InRange(lines.Count, 300, 1000);

        // Diagonal edges really are emitted (the iso lattice is not axis-aligned).
        Assert.Contains(lines, line => !line.Start.X.Equals(line.End.X) && !line.Start.Y.Equals(line.End.Y));

        // The window's far corner is covered: edges through corner (10, 0),
        // which projects to ((10)·w/2, (10)·h/2) = (160, 160).
        var corner = MapGridMath.CellToWorld(MapGridType.Isometric, 10, 0, Tile, Tile);
        Assert.Equal(new Vector2(160, 160), corner);
        Assert.Contains(lines, line => line.Start == corner || line.End == corner);
    }

    [Fact]
    public void IsometricLatticeStaysInsideTheMapBounds()
    {
        var lines = TilemapOverlayModel.CollectGridLines(
            MapGridType.Isometric, 20, 20, Tile, Tile, -64, -64, 640, 640);
        var (min, max) = TilemapOverlayModel.MapWorldBounds(MapGridType.Isometric, 20, 20, Tile, Tile);
        foreach (var line in lines)
        {
            // Border lattice corners reach half a tile beyond the painted AABB
            // (the diamond outline vertex), hence one tile of slack.
            Assert.InRange(line.Start.X, min.X - Tile, max.X + Tile);
            Assert.InRange(line.Start.Y, min.Y - Tile, max.Y + Tile);
            Assert.InRange(line.End.X, min.X - Tile, max.X + Tile);
            Assert.InRange(line.End.Y, min.Y - Tile, max.Y + Tile);
        }
    }

    [Fact]
    public void IsometricLatticeCullsEverythingWhenTheMapIsOffScreen()
    {
        var lines = TilemapOverlayModel.CollectGridLines(
            MapGridType.Isometric, 100, 100, Tile, Tile, 8000, 8000, 9000, 9000);
        Assert.Empty(lines);
    }

    [Fact]
    public void DualLatticeIsHalfOffset()
    {
        var lines = TilemapOverlayModel.CollectGridLines(
            MapGridType.DualGrid, 4, 4, Tile, Tile, 0, 0, 2 * Tile, 2 * Tile);
        // Display boundaries at (k+0.5)·tile inside the window: x/y ∈ {0.5t, 1.5t}.
        Assert.Equal(4, lines.Count);
        var verticalXs = lines.Where(line => line.Start.X == line.End.X)
            .Select(line => line.Start.X).Order().ToList();
        Assert.Equal(new float[] { 0.5f * Tile, 1.5f * Tile }, verticalXs);
        var horizontalYs = lines.Where(line => line.Start.Y == line.End.Y)
            .Select(line => line.Start.Y).Order().ToList();
        Assert.Equal(new float[] { 0.5f * Tile, 1.5f * Tile }, horizontalYs);
    }

    [Fact]
    public void DualCornerMarkersRespectTheMarkerCap()
    {
        var markers = TilemapOverlayModel.CollectDualCornerMarkers(100, 100, Tile, Tile, 0, 0, 96, 96);
        // Corners 0..3 per axis fit exactly in the 3-tile window.
        Assert.Equal(16, markers.Count);

        var huge = TilemapOverlayModel.CollectDualCornerMarkers(100, 100, Tile, Tile, 0, 0, 32000, 32000);
        Assert.Empty(huge); // extreme zoom-out emits nothing rather than 10k dots
    }

    [Fact]
    public void CellQuadCornersShape()
    {
        // Square: axis-aligned rect corners.
        var square = TilemapOverlayModel.CellQuadCorners(MapGridType.Square, 2, 3, Tile, Tile);
        Assert.Equal(new Vector2(2 * Tile, 3 * Tile), square[0]);
        Assert.Equal(new Vector2(3 * Tile, 4 * Tile), square[2]);

        // DualGrid: the LOGICAL rect, not the half-offset display quad.
        var dual = TilemapOverlayModel.CellQuadCorners(MapGridType.DualGrid, 2, 3, Tile, Tile);
        Assert.Equal(new Vector2(2 * Tile, 3 * Tile), dual[0]);

        // Isometric: diamond vertices inside the W×H bounding box whose
        // top-left is CellToWorld(1, 0) = ((1−0)·w/2, (1+0)·h/2) = (16, 16).
        var iso = TilemapOverlayModel.CellQuadCorners(MapGridType.Isometric, 1, 0, Tile, Tile);
        Assert.Equal(new Vector2(2 * Tile * 0.5f, Tile * 0.5f), iso[0]);  // top
        Assert.Equal(new Vector2(3 * Tile * 0.5f, Tile), iso[1]);        // right
        Assert.Equal(new Vector2(2 * Tile * 0.5f, 3 * Tile * 0.5f), iso[2]); // bottom
        Assert.Equal(new Vector2(Tile * 0.5f, Tile), iso[3]);           // left
    }

    [Fact]
    public void DualGhostSlotFollowsTheCornerConvention()
    {
        static bool Never(int x, int y) => false;
        static bool Always(int x, int y) => true;
        static Func<int, int, bool> Only(int expectedX, int expectedY)
            => (x, y) => x == expectedX && y == expectedY;

        // Slot 0 draws nothing.
        Assert.Equal(0, TilemapOverlayModel.ResolveDualGhostSlot(Never, 1, 1));

        // Bit order (TL<<3)|(TR<<2)|(BL<<1)|BR.
        Assert.Equal(1 << 3, TilemapOverlayModel.ResolveDualGhostSlot(Only(0, 0), 1, 1));
        Assert.Equal(1 << 2, TilemapOverlayModel.ResolveDualGhostSlot(Only(1, 0), 1, 1));
        Assert.Equal(1 << 1, TilemapOverlayModel.ResolveDualGhostSlot(Only(0, 1), 1, 1));
        Assert.Equal(1, TilemapOverlayModel.ResolveDualGhostSlot(Only(1, 1), 1, 1));
        Assert.Equal(0b1111, TilemapOverlayModel.ResolveDualGhostSlot(Always, 1, 1));

        // Display tile (0,0) has out-of-bounds TL/TR/BL corners: a
        // bounds-respecting fill delegate treats them as empty (BR is in-bounds).
        Assert.Equal(1, TilemapOverlayModel.ResolveDualGhostSlot(Only(0, 0), 0, 0));
        Assert.Equal(1, TilemapOverlayModel.ResolveDualGhostSlot((x, y) => x >= 0 && y >= 0, 0, 0));
    }

    [Fact]
    public void DualGhostSlotAppliesThePendingPaintOverride()
    {
        // Empty grid, painting the BR corner of display (1,1): the resulting
        // slot is the BR-only slot.
        var slot = TilemapOverlayModel.ResolveDualGhostSlot(
            (x, y) => TilemapOverlayModel.IsGridCellFilled(null, 4, 4, x, y),
            1,
            1,
            pendingFillCell: new MapCell(1, 1),
            pendingFill: true);
        Assert.Equal(1, slot);

        // Erase pending on a filled BR corner: the bit drops.
        var erased = TilemapOverlayModel.ResolveDualGhostSlot(
            (x, y) => TilemapOverlayModel.IsGridCellFilled(new[] { 1, 1, 1, 1, 1, 1, 1, 1, 1 }, 3, 3, x, y),
            1,
            1,
            pendingFillCell: new MapCell(1, 1),
            pendingFill: false);
        Assert.Equal(0b1000 | 0b0100 | 0b0010, erased);
    }

    [Fact]
    public void GridFillLookupTreatsOutOfBoundsAsEmpty()
    {
        var values = new[] { 1, 0, 0, 2 }; // 2×2 grid
        Assert.True(TilemapOverlayModel.IsGridCellFilled(values, 2, 2, 0, 0));
        Assert.False(TilemapOverlayModel.IsGridCellFilled(values, 2, 2, 1, 0));
        Assert.True(TilemapOverlayModel.IsGridCellFilled(values, 2, 2, 1, 1));
        Assert.False(TilemapOverlayModel.IsGridCellFilled(values, 2, 2, -1, 0));
        Assert.False(TilemapOverlayModel.IsGridCellFilled(values, 2, 2, 2, 2));
        Assert.False(TilemapOverlayModel.IsGridCellFilled(null, 2, 2, 0, 0));
    }

    [Fact]
    public void WithAlphaKeepsRgbAndSetsAlphaByte()
    {
        var faded = TilemapOverlayModel.WithAlpha(new Color(10, 20, 30), 0.5f);
        Assert.Equal(10, faded.R);
        Assert.Equal(20, faded.G);
        Assert.Equal(30, faded.B);
        Assert.Equal(127, faded.A);
    }

    [Fact]
    public void EraserBrushFootprintCoversTheFullBrushBlock()
    {
        // Size 3 centered on (2,2): the whole 3x3 block (odd sizes center on
        // the hovered cell), all in-bounds on a 4x4 map.
        var cells = TilemapOverlayModel.BrushFootprintCells(2, 2, 3, 4, 4);
        Assert.Equal(9, cells.Count);
        Assert.Equal(new MapCell(1, 1), cells[0]);
        Assert.Equal(new MapCell(3, 3), cells[^1]);
        Assert.All(cells, cell =>
        {
            Assert.InRange(cell.X, 0, 3);
            Assert.InRange(cell.Y, 0, 3);
        });
    }

    [Fact]
    public void EraserBrushFootprintClampsToTheMapEdges()
    {
        // Size 4 at the top-left corner: even sizes extend one cell
        // right/down (offsets -1..2), so only the 2x2 in-bounds part
        // survives on a 2x2 map — the preview erases what painting would.
        var cells = TilemapOverlayModel.BrushFootprintCells(0, 0, 4, 2, 2);
        Assert.Equal(4, cells.Count);
        Assert.Equal(new[] { 0, 1 }, cells.Select(cell => cell.X).Distinct().Order().ToArray());
        Assert.Equal(new[] { 0, 1 }, cells.Select(cell => cell.Y).Distinct().Order().ToArray());
    }

    [Fact]
    public void EraserBrushFootprintSizeOneIsTheHoveredCellOnly()
    {
        Assert.Equal(new[] { new MapCell(3, 2) }, TilemapOverlayModel.BrushFootprintCells(3, 2, 1, 4, 4));
    }
}

public sealed class TilemapOverlayStateTests
{
    [Fact]
    public void FlashIsVisibleWhileYoungAndClearsWhenExpired()
    {
        var state = new TilemapOverlayState();
        Assert.False(state.TryGetFlash(10, out _, out _));

        state.NotePaintedCell(3, 4, 10);
        Assert.True(state.TryGetFlash(10.1, out var cell, out var age));
        Assert.Equal(new MapCell(3, 4), cell);
        Assert.InRange(age, 0.05f, 0.15f);

        // Expired: gone and stays gone.
        Assert.False(state.TryGetFlash(10 + TilemapOverlayState.FlashDurationSeconds + 0.01, out _, out _));
        Assert.False(state.TryGetFlash(11, out _, out _));
    }

    [Fact]
    public void PublishReplacesTheSnapshot()
    {
        var state = new TilemapOverlayState();
        Assert.Equal(TilemapOverlaySnapshot.Empty, state.Snapshot);

        var snapshot = TilemapOverlaySnapshot.Empty with { Columns = 7, Rows = 5 };
        state.Publish(snapshot);
        Assert.Same(snapshot, state.Snapshot);
        state.Publish(null!);
        Assert.Equal(TilemapOverlaySnapshot.Empty, state.Snapshot);
    }
}

public sealed class TilemapOverlayRouterTests
{
    [Fact]
    public void RouterPublishesOverlaySnapshotFromPickerPayload()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            PickerPayload(),
            "map.select"));

        var snapshot = router.OverlayState.Snapshot;
        Assert.Equal(MapGridType.Isometric, snapshot.GridType);
        Assert.Equal(4, snapshot.Columns);
        Assert.Equal(3, snapshot.Rows);
        Assert.Equal(32, snapshot.TileSize);
        Assert.Equal(8, snapshot.OriginX);
        Assert.Equal(4, snapshot.OriginY);
        Assert.Equal(5, snapshot.SelectedTileIndex);
        Assert.Equal(7, snapshot.SelectedTileValue); // from values[5]
        Assert.Equal("tiles/dungeon.png", snapshot.TileSetPath);
        Assert.Equal(256, snapshot.TextureWidth);
        Assert.True(snapshot.EraseActive);
        Assert.Equal(new[] { 0, 1, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0 }, snapshot.GridValues);

        Assert.Equal(2, snapshot.Maps.Count);
        Assert.True(snapshot.Maps[0].Active);
        Assert.True(snapshot.Maps[0].Visible);
        Assert.Equal("Ground", snapshot.Maps[0].Name);
        Assert.Equal(16, snapshot.Maps[1].OriginX);
        Assert.False(snapshot.Maps[1].Visible);
        Assert.Equal(MapGridType.Square, snapshot.Maps[1].GridType);

        // A MapTileChanged payload must never flip the paint input policy.
        Assert.False(router.Controller.Enabled);
    }

    [Fact]
    public void RouterPaintModeEventEnablesControllerAndKeepsSnapshotData()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            PickerPayload(),
            "map.select"));
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            JsonSerializer.SerializeToElement(new { paintMode = true }),
            "map.paint.mode.set"));

        Assert.True(router.Controller.Enabled);
        Assert.Equal(MapGridType.Isometric, router.Controller.GridType);
        // Snapshot data survives a payload that carries only paintMode.
        Assert.Equal(4, router.OverlayState.Snapshot.Columns);
        Assert.NotNull(router.OverlayState.Snapshot.GridValues);
    }

    [Fact]
    public void RouterSnapshotSelectedValueFallsBackToTileIndex()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        var payload = PickerPayload();
        // Remove the bound custom value: GetCustomValueForTile falls back to the index.
        var element = JsonSerializer.SerializeToElement(new
        {
            tileSize = 32,
            gridWidth = 4,
            gridHeight = 3,
            selectedTileIndex = 9,
        });
        bus.Publish(new EditorEvent(EditorEventTypes.MapTileChanged, element, "map.tile.select"));

        Assert.Equal(9, router.OverlayState.Snapshot.SelectedTileIndex);
        Assert.Equal(9, router.OverlayState.Snapshot.SelectedTileValue);
    }

    [Fact]
    public void RouterHoverAndLastPaintedCellTrackTheController()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);
        router.Controller.Configure(32, 1, 8, 4, 4, 3);
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapPaintModeChanged,
            JsonSerializer.SerializeToElement(new { paintMode = true }),
            "map.paint.mode.set"));

        Assert.False(router.Controller.HasHover);
        router.Controller.SetHover(8 + 33, 4 + 33);
        Assert.True(router.Controller.HasHover);
        Assert.Equal(41f, router.Controller.HoverWorldX);
        Assert.Equal(37f, router.Controller.HoverWorldY);

        Assert.True(router.Controller.TryPaint(8 + 33, 4 + 33));
        Assert.Equal(new MapCell(1, 1), router.Controller.LastPaintedCell);

        router.Controller.ClearHover();
        Assert.False(router.Controller.HasHover);
    }

    [Fact]
    public void RouterPublishesSprSheetMetricsFromPickerPayload()
    {
        var sent = new List<ViewportTilePaintRequest>();
        var bus = new EventBus();
        using var router = CreateRouter(bus, sent);

        // 18px art + 1px spacing at 19px pitch, 2px margin: the binding the
        // ghost overlay must slice by instead of uniform tileSize squares.
        var bound = JsonSerializer.SerializeToElement(new
        {
            tileSize = 32,
            sprSheetPath = "tiles/dungeon.sprsheet",
            sprCellWidth = 18,
            sprCellHeight = 18,
            sprSpacing = 1,
            sprMargin = 2,
        });
        bus.Publish(new EditorEvent(EditorEventTypes.MapTileChanged, bound, "map.tile.select"));
        var snapshot = router.OverlayState.Snapshot;
        Assert.Equal(new TileSheetMetrics(18, 18, 1, 2), snapshot.SprSheet);

        // A legacy payload without spr* fields keeps the previous binding.
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new { tileSize = 32 }),
            "map.tile.select"));
        Assert.Equal(new TileSheetMetrics(18, 18, 1, 2), router.OverlayState.Snapshot.SprSheet);

        // A payload carrying zero dims (the DTO always serializes them) resets
        // to unbound — the legacy uniform slicing.
        bus.Publish(new EditorEvent(
            EditorEventTypes.MapTileChanged,
            JsonSerializer.SerializeToElement(new { tileSize = 32, sprCellWidth = 0, sprCellHeight = 0 }),
            "map.tile.select"));
        Assert.Equal(TileSheetMetrics.None, router.OverlayState.Snapshot.SprSheet);
    }

    private static ViewportTilePaintRouter CreateRouter(EventBus bus, List<ViewportTilePaintRequest> sent)
        => new(bus, request =>
        {
            sent.Add(request);
            return Task.CompletedTask;
        });

    private static JsonElement PickerPayload()
        => JsonSerializer.SerializeToElement(new
        {
            paintMode = false,
            tileSize = 32,
            gridWidth = 4,
            gridHeight = 3,
            originX = 8.0,
            originY = 4.0,
            gridType = "Isometric",
            selectedTileIndex = 5,
            values = new Dictionary<int, int> { [5] = 7 },
            texturePath = "tiles/dungeon.png",
            textureWidth = 256,
            gridValues = new[] { 0, 1, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0 },
            eraseActive = true,
            visibleMaps = new object[]
            {
                new
                {
                    name = "Ground",
                    originX = 0.0,
                    originY = 0.0,
                    width = 4,
                    height = 3,
                    tileSize = 32,
                    gridType = "Isometric",
                    active = true,
                    visible = true,
                },
                new
                {
                    name = "Decor",
                    originX = 16.0,
                    originY = 8.0,
                    width = 2,
                    height = 2,
                    tileSize = 32,
                    gridType = "Square",
                    active = false,
                    visible = false,
                },
            },
        });
}

/// <summary>
/// Wiring source contracts for the Phase 3a overlay: the renderer keeps its
/// minimal guarded hook (no batch restructuring), and the data path never
/// touches scene objects.
/// </summary>
public sealed class TilemapOverlayWiringTests
{
    [Fact]
    public void RendererHooksTheOverlayWithOneGuardedCall()
    {
        var source = ReadSource("Engine.Frontend", "Viewport", "FrontendViewportRenderer.cs");
        Assert.Contains("DrawTilemapGridOverlay(session, frame, gameViewport)", source, StringComparison.Ordinal);
        Assert.Contains("public TilemapOverlayFrame? TilemapOverlayFrame { get; set; }", source, StringComparison.Ordinal);
        // The hook keeps the play-mode guard next to it.
        var hookIndex = source.IndexOf("DrawTilemapGridOverlay(session, frame, gameViewport)", StringComparison.Ordinal);
        var guard = source.LastIndexOf("if (!frame.PlayModeActive)", hookIndex, StringComparison.Ordinal);
        Assert.True(guard >= 0 && hookIndex - guard < 200, "Overlay hook lost its play-mode guard.");
    }

    [Fact]
    public void FrontendGameComposesTheOverlayFrameFromControllerAndSnapshot()
    {
        var source = ReadSource("Engine.Frontend", "Viewport", "FrontendGame.cs");
        Assert.Contains("BuildTilemapOverlayFrame", source, StringComparison.Ordinal);
        Assert.Contains("TilemapOverlayState? tilemapOverlayState = null", source, StringComparison.Ordinal);
        Assert.Contains("_paintController.SetHover", source, StringComparison.Ordinal);
        Assert.Contains("NotePaintedCell", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ProgramWiresTheRouterOverlayStateIntoTheGame()
    {
        var source = ReadSource("Engine.Frontend", "Program.cs");
        Assert.Contains("tilemapOverlayState: paintRouter.OverlayState", source, StringComparison.Ordinal);
    }

    [Fact]
    public void OverlayDataPathNeverReadsSceneObjects()
    {
        // The overlay and its snapshot types must not reference the scene or
        // engine Map types — data crosses only through picker payloads.
        var overlaySource = ReadSource("Engine.Frontend", "Viewport", "TilemapGridOverlay.cs");
        var frameSource = ReadSource("Engine.Frontend", "Viewport", "TilemapOverlayFrame.cs");
        var stateSource = ReadSource("Engine.Frontend", "Viewport", "TilemapOverlayState.cs");
        foreach (var source in new[] { overlaySource, frameSource, stateSource })
        {
            Assert.DoesNotContain("GameScene", source, StringComparison.Ordinal);
            Assert.DoesNotContain("Engine.Core.ECS", source, StringComparison.Ordinal);
            Assert.DoesNotContain("SceneMaps", source, StringComparison.Ordinal);
            Assert.DoesNotContain("Editor.Backend", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EraserHoverResolvesTheSharedBrushFootprintHelper()
    {
        // The erase branch must render the full brush footprint through the
        // shared pure helper (same math as painting), not just the hovered
        // quad.
        var overlaySource = ReadSource("Engine.Frontend", "Viewport", "TilemapGridOverlay.cs");
        Assert.Contains(
            "TilemapOverlayModel.BrushFootprintCells(",
            overlaySource,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ShapeToolDragPreviewsUseTheCyanTone()
    {
        // Rect-fill/line drag previews are drawn in cyan so they stay
        // distinct from the accent edit-target lattice.
        var overlaySource = ReadSource("Engine.Frontend", "Viewport", "TilemapGridOverlay.cs");
        Assert.Contains(
            "previewFill = TilemapOverlayModel.WithAlpha(target.ThemeColor(\"cyan\")",
            overlaySource,
            StringComparison.Ordinal);
        var previewIndex = overlaySource.IndexOf("if (frame.PreviewRect is { } preview)", StringComparison.Ordinal);
        var outlineIndex = overlaySource.IndexOf("WithAlpha(target.ThemeColor(\"cyan\"), 0.95f)", previewIndex, StringComparison.Ordinal);
        Assert.True(outlineIndex > previewIndex, "PreviewRect outline lost its cyan tone.");
    }

    private static string ReadSource(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { RepositoryRoot }.Concat(parts).ToArray()));

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
