namespace Engine.Frontend.Viewport;

/// <summary>
/// A paint intent raised by the native viewport. It carries only the approved
/// command id and cell coordinates; dispatch stays with the frontend host.
/// </summary>
public sealed record ViewportTilePaintRequest(string CommandId, int X, int Y);

/// <summary>
/// Injectable, MonoGame-free router from viewport WORLD coordinates to a
/// <c>map.tile.paint</c> command. FrontendGame converts the click through the
/// editor camera (pan/zoom/letterbox honored) before handing it over. Tests
/// drive it directly without starting a game loop.
/// </summary>
public sealed class ViewportTilePaintController
{
    private const string PaintCommandId = "map.tile.paint";

    private readonly Action<ViewportTilePaintRequest> _send;
    private int _tileSize;
    private double _scale;
    private int _originX;
    private int _originY;
    private int _columns;
    private int _rows;

    public ViewportTilePaintController(
        Action<ViewportTilePaintRequest> send,
        int tileSize,
        int scale,
        int originX,
        int originY,
        int columns,
        int rows)
    {
        ArgumentNullException.ThrowIfNull(send);
        _send = send;
        Configure(tileSize, scale, originX, originY, columns, rows);
    }

    public bool Enabled { get; private set; }

    /// <summary>World-space units per tile cell (tile size × scale).</summary>
    public int CellPixels => Math.Max(1, (int)Math.Round(_tileSize * _scale));

    public void SetPaintMode(bool enabled) => Enabled = enabled;

    public void Configure(int tileSize, double scale, int originX, int originY, int columns, int rows)
    {
        _tileSize = tileSize;
        _scale = scale;
        _originX = originX;
        _originY = originY;
        _columns = columns;
        _rows = rows;
    }

    /// <summary>
    /// Maps one WORLD-space click (already converted through the editor camera)
    /// to a cell. Floor semantics match the WinForms painter: a click at the very
    /// edge of a cell belongs to that cell, and coordinates left of the map
    /// origin are rejected rather than truncated into cell 0.
    /// </summary>
    public bool TryPaint(float worldX, float worldY)
    {
        if (!Enabled)
            return false;

        if (_tileSize <= 0 || _scale <= 0 || _columns <= 0 || _rows <= 0)
            return false;

        var relativeX = worldX - _originX;
        var relativeY = worldY - _originY;
        if (relativeX < 0f || relativeY < 0f)
            return false;

        var cellPixels = CellPixels;
        var x = (int)Math.Floor(relativeX / cellPixels);
        var y = (int)Math.Floor(relativeY / cellPixels);
        if (x >= _columns || y >= _rows)
            return false;

        _send(new ViewportTilePaintRequest(PaintCommandId, x, y));
        return true;
    }
}
