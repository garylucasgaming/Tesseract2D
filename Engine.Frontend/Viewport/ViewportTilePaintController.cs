using Editor.Backend.Maps;
using Engine.Core.Gameplay;

namespace Engine.Frontend.Viewport;

/// <summary>
/// A paint intent raised by the native viewport. It carries only the internal
/// paint-route id, the viewport tool state (Phase 3b) and cell coordinates;
/// the actual painting stays with the MapToolService tool primitives invoked
/// by the frontend host.
/// </summary>
public sealed record ViewportTilePaintRequest(
    string CommandId,
    int X,
    int Y,
    MapViewportTool Tool = MapViewportTool.Brush,
    int BrushSize = 1,
    MapStrokePhase Phase = MapStrokePhase.Press);

/// <summary>
/// Injectable, MonoGame-free router from viewport WORLD coordinates to the
/// internal tile paint route (not a catalog command). FrontendGame converts the
/// click through the editor camera (pan/zoom/letterbox honored) before handing it
/// over. Tests drive it directly without starting a game loop.
/// Cell picking is delegated to <see cref="MapGridMath"/>; the grid type follows
/// the active map's <c>GridType</c> (Square is the legacy default).
/// Phase 3b: the controller also owns the client side of the tool set —
/// active tool, brush size, the press anchor, shape-tool previews and
/// stroke-phase bookkeeping (the backend applies the actual edits and the
/// coalesced undo entries).
/// </summary>
public sealed class ViewportTilePaintController
{
    private const string PaintCommandId = "map.tile.paint";

    private readonly Action<ViewportTilePaintRequest> _send;
    private int _tileSize;
    private double _scale;
    private double _originX;
    private double _originY;
    private int _columns;
    private int _rows;
    private MapGridType _gridType = MapGridType.Square;
    private MapViewportTool _tool = MapViewportTool.Brush;
    private int _brushSize = 1;
    private MapCell? _anchor;
    private MapCell? _lastSent;

    public ViewportTilePaintController(
        Action<ViewportTilePaintRequest> send,
        int tileSize,
        int scale,
        int originX,
        int originY,
        int columns,
        int rows,
        MapGridType gridType = MapGridType.Square)
    {
        ArgumentNullException.ThrowIfNull(send);
        _send = send;
        Configure(tileSize, scale, originX, originY, columns, rows, gridType);
    }

    public bool Enabled { get; private set; }

    /// <summary>World-space units per tile cell (tile size × scale).</summary>
    public int CellPixels => Math.Max(1, (int)Math.Round(_tileSize * _scale));

    /// <summary>The projection/picking model currently configured.</summary>
    public MapGridType GridType => _gridType;

    /// <summary>Configured cell size in world units (the overlay lattice spacing).</summary>
    public int TileSize => _tileSize;

    public int Columns => _columns;

    public int Rows => _rows;

    public double OriginX => _originX;

    public double OriginY => _originY;

    /// <summary>Active viewport tool (Phase 3b).</summary>
    public MapViewportTool Tool => _tool;

    /// <summary>Brush footprint size, clamped to 1–4.</summary>
    public int BrushSize => _brushSize;

    /// <summary>World position the mouse currently hovers (world units, camera-converted).</summary>
    public float HoverWorldX { get; private set; }

    public float HoverWorldY { get; private set; }

    public bool HasHover { get; private set; }

    /// <summary>The last cell a successful footprint paint targeted (for the painted-cell flash).</summary>
    public MapCell? LastPaintedCell { get; private set; }

    /// <summary>Rectangle-tool drag preview (anchor → hover), null when not dragging.</summary>
    public MapCellRect? PreviewRect { get; private set; }

    /// <summary>Line-tool drag preview (Bresenham anchor → hover), empty when not dragging.</summary>
    public IReadOnlyList<MapCell> PreviewCells { get; private set; } = Array.Empty<MapCell>();

    /// <summary>True while a shape tool is dragging an anchor.</summary>
    public bool HasPreview => PreviewRect is not null || PreviewCells.Count > 0;

    public void SetPaintMode(bool enabled) => Enabled = enabled;

    /// <summary>Switches the viewport tool and drops any in-flight stroke preview.</summary>
    public void SetTool(MapViewportTool tool)
    {
        _tool = tool;
        ResetStroke();
    }

    /// <summary>Sets the brush footprint size, clamped to 1–4.</summary>
    public void SetBrushSize(int size) => _brushSize = Math.Clamp(size, 1, 4);

    /// <summary>Tracks the cursor's world position for the overlay brush (mouse-move hover path).</summary>
    public void SetHover(float worldX, float worldY)
    {
        HoverWorldX = worldX;
        HoverWorldY = worldY;
        HasHover = true;
    }

    public void ClearHover() => HasHover = false;

    public void Configure(
        int tileSize,
        double scale,
        double originX,
        double originY,
        int columns,
        int rows,
        MapGridType gridType = MapGridType.Square)
    {
        _tileSize = tileSize;
        _scale = scale;
        _originX = originX;
        _originY = originY;
        _columns = columns;
        _rows = rows;
        _gridType = gridType;
    }

    /// <summary>
    /// Maps one WORLD-space click (already converted through the editor camera)
    /// to a cell via <see cref="MapGridMath.TryWorldToCell"/> and sends a
    /// Phase 3b tool intent. Floor semantics
    /// match the WinForms painter: a click at the very edge of a cell belongs to
    /// that cell, and coordinates left of the map's authored origin are rejected
    /// rather than truncated into cell 0 (Isometric is the exception: valid
    /// diamonds extend left/up of the origin, so negatives are computed).
    /// Stroke phases: Press opens the stroke, Drag continues footprint tools
    /// (deduplicated per cell; shape tools only update the local preview),
    /// Release completes shape tools / commits the backend undo entry.
    /// </summary>
    public bool TryPaint(float worldX, float worldY) => TryPaint(worldX, worldY, MapStrokePhase.Press);

    public bool TryPaint(float worldX, float worldY, MapStrokePhase phase)
    {
        if (!Enabled)
            return false;

        if (_tileSize <= 0 || _scale <= 0 || _columns <= 0 || _rows <= 0)
            return false;

        // The map's world-space origin shifts cell (0,0); picking subtracts it so
        // offset maps still resolve clicks to the cell the renderer drew there.
        // Tile width/height are the cell size in camera units; the isometric
        // diamond ratio depends on the projection formula only, so the uniform
        // zoom applied to both axes keeps the math valid.
        var cellPixels = CellPixels;
        if (!MapGridMath.TryWorldToCell(
                _gridType,
                worldX - (float)_originX,
                worldY - (float)_originY,
                _columns,
                _rows,
                cellPixels,
                cellPixels,
                out var x,
                out var y))
        {
            return false;
        }

        var cell = new MapCell(x, y);
        var footprintTool = _tool is MapViewportTool.Brush or MapViewportTool.Eraser;
        var send = false;
        switch (phase)
        {
            case MapStrokePhase.Press:
                _anchor = cell;
                _lastSent = cell;
                send = true;
                break;

            case MapStrokePhase.Drag:
                if (footprintTool)
                {
                    // One intent per cell change; revisiting a cell is a no-op
                    // on the backend (journal skips unchanged writes).
                    if (_lastSent == cell)
                    {
                        UpdatePreview(cell);
                        return false;
                    }

                    _lastSent = cell;
                    send = true;
                }

                break;

            case MapStrokePhase.Release:
                // The backend commits any open stroke, so the release is sent
                // even when the press never landed in this controller.
                send = true;
                _lastSent = null;
                break;
        }

        if (send)
        {
            _send(new ViewportTilePaintRequest(PaintCommandId, x, y, _tool, _brushSize, phase));
        }

        if (send && phase is MapStrokePhase.Press or MapStrokePhase.Release)
        {
            LastPaintedCell = cell;
        }

        if (phase == MapStrokePhase.Release)
        {
            _anchor = null;
            UpdatePreview(cell);
            return send;
        }

        UpdatePreview(cell);
        return send;
    }

    private void ResetStroke()
    {
        _anchor = null;
        _lastSent = null;
        PreviewRect = null;
        PreviewCells = Array.Empty<MapCell>();
    }

    private void UpdatePreview(MapCell hover)
    {
        if (_anchor is not { } anchor)
        {
            PreviewRect = null;
            PreviewCells = Array.Empty<MapCell>();
            return;
        }

        switch (_tool)
        {
            case MapViewportTool.RectangleFill:
                PreviewRect = MapCellRect.FromCornerCells(anchor, hover);
                PreviewCells = Array.Empty<MapCell>();
                break;

            case MapViewportTool.Line:
                PreviewRect = null;
                PreviewCells = LineCells(anchor, hover).ToArray();
                break;

            default:
                PreviewRect = null;
                PreviewCells = Array.Empty<MapCell>();
                break;
        }
    }

    /// <summary>Bresenham between two cells (inclusive) — mirrors the backend line fill.</summary>
    private static IEnumerable<MapCell> LineCells(MapCell a, MapCell b)
    {
        var dx = Math.Abs(b.X - a.X);
        var dy = -Math.Abs(b.Y - a.Y);
        var stepX = a.X < b.X ? 1 : -1;
        var stepY = a.Y < b.Y ? 1 : -1;
        var error = dx + dy;
        var x = a.X;
        var y = a.Y;
        while (true)
        {
            yield return new MapCell(x, y);
            if (x == b.X && y == b.Y)
                yield break;

            var error2 = 2 * error;
            if (error2 >= dy)
            {
                error += dy;
                x += stepX;
            }

            if (error2 <= dx)
            {
                error += dx;
                y += stepY;
            }
        }
    }
}
