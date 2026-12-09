using Editor.Backend.Commands;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Tools;
using Editor.Backend.Viewport;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using System;

namespace Editor.Backend.Maps;

/// <summary>
/// Backend state for the React tile picker. Tile identity/value state stays in the
/// live Map; every result is a DTO and no Map, Grid, or DataComponent crosses the
/// command boundary.
/// </summary>
internal sealed class MapToolService
{
    private const string PngDataUrlPrefix = "data:image/png;base64,";
    private const int MinTileValue = -9999;
    private const int MaxTileValue = 9999;

    /// <summary>
    /// Upper bound on grid cells serialized into picker payloads for the
    /// viewport overlay's dual-grid ghost. Larger maps omit <c>GridValues</c>
    /// and the overlay degrades to outline-only ghosts.
    /// </summary>
    internal const int OverlayGridCellCap = 10_000;

    private readonly EditorSceneSession _session;
    private readonly ToolSession _tools;
    private readonly ViewportToolModeService _modes;
    private double _scale = 1;
    private int? _selectedTileIndex;
    private string? _selectedRowId;
    private bool _requestedPaintMode;

    // Phase 3b viewport tool state.
    private MapViewportTool _tool = MapViewportTool.Brush;
    private int _brushSize = 1;
    private MapCell? _toolAnchor;

    // Phase 3b stroke journal: one coalesced undo entry per mouse stroke.
    private Map? _strokeMap;
    private List<MapCellEdit>? _strokeEdits;
    private Dictionary<(int, int), int>? _strokeEditIndex;
    private UndoStack? _undoStackOverride;

    public MapToolService(EditorSceneSession session, ToolSession tools, ViewportToolModeService modes)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(modes);

        _session = session;
        _tools = tools;
        _modes = modes;
    }

    /// <summary>
    /// The non-requested gate terms: Tile Paint is the active viewport tool, the
    /// Tilemap window is open, and the simulation is not playing. Enabling paint
    /// requires these terms up front; disabling is always accepted.
    /// </summary>
    private bool GateTermsSatisfied
        => string.Equals(_modes.Mode, ViewportToolModes.TilePaint, StringComparison.Ordinal)
           && _tools.IsOpen(BuiltInToolIds.Tilemap)
           && !string.Equals(_session.SimulationMode, SimulationModes.Playing, StringComparison.Ordinal);

    /// <summary>
    /// A paint request is effective only while its gate terms remain satisfied.
    /// </summary>
    public bool EffectivePaintMode => _requestedPaintMode && GateTermsSatisfied;

    internal bool ResetPaintMode()
    {
        if (!_requestedPaintMode)
            return false;

        _requestedPaintMode = false;
        return true;
    }

    public MapListDto List()
    {
        var scene = _session.RequireActiveScene();
        var active = scene.ActiveMap;
        // The panel renders layer order, so expose the same ordering the renderer uses.
        var maps = scene.SceneMaps
            .OrderBy(map => map.LayerOrder)
            .Select(map => new MapSummaryDto(
                map.MapName,
                map.Width,
                map.Height,
                map.TileSize,
                map.TileSetPath,
                map.TileDatabaseName,
                ReferenceEquals(map, active),
                map.IsEnabled,
                map.LayerOrder,
                map.GridType.ToString(),
                map.CollisionEnabled))
            .ToArray();

        return new MapListDto(active.MapName, maps, Picker(active));
    }

    public MapSelectionDto Select(string mapName)
    {
        var scene = _session.RequireActiveScene();
        var index = FindIndex(scene, mapName);
        if (index < 0)
        {
            throw new InvalidOperationException($"Unknown map '{mapName}'.");
        }

        scene.ActiveMapIndex = index;
        var map = scene.ActiveMap;
        return new MapSelectionDto(
            map.MapName,
            map.Width,
            map.Height,
            map.TileSize,
            map.TileSetPath,
            map.TileDatabaseName,
            Picker(map));
    }

    /// <summary>
    /// Creates an empty map, appends it to the scene's map list, and makes it the
    /// edit target. Size/tile-size/database follow the current edit target so the
    /// new map is immediately paintable.
    /// </summary>
    public MapListDto Create(MapCreateRequest request)
    {
        if (request.Width <= 0)
        {
            throw new ArgumentException("'width' must be greater than zero.", nameof(request.Width));
        }

        if (request.Height <= 0)
        {
            throw new ArgumentException("'height' must be greater than zero.", nameof(request.Height));
        }

        var scene = _session.RequireActiveScene();
        var template = scene.ActiveMap;
        var name = string.IsNullOrWhiteSpace(request.MapName)
            ? GenerateMapName(scene)
            : RequireUniqueName(scene, request.MapName!.Trim());

        var map = scene.AddNewMap(request.Width, request.Height);
        map.MapName = name;
        map.TileSize = template.TileSize;
        map.TileDatabaseName = template.TileDatabaseName;
        return List();
    }

    /// <summary>
    /// Removes a map from the scene. Deleting the active map moves the edit target
    /// to the following map (or the last remaining one); the last map cannot be deleted.
    /// </summary>
    public MapListDto Delete(string mapName)
    {
        var scene = _session.RequireActiveScene();
        var index = FindIndex(scene, mapName);
        if (index < 0)
        {
            throw new InvalidOperationException($"Unknown map '{mapName}'.");
        }

        if (scene.SceneMaps.Count <= 1)
        {
            throw new InvalidOperationException("Cannot delete the last map in the scene.");
        }

        var activeIndex = scene.ActiveMapIndex;
        scene.SceneMaps.RemoveAt(index);

        if (index < activeIndex)
        {
            // The active map itself shifted one slot earlier.
            scene.ActiveMapIndex = activeIndex - 1;
        }
        else if (index == activeIndex)
        {
            // The active map is gone: fall back to the map that now occupies the
            // slot (its successor), clamped to the last remaining map.
            scene.ActiveMapIndex = Math.Min(activeIndex, scene.SceneMaps.Count - 1);
        }

        return List();
    }

    /// <summary>
    /// Duplicates a map (grid values, tile data, bindings, properties, tileset,
    /// origin, visibility) and inserts the copy directly after the source.
    /// </summary>
    public MapListDto Duplicate(MapDuplicateRequest request)
    {
        var scene = _session.RequireActiveScene();
        var sourceIndex = FindIndex(scene, request.MapName);
        if (sourceIndex < 0)
        {
            throw new InvalidOperationException($"Unknown map '{request.MapName}'.");
        }

        var source = scene.SceneMaps[sourceIndex];
        var name = string.IsNullOrWhiteSpace(request.NewName)
            ? RequireUniqueName(scene, $"{source.MapName} Copy")
            : RequireUniqueName(scene, request.NewName!.Trim());

        var copy = new Map(source.Width, source.Height)
        {
            MapName = name,
            TileSize = source.TileSize,
            LayerOrder = source.LayerOrder,
            TileSetPath = source.TileSetPath,
            IsEnabled = source.IsEnabled,
            Origin = source.Origin,
            ScrollFactor = source.ScrollFactor,
            TileDatabaseName = source.TileDatabaseName,
            TileProperties = new Dictionary<int, int>(source.TileProperties),
            TileIndexDataDictionary = source.TileIndexDataDictionary.ToDictionary(
                kvp => kvp.Key,
                kvp => (DataComponent)kvp.Value.Clone()),
        };
        copy.Grid = (int[,])source.Grid.Clone();
        copy.ContextScene = scene;

        var insertIndex = sourceIndex + 1;
        scene.SceneMaps.Insert(insertIndex, copy);
        if (insertIndex <= scene.ActiveMapIndex)
        {
            // The active map shifted one slot later.
            scene.ActiveMapIndex = scene.ActiveMapIndex + 1;
        }

        return List();
    }

    public MapListDto Rename(MapRenameRequest request)
    {
        var scene = _session.RequireActiveScene();
        var index = FindIndex(scene, request.MapName);
        if (index < 0)
        {
            throw new InvalidOperationException($"Unknown map '{request.MapName}'.");
        }

        var map = scene.SceneMaps[index];
        var name = RequireUniqueName(scene, request.NewName, exclude: map);
        map.MapName = name;
        return List();
    }

    public MapListDto Resize(MapResizeRequest request)
    {
        if (request.Width <= 0)
        {
            throw new ArgumentException("'width' must be greater than zero.", nameof(request.Width));
        }

        if (request.Height <= 0)
        {
            throw new ArgumentException("'height' must be greater than zero.", nameof(request.Height));
        }

        var scene = _session.RequireActiveScene();
        RequireMap(scene, request.MapName).Resize(request.Width, request.Height);

        return List();
    }

    public MapListDto Reorder(MapReorderRequest request)
    {
        var scene = _session.RequireActiveScene();
        var target = RequireMap(scene, request.MapName);
        var count = scene.SceneMaps.Count;
        var order = Math.Clamp(request.Order, 0, count - 1);

        var ordered = scene.SceneMaps.OrderBy(map => map.LayerOrder).ToList();
        ordered.Remove(target);
        ordered.Insert(order, target);
        for (var position = 0; position < ordered.Count; position++)
        {
            ordered[position].LayerOrder = position;
        }

        return List();
    }

    public MapListDto SetEnabled(MapSetEnabledRequest request)
    {
        var scene = _session.RequireActiveScene();
        RequireMap(scene, request.MapName).IsEnabled = request.Enabled;
        return List();
    }

    /// <summary>
    /// Phase 6b map-level collision gate: when enabled, the runtime tilemap
    /// collider system generates static fixtures for this map's hasCollider
    /// cells; when disabled, its colliders are removed at the next play tick.
    /// </summary>
    public MapListDto SetCollisionEnabled(MapSetCollisionEnabledRequest request)
    {
        var scene = _session.RequireActiveScene();
        RequireMap(scene, request.MapName).CollisionEnabled = request.Enabled;
        return List();
    }

    /// <summary>
    /// Sets a map's grid type (Square / DualGrid / Isometric). The W×H grid
    /// data is kept; rendered visuals and viewport picking shift to the new
    /// projection, which is why the tool warns before calling this.
    /// </summary>
    public MapListDto SetGridType(MapGridTypeRequest request)
    {
        if (!Enum.TryParse<MapGridType>(request.GridType, ignoreCase: true, out var gridType))
        {
            throw new ArgumentException(
                $"Unknown grid type '{request.GridType}'. Supported: Square, DualGrid, Isometric.",
                nameof(request.GridType));
        }

        var scene = _session.RequireActiveScene();
        RequireMap(scene, request.MapName).GridType = gridType;
        return List();
    }

    public TilePickerDto SetTileSize(TileSizeRequest request)
    {
        if (request.TileSize <= 0)
        {
            throw new ArgumentException("'tileSize' must be greater than zero.", nameof(request.TileSize));
        }

        if (request.Scale <= 0)
        {
            throw new ArgumentException("'scale' must be greater than zero.", nameof(request.Scale));
        }

        var map = _session.RequireActiveScene().ActiveMap;
        map.TileSize = request.TileSize;
        _scale = request.Scale;
        return Picker(map);
    }

    public TilePickerDto BindTile(int tileIndex, string? rowId)
    {
        if (tileIndex < 0)
        {
            throw new ArgumentException(
                "'tileIndex' must be greater than or equal to zero.",
                nameof(tileIndex));
        }

        var map = _session.RequireActiveScene().ActiveMap;
        if (string.IsNullOrWhiteSpace(rowId))
        {
            map.TileIndexDataDictionary.Remove(tileIndex);
            map.RebuildTileDataGrid();
            _selectedTileIndex = tileIndex;
            _selectedRowId = null;
            return Picker(map);
        }

        var row = RequireRow(map, rowId);
        map.TileIndexDataDictionary[tileIndex] = row;
        map.RebuildTileDataGrid();
        _selectedTileIndex = tileIndex;
        _selectedRowId = row.AssetID.ToString("D");
        return Picker(map);
    }

    public TilePickerDto SelectTile(int tileIndex)
    {
        if (tileIndex < 0)
        {
            throw new ArgumentException(
                "'tileIndex' must be greater than or equal to zero.",
                nameof(tileIndex));
        }

        var map = _session.RequireActiveScene().ActiveMap;
        _selectedTileIndex = tileIndex;
        _selectedRowId = TypeBindings(map, ResolveRows(map)).TryGetValue(tileIndex, out var rowId)
            ? rowId
            : null;
        return Picker(map);
    }

    public TilePickerDto SetCustomValue(TileIndexValueRequest request)
    {
        if (request.TileIndex < 0)
        {
            throw new ArgumentException(
                "'tileIndex' must be greater than or equal to zero.",
                nameof(request.TileIndex));
        }

        if (request.Value < MinTileValue || request.Value > MaxTileValue)
        {
            throw new ArgumentException(
                $"'value' must be between {MinTileValue} and {MaxTileValue}.",
                nameof(request.Value));
        }

        var map = _session.RequireActiveScene().ActiveMap;
        map.TileProperties[request.TileIndex] = request.Value;
        _selectedTileIndex = request.TileIndex;
        return Picker(map);
    }

    public TilePickerDto SetPaintMode(bool enabled)
    {
        if (enabled && !GateTermsSatisfied)
        {
            throw new CommandBlockedException(
                "Tile painting requires Tile Paint mode, an open Tilemap tool, and an editor simulation state.");
        }

        var map = _session.RequireActiveScene().ActiveMap;
        _requestedPaintMode = enabled;
        return Picker(map);
    }

    public MapTilePaintDto Paint(CellRequest request)
    {
        RequireEffectivePaintMode();
        var map = _session.RequireActiveScene().ActiveMap;
        RequireCell(map, request.X, request.Y);

        var (row, value) = RequireSelectedTile(map);
        BeginStroke(map);
        WriteCell(map, request.X, request.Y, value, (DataComponent)row.Clone());
        CommitStroke();

        return new MapTilePaintDto(
            map.MapName,
            request.X,
            request.Y,
            row.AssetID.ToString("D"),
            value);
    }

    /// <summary>
    /// Viewport-only paint entry (no catalog command since the tilemap trim).
    /// Paints the selected row into a cell of the edit target and returns the
    /// refreshed picker DTO so the caller can publish <c>MapTileChanged</c> itself.
    /// The write is journaled as its own single-edit undo entry.
    /// </summary>
    internal TilePickerDto PaintForViewport(CellRequest request)
    {
        Paint(request);
        return Picker(_session.RequireActiveScene().ActiveMap);
    }

    /// <summary>Test/host seam: overrides the undo stack resolved from <see cref="MapUndoRoute"/>.</summary>
    internal UndoStack? UndoStackOverride
    {
        set => _undoStackOverride = value;
    }

    private UndoStack? UndoStack => _undoStackOverride ?? MapUndoRoute.UndoStack;

    /// <summary>
    /// Applies one viewport tool intent (tool + brush size + stroke phase +
    /// hovered cell) to the edit target. The paint gate applies to every
    /// phase of every tool. Returns the refreshed picker and whether the grid
    /// was mutated (so the caller can mark the scene dirty).
    /// </summary>
    internal ViewportToolResult ApplyViewportTool(ViewportToolIntent intent)
    {
        RequireEffectivePaintMode();
        var map = _session.RequireActiveScene().ActiveMap;
        // The controller is the per-stroke source of truth for the tool and
        // brush size; the picker state follows it.
        _tool = intent.Tool;
        _brushSize = Math.Clamp(intent.BrushSize, 1, 4);
        var mutated = false;

        switch (intent.Tool)
        {
            case MapViewportTool.Brush:
            case MapViewportTool.Eraser:
                if (intent.Phase == MapStrokePhase.Press)
                {
                    BeginStroke(map);
                    _toolAnchor = new MapCell(intent.X, intent.Y);
                    ApplyFootprint(map, intent.X, intent.Y);
                    mutated = true;
                }
                else if (intent.Phase == MapStrokePhase.Drag)
                {
                    var before = _strokeEdits?.Count ?? 0;
                    ApplyFootprint(map, intent.X, intent.Y);
                    mutated = _strokeEdits is null || _strokeEdits.Count != before;
                }
                else
                {
                    CommitStroke();
                }

                break;

            case MapViewportTool.RectangleFill:
                if (intent.Phase == MapStrokePhase.Press)
                {
                    BeginStroke(map);
                    _toolAnchor = new MapCell(intent.X, intent.Y);
                }
                else if (intent.Phase == MapStrokePhase.Release && _toolAnchor is { } rectAnchor)
                {
                    var (row, value) = RequireSelectedTile(map);
                    var stamp = (DataComponent)row.Clone();
                    BeginStroke(map);
                    foreach (var (x, y) in RectCells(rectAnchor, new MapCell(intent.X, intent.Y)))
                    {
                        WriteCell(map, x, y, value, stamp);
                    }

                    CommitStroke();
                    mutated = true;
                }

                break;

            case MapViewportTool.Line:
                if (intent.Phase == MapStrokePhase.Press)
                {
                    BeginStroke(map);
                    _toolAnchor = new MapCell(intent.X, intent.Y);
                }
                else if (intent.Phase == MapStrokePhase.Release && _toolAnchor is { } lineAnchor)
                {
                    var (row, value) = RequireSelectedTile(map);
                    var stamp = (DataComponent)row.Clone();
                    BeginStroke(map);
                    foreach (var (x, y) in LineCells(lineAnchor, new MapCell(intent.X, intent.Y)))
                    {
                        WriteCell(map, x, y, value, stamp);
                    }

                    CommitStroke();
                    mutated = true;
                }

                break;

            case MapViewportTool.Eyedropper:
                if (intent.Phase == MapStrokePhase.Press)
                {
                    return new ViewportToolResult(Eyedrop(map, intent.X, intent.Y), false);
                }

                break;
        }

        return new ViewportToolResult(Picker(map), mutated);
    }

    /// <summary>Sets the active viewport paint tool ("brush", "eraser", … — case-insensitive).</summary>
    public TilePickerDto SetTool(string tool)
    {
        if (!MapViewportTools.TryParse(tool, out var parsed))
        {
            throw new ArgumentException(
                $"Unknown tool '{tool}'. Supported: brush, eraser, rectangleFill, line, eyedropper.",
                nameof(tool));
        }

        _tool = parsed;
        CommitStroke();
        return Picker(_session.RequireActiveScene().ActiveMap);
    }

    /// <summary>Sets the brush footprint size (1–4).</summary>
    public TilePickerDto SetBrushSize(int size)
    {
        if (size < 1 || size > 4)
        {
            throw new ArgumentException("'size' must be between 1 and 4.", nameof(size));
        }

        _brushSize = size;
        return Picker(_session.RequireActiveScene().ActiveMap);
    }

    /// <summary>Undoes the most recent undoable entry (tilemap strokes included); no-op when the stack is empty.</summary>
    public MapUndoDto Undo()
    {
        var undone = UndoStack?.Undo() is not null;
        return new MapUndoDto(undone, Picker(_session.RequireActiveScene().ActiveMap));
    }

    /// <summary>Redoes the most recently undone entry; no-op when the stack is empty.</summary>
    public MapUndoDto Redo()
    {
        var undone = UndoStack?.Redo() is not null;
        return new MapUndoDto(undone, Picker(_session.RequireActiveScene().ActiveMap));
    }

    private (DataComponent Row, int Value) RequireSelectedTile(Map map)
    {
        if (_selectedTileIndex is null || string.IsNullOrWhiteSpace(_selectedRowId))
        {
            throw new InvalidOperationException(
                "No tile row is selected. Choose a row from the tile database first.");
        }

        var row = RequireRow(map, _selectedRowId!);
        return (row, map.GetCustomValueForTile(_selectedTileIndex.Value));
    }

    /// <summary>Paints (or erases with the eraser) the brush footprint centered on the cell.</summary>
    private void ApplyFootprint(Map map, int x, int y)
    {
        if (_tool == MapViewportTool.Eraser)
        {
            foreach (var cell in MapGridMath.BrushFootprint(x, y, _brushSize))
            {
                WriteCell(map, cell.X, cell.Y, 0, null);
            }

            return;
        }

        var (row, value) = RequireSelectedTile(map);
        foreach (var cell in MapGridMath.BrushFootprint(x, y, _brushSize))
        {
            WriteCell(map, cell.X, cell.Y, value, (DataComponent)row.Clone());
        }
    }

    private TilePickerDto Eyedrop(Map map, int x, int y)
    {
        RequireCell(map, x, y);
        var value = map.GetGridValue(x, y);
        if (value == 0)
        {
            // Empty cell: nothing to pick, selection unchanged.
            return Picker(map);
        }

        return SelectTile(ResolveTileIndex(map, value));
    }

    /// <summary>Inverse of <see cref="Map.GetCustomValueForTile"/>: sheet tile index for a stored cell value.</summary>
    private static int ResolveTileIndex(Map map, int value)
    {
        foreach (var (index, custom) in map.TileProperties)
        {
            if (custom == value)
            {
                return index;
            }
        }

        return value;
    }

    private void BeginStroke(Map map)
    {
        // A stroke that never saw its release (gate dropped, mouse left the
        // viewport) is committed before the next one opens — never dropped.
        CommitStroke();
        _strokeMap = map;
        _strokeEdits = new List<MapCellEdit>();
        _strokeEditIndex = new Dictionary<(int, int), int>();
    }

    private void CommitStroke()
    {
        if (_strokeMap is null || _strokeEdits is null)
            return;

        if (_strokeEdits.Count > 0 && UndoStack is { } stack)
        {
            // One coalesced entry per mouse stroke, pushed under the viewport
            // paint source (the same id the dirty marker uses).
            stack.Push("viewport.tilepaint", new MapTileEditUndoAction(_strokeMap, _strokeEdits));
        }

        _strokeMap = null;
        _strokeEdits = null;
        _strokeEditIndex = null;
    }

    /// <summary>
    /// Writes one cell (grid value + per-cell data) and journals the edit.
    /// Out-of-bounds cells are skipped (brush/rect/stamp clamping); unchanged
    /// cells are no-ops. First write in a stroke records the old state, later
    /// writes only refresh the new state so the stroke stays one undo entry.
    /// </summary>
    private void WriteCell(Map map, int x, int y, int value, DataComponent? data)
    {
        if (x < 0 || x >= map.Width || y < 0 || y >= map.Height)
            return;

        var oldValue = map.GetGridValue(x, y);
        var oldData = CellData(map, x, y);
        var dataSame = oldData is null
            ? data is null
            : data is not null && data.AssetID == oldData.AssetID;
        if (oldValue == value && dataSame)
            return;

        map.SetGridValue(x, y, value);
        MapTileEditUndoAction.SetCellData(map, x, y, data);

        if (_strokeEdits is null || _strokeEditIndex is null)
            return;

        var key = (x, y);
        if (_strokeEditIndex.TryGetValue(key, out var index))
        {
            _strokeEdits[index] = _strokeEdits[index] with { NewValue = value, NewData = data };
        }
        else
        {
            _strokeEditIndex[key] = _strokeEdits.Count;
            _strokeEdits.Add(new MapCellEdit(x, y, oldValue, value, oldData, data));
        }
    }

    /// <summary>
    /// Writes one cell's per-cell data without touching the grid value and
    /// journals the edit (same first-write-records / later-writes-refresh
    /// coalescing as <see cref="WriteCell"/>). Unchanged data is a no-op.
    /// </summary>
    private void WriteCellData(Map map, int x, int y, DataComponent? data)
    {
        if (x < 0 || x >= map.Width || y < 0 || y >= map.Height)
            return;

        var oldValue = map.GetGridValue(x, y);
        var oldData = CellData(map, x, y);
        if (DataEquals(oldData, data))
            return;

        MapTileEditUndoAction.SetCellData(map, x, y, data);

        if (_strokeEdits is null || _strokeEditIndex is null)
            return;

        var key = (x, y);
        if (_strokeEditIndex.TryGetValue(key, out var index))
        {
            _strokeEdits[index] = _strokeEdits[index] with { NewValue = oldValue, NewData = data };
        }
        else
        {
            _strokeEditIndex[key] = _strokeEdits.Count;
            _strokeEdits.Add(new MapCellEdit(x, y, oldValue, oldValue, oldData, data));
        }
    }

    /// <summary>
    /// Data equality for the per-cell editor: same row plus identical
    /// TileDataComponent state (tile type, hasCollider, tags) means no-op.
    /// </summary>
    private static bool DataEquals(DataComponent? a, DataComponent? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null || a.AssetID != b.AssetID)
            return false;
        if (a is not TileDataComponent left || b is not TileDataComponent right)
            return true; // Non-tile rows: identity (same AssetID) is the full state.

        return left.TileType == right.TileType
               && left.hasCollider == right.hasCollider
               && left.Tags.SequenceEqual(right.Tags, StringComparer.Ordinal)
               && string.Equals(left.TileEventTargetId, right.TileEventTargetId, StringComparison.Ordinal)
               && string.Equals(left.TileEvent?.TargetComponentTypeName ?? string.Empty,
                   right.TileEvent?.TargetComponentTypeName ?? string.Empty, StringComparison.Ordinal)
               && string.Equals(left.TileEvent?.MethodName ?? string.Empty,
                   right.TileEvent?.MethodName ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>React-safe description of one painted cell's data plus the tag palette.</summary>
    private MapCellDataDto CellDataDto(Map map, int x, int y)
    {
        var data = CellData(map, x, y);
        var value = map.GetGridValue(x, y);
        var tileData = data as TileDataComponent;
        var palette = map.TileDatabase?.Tags ?? new List<string>();
        return new MapCellDataDto(
            map.MapName,
            x,
            y,
            data is not null,
            value,
            ResolveTileIndex(map, value),
            data?.AssetID.ToString("D"),
            data?.DisplayName,
            tileData?.TileType.ToString() ?? string.Empty,
            tileData?.hasCollider ?? false,
            tileData?.Tags.ToArray() ?? Array.Empty<string>(),
            palette.ToArray(),
            tileData?.TileEventTargetId ?? string.Empty,
            tileData?.TileEvent?.TargetComponentTypeName ?? string.Empty,
            tileData?.TileEvent?.MethodName ?? string.Empty);
    }

    /// <summary>
    /// TileDataComponent defaults of the row bound to the current selection,
    /// for the tool's per-tile-type editor; null when the selection has no
    /// TileDataComponent row.
    /// </summary>
    private TileRowDataDto? SelectedRowData(Map map)
    {
        if (_selectedTileIndex is not { } tileIndex
            || !map.TileIndexDataDictionary.TryGetValue(tileIndex, out var bound)
            || bound is not TileDataComponent row)
        {
            return null;
        }

        return new TileRowDataDto(
            row.TileType.ToString(),
            row.hasCollider,
            row.Tags.ToArray());
    }

    /// <summary>Registers unknown tag names in the tile database's tag palette (data only).</summary>
    private static void RegisterTags(Database? database, IEnumerable<string>? tags)
    {
        if (database is null || tags is null)
            return;

        foreach (var tag in tags)
        {
            var name = tag?.Trim();
            if (string.IsNullOrEmpty(name))
                continue;

            if (!database.Tags.Any(existing => string.Equals(existing, name, StringComparison.Ordinal)))
            {
                database.Tags.Add(name);
            }
        }
    }

    private static DataComponent? CellData(Map map, int x, int y)
    {
        var grid = map.TileDataGrid;
        if (grid is null
            || x < 0 || x >= grid.GetLength(0)
            || y < 0 || y >= grid.GetLength(1))
        {
            return null;
        }

        return grid[x, y];
    }

    private static IEnumerable<(int X, int Y)> RectCells(MapCell a, MapCell b)
    {
        var rect = MapCellRect.FromCornerCells(a, b);
        for (var y = rect.Y; y < rect.Y + rect.Height; y++)
        {
            for (var x = rect.X; x < rect.X + rect.Width; x++)
            {
                yield return (x, y);
            }
        }
    }

    /// <summary>Bresenham line cells between the anchor and the release cell (inclusive).</summary>
    private static IEnumerable<(int X, int Y)> LineCells(MapCell a, MapCell b)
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
            yield return (x, y);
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

    /// <summary>Command-facing alias of <see cref="Select"/>: the active map is the edit target.</summary>
    public MapSelectionDto SetActive(string mapName) => Select(mapName);

    public MapTileValueDto SetValue(CellValueRequest request)
    {
        RequireEffectivePaintMode();
        var map = _session.RequireActiveScene().ActiveMap;
        RequireCell(map, request.X, request.Y);
        // The command path journals too: one direct cell write = one undo entry.
        BeginStroke(map);
        WriteCell(map, request.X, request.Y, request.Value, CellData(map, request.X, request.Y));
        CommitStroke();

        return new MapTileValueDto(map.MapName, request.X, request.Y, request.Value);
    }

    /// <summary>
    /// Phase 3c: reads one painted cell's full data (tile type, hasCollider,
    /// tags) plus the resolved tile database tag palette for autocomplete.
    /// </summary>
    public MapCellDataDto GetCellData(CellRequest request)
    {
        var map = _session.RequireActiveScene().ActiveMap;
        RequireCell(map, request.X, request.Y);
        return CellDataDto(map, request.X, request.Y);
    }

    /// <summary>
    /// Phase 3c: writes one painted cell's TileDataComponent fields (tile
    /// type, hasCollider, tags). Absent request fields keep the cell's current
    /// values; a present tags list replaces the whole set. The write goes
    /// through the per-cell journal (BeginStroke/CommitStroke), so the edit is
    /// one undo entry and undo restores the previous tags/hasCollider/type.
    /// Any new tag is registered in the tile database's tag palette.
    /// </summary>
    public MapCellDataDto SetCellData(CellDataRequest request)
    {
        RequireEffectivePaintMode();
        var map = _session.RequireActiveScene().ActiveMap;
        RequireCell(map, request.X, request.Y);
        var current = CellData(map, request.X, request.Y)
            ?? throw new InvalidOperationException(
                $"Cell ({request.X}, {request.Y}) is empty. Paint a tile there before editing its data.");
        if (current is not TileDataComponent tileData)
        {
            throw new InvalidOperationException(
                $"Cell ({request.X}, {request.Y}) does not hold TileDataComponent data.");
        }

        // Clone, then replace (never mutate) the tags list: per-cell clones are
        // shared with the undo journal, which relies on list instances staying
        // immutable to restore the pre-edit state.
        var next = (TileDataComponent)tileData.Clone();
        if (request.TileType is { } tileTypeName)
        {
            if (!Enum.TryParse<TileType>(tileTypeName, ignoreCase: true, out var parsedType))
            {
                throw new ArgumentException(
                    $"Unknown tile type '{tileTypeName}'. Supported: Water, Air, Grass, Stone.",
                    nameof(request.TileType));
            }

            next.TileType = parsedType;
        }

        if (request.HasCollider is { } hasCollider)
        {
            next.hasCollider = hasCollider;
        }

        if (request.Tags is { } tags)
        {
            next.Tags = tags
                .Select(tag => tag?.Trim() ?? string.Empty)
                .Where(tag => tag.Length > 0)
                .ToList();
        }

        // Phase 6b tile GameEvent: the target id is the serialized key (a Guid
        // string); when the scene currently contains that entity the live
        // GameEvent target reference is set too, so the inspector's GameEvent
        // widget and method choices keep working.
        if (request.TileEventTargetId is { } targetId)
        {
            next.TileEventTargetId = targetId.Trim();
            next.TileEvent = new GameEvent
            {
                TargetComponentTypeName = next.TileEvent?.TargetComponentTypeName ?? string.Empty,
                MethodName = next.TileEvent?.MethodName ?? string.Empty,
            };

            if (Guid.TryParse(next.TileEventTargetId, out var targetGuid)
                && targetGuid != Guid.Empty
                && _session.RequireActiveScene().Entities?.Find(targetGuid) is { } resolved)
            {
                next.TileEvent.TargetGameObject = resolved;
            }
        }

        if (request.TileEventComponentType is { } componentType)
        {
            next.TileEvent ??= new GameEvent();
            next.TileEvent.TargetComponentTypeName = componentType.Trim();
        }

        if (request.TileEventMethod is { } methodName)
        {
            next.TileEvent ??= new GameEvent();
            next.TileEvent.MethodName = methodName.Trim();
            next.TileEvent.ClearCache();
        }

        RegisterTags(map.TileDatabase, next.Tags);

        BeginStroke(map);
        WriteCellData(map, request.X, request.Y, next);
        CommitStroke();

        return CellDataDto(map, request.X, request.Y);
    }

    /// <summary>
    /// Phase 3c: edits the tile-database row bound to a spritesheet tile index
    /// (the per-tile-type defaults future paints stamp). The row is the live
    /// database entry shared with the map's binding, so the tile database sees
    /// the change too; painted cells are re-stamped from the row. Any new tag
    /// is registered in the database's tag palette.
    /// </summary>
    public TilePickerDto SetRowData(RowDataRequest request)
    {
        if (request.TileIndex < 0)
        {
            throw new ArgumentException(
                "'tileIndex' must be greater than or equal to zero.",
                nameof(request.TileIndex));
        }

        var map = _session.RequireActiveScene().ActiveMap;
        if (!map.TileIndexDataDictionary.TryGetValue(request.TileIndex, out var bound)
            || bound is not TileDataComponent row)
        {
            throw new InvalidOperationException(
                $"Tile index {request.TileIndex} has no TileDataComponent row bound. Bind a row first.");
        }

        if (request.TileType is { } tileTypeName)
        {
            if (!Enum.TryParse<TileType>(tileTypeName, ignoreCase: true, out var parsedType))
            {
                throw new ArgumentException(
                    $"Unknown tile type '{tileTypeName}'. Supported: Water, Air, Grass, Stone.",
                    nameof(request.TileType));
            }

            row.TileType = parsedType;
        }

        if (request.HasCollider is { } hasCollider)
        {
            row.hasCollider = hasCollider;
        }

        if (request.Tags is { } tags)
        {
            // Replace the list instance: painted cell clones may share the old
            // one, and the undo journal restores list instances as-is.
            row.Tags = tags
                .Select(tag => tag?.Trim() ?? string.Empty)
                .Where(tag => tag.Length > 0)
                .ToList();
        }

        RegisterTags(map.TileDatabase, row.Tags);
        // Painted cells of this tile type re-stamp from the updated row; any
        // per-cell overrides of the type reset to the row defaults.
        map.RebuildTileDataGrid();
        _selectedTileIndex = request.TileIndex;
        return Picker(map);
    }

    private void RequireEffectivePaintMode()
    {
        if (EffectivePaintMode)
            return;

        throw new CommandBlockedException(
            "Tile painting requires Tile Paint mode, an open Tilemap tool, and an editor simulation state.");
    }

    private TilePickerDto Picker(Map map)
    {
        var (textureWidth, textureHeight, textureDataUrl) = ReadPngImage(map);
        var rows = ResolveRows(map);

        return new TilePickerDto(
            map.MapName,
            map.TileSetPath,
            map.TileSize,
            _scale,
            (int)Math.Round(map.TileSize * _scale),
            map.Width,
            map.Height,
            map.Width * map.Height,
            textureWidth,
            textureHeight,
            textureDataUrl,
            map.TileDatabaseName,
            rows.Select(row => row.AssetID.ToString("D")).ToArray(),
            rows.Select(row => row.DisplayName).ToArray(),
            new Dictionary<int, int>(map.TileProperties),
            TypeBindings(map, rows),
            _selectedTileIndex,
            _selectedRowId,
            EffectivePaintMode,
            map.Origin.X,
            map.Origin.Y,
            map.GridType.ToString(),
            VisibleMaps(_session.RequireActiveScene(), map),
            GridValues(map),
            // The eraser flips the overlay's erase indication (hover X mark).
            EraseActive: _tool == MapViewportTool.Eraser,
            Tool: _tool.ToString(),
            BrushSize: _brushSize,
            TagPalette: map.TileDatabase?.Tags.ToArray() ?? Array.Empty<string>(),
            SelectedRowData: SelectedRowData(map));
    }

    /// <summary>
    /// Every scene map with name/origin/bounds/projection/visibility for the
    /// viewport grid overlay, in the layer order the renderer uses.
    /// </summary>
    private static IReadOnlyList<TileMapOverlayMapDto> VisibleMaps(GameScene scene, Map activeMap)
        => scene.SceneMaps
            .OrderBy(map => map.LayerOrder)
            .Select(map => new TileMapOverlayMapDto(
                map.MapName,
                map.Origin.X,
                map.Origin.Y,
                map.Width,
                map.Height,
                map.TileSize,
                map.GridType.ToString(),
                ReferenceEquals(map, activeMap),
                map.IsEnabled))
            .ToArray();

    /// <summary>
    /// Flattened row-major grid values (row = y) when the map fits the overlay
    /// cell cap; the array feeds the dual-grid ghost's neighbor resolution.
    /// </summary>
    private static int[]? GridValues(Map map)
    {
        if (map.Width <= 0 || map.Height <= 0 || (long)map.Width * map.Height > OverlayGridCellCap)
            return null;

        var values = new int[map.Width * map.Height];
        for (var y = 0; y < map.Height; y++)
        {
            for (var x = 0; x < map.Width; x++)
            {
                values[(y * map.Width) + x] = map.GetGridValue(x, y);
            }
        }

        return values;
    }

    private static DataComponent[] ResolveRows(Map map)
        => map.TileDatabase?.ComponentDatabase.Values
               .OrderBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase)
               .ThenBy(row => row.AssetID.ToString("D"), StringComparer.Ordinal)
               .ToArray()
           ?? Array.Empty<DataComponent>();

    private static Dictionary<int, string> TypeBindings(Map map, IReadOnlyList<DataComponent> rows)
    {
        var bindings = new Dictionary<int, string>();
        foreach (var (tileIndex, component) in map.TileIndexDataDictionary)
        {
            if (component is null)
            {
                continue;
            }

            var match = rows.FirstOrDefault(row => row.AssetID == component.AssetID)
                        ?? rows.FirstOrDefault(row => string.Equals(
                            row.DisplayName,
                            component.DisplayName,
                            StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                bindings[tileIndex] = match.AssetID.ToString("D");
            }
        }

        return bindings;
    }

    /// <summary>
    /// Reads the PNG once from the project content path and returns both IHDR
    /// dimensions and a CSP-safe data URL. The webview cannot resolve a
    /// content-relative filesystem path, so the picker renders this byte source
    /// directly; empty values mean the image is not available or is not a PNG.
    /// </summary>
    private static (int Width, int Height, string DataUrl) ReadPngImage(Map map)
    {
        if (string.IsNullOrWhiteSpace(map.TileSetPath))
            return (0, 0, string.Empty);

        try
        {
            var contentPath = map.ContextScene?.Context.ContentPath ?? string.Empty;
            var fullPath = Path.IsPathRooted(map.TileSetPath)
                ? map.TileSetPath
                : Path.GetFullPath(Path.Combine(contentPath, map.TileSetPath));
            if (!File.Exists(fullPath))
                return (0, 0, string.Empty);

            var bytes = File.ReadAllBytes(fullPath);
            if (bytes.Length < 24 ||
                bytes[0] != 0x89 || bytes[1] != (byte)'P' || bytes[2] != (byte)'N' || bytes[3] != (byte)'G' ||
                bytes[12] != (byte)'I' || bytes[13] != (byte)'H' || bytes[14] != (byte)'D' || bytes[15] != (byte)'R')
            {
                return (0, 0, string.Empty);
            }

            var width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            var height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            return (width, height, PngDataUrlPrefix + Convert.ToBase64String(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (0, 0, string.Empty);
        }
    }

    private static DataComponent RequireRow(Map map, string rowId)
    {
        var database = map.TileDatabase
                       ?? throw new InvalidOperationException(
                           $"Map '{map.MapName}' has no resolved tile database '{map.TileDatabaseName}'.");

        if (!Guid.TryParse(rowId, out var id))
        {
            throw new InvalidOperationException($"Invalid tile row id '{rowId}'.");
        }

        return database.GetComponent(id)
               ?? throw new InvalidOperationException($"Unknown tile row id '{rowId}'.");
    }

    private static void RequireCell(Map map, int x, int y)
    {
        if (x < 0 || x >= map.Width || y < 0 || y >= map.Height)
        {
            throw new InvalidOperationException(
                $"Cell ({x}, {y}) is outside map bounds {map.Width}x{map.Height}.");
        }
    }

    private static int FindIndex(GameScene scene, string mapName)
    {
        for (var index = 0; index < scene.SceneMaps.Count; index++)
        {
            if (string.Equals(
                    scene.SceneMaps[index].MapName,
                    mapName,
                    StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private static Map RequireMap(GameScene scene, string mapName)
    {
        var index = FindIndex(scene, mapName);
        if (index < 0)
        {
            throw new InvalidOperationException($"Unknown map '{mapName}'.");
        }

        return scene.SceneMaps[index];
    }

    private static string RequireUniqueName(GameScene scene, string candidate, Map? exclude = null)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            throw new ArgumentException("Map name cannot be blank.", nameof(candidate));
        }

        var name = candidate.Trim();
        var taken = scene.SceneMaps.Any(map =>
            !ReferenceEquals(map, exclude) &&
            string.Equals(map.MapName, name, StringComparison.OrdinalIgnoreCase));
        if (taken)
        {
            throw new InvalidOperationException($"A map named '{name}' already exists.");
        }

        return name;
    }

    private static string GenerateMapName(GameScene scene)
    {
        var suffix = scene.SceneMaps.Count + 1;
        while (true)
        {
            var candidate = $"Map {suffix}";
            if (FindIndex(scene, candidate) < 0)
            {
                return candidate;
            }

            suffix++;
        }
    }
}

internal sealed class TileSizeRequest
{
    public int TileSize { get; set; }
    public double Scale { get; set; } = 1;
}

internal sealed class TileIndexRequest
{
    public int TileIndex { get; set; }
}

internal sealed class TileIndexValueRequest
{
    public int TileIndex { get; set; }
    public int Value { get; set; }
}

internal sealed class PaintModeRequest
{
    public bool Enabled { get; set; }
}

internal sealed class CellRequest
{
    public int X { get; set; }
    public int Y { get; set; }
}

internal sealed class CellValueRequest
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Value { get; set; }
}

/// <summary>Phase 3c per-cell data write; absent optional fields keep the current values.</summary>
internal sealed class CellDataRequest
{
    public int X { get; set; }
    public int Y { get; set; }
    public string? TileType { get; set; }
    public bool? HasCollider { get; set; }
    public List<string>? Tags { get; set; }
    // Phase 6b tile GameEvent: serialized target key + the event's component
    // and method halves. Absent (null) fields keep the current values.
    public string? TileEventTargetId { get; set; }
    public string? TileEventComponentType { get; set; }
    public string? TileEventMethod { get; set; }
}

/// <summary>Phase 3c per-tile-type row data write (the tile-database row bound to a tile index).</summary>
internal sealed class RowDataRequest
{
    public int TileIndex { get; set; }
    public string? TileType { get; set; }
    public bool? HasCollider { get; set; }
    public List<string>? Tags { get; set; }
}

internal sealed class MapCreateRequest
{
    public string? MapName { get; set; }
    public int Width { get; set; } = 25;
    public int Height { get; set; } = 19;
}

internal sealed class MapDuplicateRequest
{
    public string MapName { get; set; } = string.Empty;
    public string? NewName { get; set; }
}

internal sealed class MapRenameRequest
{
    public string MapName { get; set; } = string.Empty;
    public string NewName { get; set; } = string.Empty;
}

internal sealed class MapResizeRequest
{
    public string MapName { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
}

internal sealed class MapReorderRequest
{
    public string MapName { get; set; } = string.Empty;
    public int Order { get; set; }
}

internal sealed class MapSetEnabledRequest
{
    public string MapName { get; set; } = string.Empty;
    public bool Enabled { get; set; }
}

internal sealed class MapGridTypeRequest
{
    public string MapName { get; set; } = string.Empty;
    public string GridType { get; set; } = "Square";
}

/// <summary>Phase 6b map-level collision gate toggle.</summary>
internal sealed class MapSetCollisionEnabledRequest
{
    public string MapName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

/// <summary>One viewport tool intent raised by the native viewport (Phase 3b).</summary>
internal sealed record ViewportToolIntent(
    MapViewportTool Tool,
    int BrushSize,
    MapStrokePhase Phase,
    int X,
    int Y);

/// <summary>Result of one viewport tool intent: refreshed picker + whether the grid mutated.</summary>
internal sealed record ViewportToolResult(TilePickerDto Picker, bool Mutated);
