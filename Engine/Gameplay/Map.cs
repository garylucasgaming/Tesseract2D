using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.Gameplay;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using YamlDotNet.Serialization;

namespace Engine.Core.GamePlay
{
    public class Map
    {
        private int[,] _grid;
        private int _tileSize = 32;
        private string _tileSetPath = string.Empty;
        private string _MapName = "Untitled Map";
        private int _LayerOrder = 0;
        private bool _isEnabled = true;
        private Database _tileDatabase;
        private string _tileDatabaseName = string.Empty;
        private string _tileRulesetPath = string.Empty;
        private string _sprSheetPath = string.Empty;
        private int _sprCellWidth;
        private int _sprCellHeight;
        private int _sprSpacing;
        private int _sprMargin;
        private GameScene _contextScene;
        private Vector2 _origin = Vector2.Zero;
        private Vector2 _scrollFactor = new Vector2(1f, 1f);
        private bool _isRaycastGeometry = false;
        private float _floorHeight = 0f;
        private bool _hasCeiling = false;
        private float _ceilingHeight = DefaultCeilingHeight;
        private MapGridType _gridType = MapGridType.Square;
        private ITileMapSource? _tileSource;
        private int _sliceZ;
        private Color _tint = Color.White;
        private float _opacity = 1f;


        [YamlIgnore]
        private DataComponent[,] _tileDataGrid;

        [YamlIgnore]
        private List<int> _gridFlattened = new List<int>();

        private Dictionary<int, int> _tileProperties = new Dictionary<int, int>();

        // Render-system stamp: bumped on every TileProperties mutation (setter
        // or mutator) so TileMapRenderSystem.MapSignature catches in-place
        // changes that bypass the Map APIs. Not serialized — a reloaded map
        // re-bakes from scratch anyway.
        private int _tilePropertiesVersion;

        private Dictionary<int, DataComponent> _tileIndexDataDictionary = new Dictionary<int, DataComponent>();


        public GameScene ContextScene
        {
            get => _contextScene;
            set
            {
                _contextScene = value;
                ResolveDatabase(_contextScene);
            }
        }
        public string MapName
        {
            get => _MapName;
            set => _MapName = value;
        }
        public int LayerOrder
        {
            get => _LayerOrder;
            set => _LayerOrder = value;
        }

        [Browsable(false)]
        [DatabaseIgnore]
        public int[,] Grid
        {
            get => _grid;
            set
            {
                var changed = !ReferenceEquals(_grid, value);
                _grid = value;
                MarkAllChunksDirty();
                if(changed)
                    Version++;
            }
        }
        [Browsable(false)]
        [DatabaseIgnore]
        public DataComponent[,] TileDataGrid
        {
            get => _tileDataGrid;
            set
            {
                var changed = !ReferenceEquals(_tileDataGrid, value);
                _tileDataGrid = value;
                // Phase 6b: wholesale data-grid replacement invalidates the
                // solid mask the collider system derives from it.
                MarkAllCellDataDirty();
                if(changed)
                    Version++;
            }
        }

        /// <summary>
        /// Runtime-only procedural tile source (e.g. a multi-z generator).
        /// Null for normal serialized maps. Not serialized; use
        /// <see cref="SetTileSource"/> to change it with full invalidation.
        /// </summary>
        [Browsable(false)]
        [DatabaseIgnore]
        [YamlIgnore]
        public ITileMapSource? TileSource => _tileSource;

        /// <summary>Active z slice requested from <see cref="TileSource"/>. Runtime-only.</summary>
        [Browsable(false)]
        [DatabaseIgnore]
        [YamlIgnore]
        public int SliceZ => _sliceZ;

        public void SetTileSource(ITileMapSource? source, int sliceZ = 0)
        {
            if (ReferenceEquals(_tileSource, source) && _sliceZ == sliceZ)
                return;

            _tileSource = source;
            _sliceZ = sliceZ;
            MarkAllChunksDirty();
            MarkAllCellDataDirty();
            Version++;
        }

        public void SetSliceZ(int sliceZ)
        {
            if (_sliceZ == sliceZ)
                return;

            _sliceZ = sliceZ;
            MarkAllChunksDirty();
            MarkAllCellDataDirty();
            Version++;
        }

        public void InvalidateTileSource()
        {
            MarkAllChunksDirty();
            MarkAllCellDataDirty();
            Version++;
        }

        public int Width
        {
            get => _grid.GetLength(0);
            set => Resize(value, Height);
        }
        public int Height
        {
            get => _grid.GetLength(1);
            set => Resize(Width, value);
        }

        public int TileSize
        {
            get => _tileSize;
            set
            {
                var changed = _tileSize != value;
                _tileSize = value;
                MarkAllChunksDirty();
                if(changed)
                    Version++;
            }
        }
        public string TileSetPath
        {
            get => _tileSetPath ?? string.Empty;
            set
            {
                var normalized = value ?? string.Empty;
                var changed = !string.Equals(_tileSetPath, normalized, StringComparison.Ordinal);
                _tileSetPath = normalized;
                MarkAllChunksDirty();
                if(changed)
                    Version++;
            }
        }
        public string TileDatabaseName
        {
            get => _tileDatabaseName ?? string.Empty;
            set
            {
                _tileDatabaseName = value ?? string.Empty;
                ResolveDatabase(_contextScene);
            }
        }

        /// <summary>
        /// Optional path to this map's smart-tiling ruleset asset (a standalone
        /// .tilerules.yaml file, loaded via TileRulesetSerializer). Empty = no
        /// ruleset — cells resolve through the plain TileProperties mapping.
        /// Families inside the ruleset are keyed by TileProperties custom values.
        /// </summary>
        public string TileRulesetPath
        {
            get => _tileRulesetPath ?? string.Empty;
            set
            {
                _tileRulesetPath = value ?? string.Empty;
                MarkAllChunksDirty();
            }
        }

        /// <summary>
        /// Optional spritesheet binding for the tileset: a project-relative
        /// .sprsheet asset whose computed cell grid (cellWidth/height/spacing/
        /// margin, serialized alongside) drives tile source rects instead of
        /// blind uniform <see cref="TileSize"/> slicing. Empty = legacy uniform
        /// slicing. The rendered texture itself still comes from
        /// <see cref="TileSetPath"/>; the metrics only change how it is cut.
        /// </summary>
        public string SprSheetPath
        {
            get => _sprSheetPath ?? string.Empty;
            set
            {
                var normalized = value ?? string.Empty;
                var changed = !string.Equals(_sprSheetPath, normalized, StringComparison.Ordinal);
                _sprSheetPath = normalized;
                MarkAllChunksDirty();
                if(changed)
                    Version++;
            }
        }

        /// <summary>Spritesheet cell width (pixels); 0 = no spritesheet binding.</summary>
        public int SprCellWidth
        {
            get => _sprCellWidth;
            set
            {
                var changed = _sprCellWidth != value;
                _sprCellWidth = value;
                MarkAllChunksDirty();
                if(changed)
                    Version++;
            }
        }

        /// <summary>Spritesheet cell height (pixels); 0 = no spritesheet binding.</summary>
        public int SprCellHeight
        {
            get => _sprCellHeight;
            set
            {
                var changed = _sprCellHeight != value;
                _sprCellHeight = value;
                MarkAllChunksDirty();
                if(changed)
                    Version++;
            }
        }

        /// <summary>Spritesheet spacing (pixels between cells); 0 = none.</summary>
        public int SprSpacing
        {
            get => _sprSpacing;
            set
            {
                var changed = _sprSpacing != value;
                _sprSpacing = value;
                MarkAllChunksDirty();
                if(changed)
                    Version++;
            }
        }

        /// <summary>Spritesheet margin (border pixels around the grid); 0 = none.</summary>
        public int SprMargin
        {
            get => _sprMargin;
            set
            {
                var changed = _sprMargin != value;
                _sprMargin = value;
                MarkAllChunksDirty();
                if(changed)
                    Version++;
            }
        }

        /// <summary>Composed spritesheet cell metrics; <see cref="TileSheetMetrics.None"/> when unbound.</summary>
        [Browsable(false)]
        [DatabaseIgnore]
        public TileSheetMetrics SprSheetMetrics => new(_sprCellWidth, _sprCellHeight, _sprSpacing, _sprMargin);

        [Browsable(false)]
        [DatabaseIgnore]
        public Dictionary<int, int> TileProperties
        {
            get => _tileProperties;
            set
            {
                _tileProperties = value;
                OnTilePropertiesChanged();
            }
        }

        /// <summary>
        /// Render-chunk invalidation stamp for TileProperties; part of
        /// TileMapRenderSystem.MapSignature. Read-only — mutations go through
        /// <see cref="SetTileProperty"/>/<see cref="RemoveTileProperty"/> or the
        /// property setter so chunks are marked dirty immediately.
        /// </summary>
        [Browsable(false)]
        [DatabaseIgnore]
        public int TilePropertiesVersion => _tilePropertiesVersion;

        /// <summary>
        /// Sets one TileProperties mapping (sheet tile index → custom int) with
        /// render-chunk invalidation. The dictionary indexer mutates in place
        /// and never reaches the property setter, so mapping changes made that
        /// way would not re-bake the affected chunks.
        /// </summary>
        public void SetTileProperty(int key, int value)
        {
            _tileProperties[key] = value;
            OnTilePropertiesChanged();
        }

        /// <summary>Removes one TileProperties mapping with render-chunk invalidation.</summary>
        public bool RemoveTileProperty(int key)
        {
            var removed = _tileProperties.Remove(key);
            if (removed)
                OnTilePropertiesChanged();

            return removed;
        }

        private void OnTilePropertiesChanged()
        {
            // No Version bump: TileProperties changes are render-local, not
            // scene-content changes (mirrors the historical setter behavior).
            MarkAllChunksDirty();
            _tilePropertiesVersion++;
        }
        public bool IsEnabled
        {
            get => _isEnabled;
            set => _isEnabled = value;
        }

        /// <summary>
        /// Per-map color tint applied at draw time (not baked into chunk
        /// targets and not bumping render invalidation). Serialized by
        /// TileMapSerializer. Default white.
        /// </summary>
        public Color Tint
        {
            get => _tint;
            set => _tint = value;
        }

        /// <summary>
        /// Per-map opacity clamped to 0..1, applied at draw time together with
        /// <see cref="Tint"/> (not baked, no render invalidation). Serialized by
        /// TileMapSerializer. Default 1.
        /// </summary>
        public float Opacity
        {
            get => _opacity;
            set => _opacity = Math.Clamp(value, 0f, 1f);
        }

        /// <summary>Effective draw color: <see cref="Tint"/> scaled by <see cref="Opacity"/>.</summary>
        [Browsable(false)]
        [DatabaseIgnore]
        [YamlIgnore]
        public Color RenderColor => Tint * Opacity;

        private bool _collisionEnabled = true;

        /// <summary>
        /// Phase 6b map-level collision gate: when true (the default),
        /// TileMapColliderSystem generates static fixtures for cells whose tile
        /// data has <see cref="TileDataComponent.hasCollider"/> set. Defaulting
        /// ON finally gives the already-authored hasCollider data its meaning
        /// with zero re-authoring; maps that never used it have no solid cells
        /// and are unaffected, and decoration/background maps opt out per map
        /// through this switch. Legacy map YAML without the field loads as
        /// enabled.
        /// </summary>
        public bool CollisionEnabled
        {
            get => _collisionEnabled;
            set
            {
                if(_collisionEnabled == value)
                    return;
                _collisionEnabled = value;
                MarkAllCellDataDirty();
            }
        }


        /// <summary>
        /// World-space position of this map's cell (0,0). Tilemap draws and
        /// viewport picking are offset by this value; maps without an authored
        /// offset keep rendering at the world origin.
        /// </summary>
        public Vector2 Origin
        {
            get => _origin;
            set
            {
                _origin = value;
                MarkAllChunksDirty();
            }
        }

        /// <summary>
        /// Default ceiling height in world px (one standard 32 px tile). Used
        /// when a map has no authored <see cref="CeilingHeight"/> and when
        /// legacy map YAML omits the field.
        /// </summary>
        public const float DefaultCeilingHeight = 32f;

        /// <summary>
        /// Marks this map as one raycast sector consumed by the raycast render
        /// path. Plain serialized data only; false by default so flat 2D scenes
        /// are unaffected.
        /// </summary>
        public bool IsRaycastGeometry
        {
            get => _isRaycastGeometry;
            set => _isRaycastGeometry = value;
        }

        /// <summary>
        /// Sector floor elevation in world pixels (the sector's z). Default 0.
        /// </summary>
        public float FloorHeight
        {
            get => _floorHeight;
            set => _floorHeight = value;
        }

        /// <summary>
        /// Whether this sector has a ceiling. False encodes open sky; the
        /// renderer ignores <see cref="CeilingHeight"/> while this is false.
        /// </summary>
        public bool HasCeiling
        {
            get => _hasCeiling;
            set => _hasCeiling = value;
        }

        /// <summary>
        /// Sector ceiling elevation in world pixels, used when
        /// <see cref="HasCeiling"/> is true. Defaults to
        /// <see cref="DefaultCeilingHeight"/> (32 px, one standard tile).
        /// </summary>
        public float CeilingHeight
        {
            get => _ceilingHeight;
            set => _ceilingHeight = value;
        }

        /// <summary>
        /// Parallax scroll factor relative to the camera: (1,1) scrolls with the
        /// world (default, backwards compatible), (0,0) is camera-locked, and
        /// intermediate values scroll slower/faster than the world.
        /// </summary>
        public Vector2 ScrollFactor
        {
            get => _scrollFactor;
            set => _scrollFactor = value;
        }

        /// <summary>
        /// Projection/picking model of this grid. Changing the type keeps the
        /// W×H grid data but shifts rendered visuals and viewport picking.
        /// Square is the legacy default; old YAML without this field loads as
        /// Square unchanged.
        /// </summary>
        public MapGridType GridType
        {
            get => _gridType;
            set
            {
                _gridType = value;
                MarkAllChunksDirty();
            }
        }

        [Browsable (false)]
        [DatabaseIgnore]
        public Database? TileDatabase
        {
            get => _tileDatabase;
            set => _tileDatabase = value;
        }

        // ------------------------------------------------------------------
        // Phase 6a chunked render caching: dirty tracking consumed by
        // TileMapRenderSystem. Marks are queued as RAW logical-cell rects
        // (projection-agnostic — the render system expands per grid type:
        // square/iso by one cell for smart-tiling neighbourhoods, dual by one
        // display tile for corner resolution) or as a full-map flag. Edits can
        // arrive on a different thread than the render loop, so the queue is
        // guarded; the cap bounds a large paint stroke at one full-map flag.
        // ------------------------------------------------------------------
        private const int MaxQueuedDirtyRects = 256;
        private readonly object _renderDirtyGate = new();
        [YamlIgnore] private bool _renderAllDirty;
        [YamlIgnore] private readonly Queue<MapCellRect> _renderDirtyCellRects = new();

        /// <summary>Queues a full rebuild of the map's baked render chunks (any render-affecting change outside one cell).</summary>
        public void MarkAllChunksDirty()
        {
            lock (_renderDirtyGate)
            {
                _renderAllDirty = true;
                _renderDirtyCellRects.Clear();
            }
        }

        /// <summary>Queues one logical cell as render-dirty (its chunk and any neighbour-resolving chunks re-bake).</summary>
        public void MarkCellsDirty(int x, int y)
            => MarkCellsDirty(new MapCellRect(x, y, 1, 1));

        /// <summary>Queues a logical-cell rect as render-dirty; clamped to the grid, empty outside clamps are dropped.</summary>
        public void MarkCellsDirty(MapCellRect rect)
        {
            lock (_renderDirtyGate)
            {
                if (_renderAllDirty)
                    return;

                var x0 = Math.Max(0, rect.X);
                var y0 = Math.Max(0, rect.Y);
                var x1 = Math.Min(Width, rect.X + rect.Width);
                var y1 = Math.Min(Height, rect.Y + rect.Height);
                if (x0 >= x1 || y0 >= y1)
                    return;

                if (_renderDirtyCellRects.Count >= MaxQueuedDirtyRects)
                {
                    // A very large edit stroke: one full-map flag is cheaper
                    // than unbounded bookkeeping.
                    _renderAllDirty = true;
                    _renderDirtyCellRects.Clear();
                    return;
                }

                _renderDirtyCellRects.Enqueue(new MapCellRect(x0, y0, x1 - x0, y1 - y0));
            }
        }

        /// <summary>
        /// Consumes queued dirty state (render system only). Returns false when
        /// nothing changed since the last drain; otherwise fills
        /// <paramref name="buffer"/> with the queued cell rects and
        /// <paramref name="allDirty"/> says whether the whole map must re-bake.
        /// </summary>
        public bool DrainRenderDirty(List<MapCellRect> buffer, out bool allDirty)
        {
            lock (_renderDirtyGate)
            {
                allDirty = _renderAllDirty;
                if (buffer != null)
                {
                    buffer.Clear();
                    while (_renderDirtyCellRects.Count > 0)
                        buffer.Add(_renderDirtyCellRects.Dequeue());
                }

                _renderAllDirty = false;
                return allDirty || (buffer?.Count ?? 0) > 0;
            }
        }

        // ------------------------------------------------------------------
        // Phase 6b collision data-dirty tracking: a parallel queue to the
        // render-dirty queue above with the same cell-rect shape but a
        // different consumer and semantic (per-cell DATA changes that change
        // the solid mask — hasCollider writes, tile data re-stamps, grid/data
        // replacement — rather than visual changes). Deliberately NOT reused
        // from _renderDirtyCellRects: the render system drains that queue every
        // frame in both edit and play mode and would consume collision marks
        // before the collider system ever sees them.
        // ------------------------------------------------------------------
        private const int MaxQueuedDataDirtyRects = 256;
        private readonly object _dataDirtyGate = new();
        [YamlIgnore] private bool _dataAllDirty;
        [YamlIgnore] private readonly Queue<MapCellRect> _dataDirtyCellRects = new();

        /// <summary>Queues a full collider rebuild for this map (any data change outside one cell).</summary>
        public void MarkAllCellDataDirty()
        {
            lock(_dataDirtyGate)
            {
                _dataAllDirty = true;
                _dataDirtyCellRects.Clear();
            }
        }

        /// <summary>Queues one logical cell as data-dirty (its collider fixtures are re-derived).</summary>
        public void MarkCellDataDirty(int x, int y)
            => MarkCellDataDirty(new MapCellRect(x, y, 1, 1));

        /// <summary>Queues a logical-cell rect as data-dirty; clamped to the grid, empty outside clamps are dropped.</summary>
        public void MarkCellDataDirty(MapCellRect rect)
        {
            lock(_dataDirtyGate)
            {
                if(_dataAllDirty)
                    return;

                var x0 = Math.Max(0, rect.X);
                var y0 = Math.Max(0, rect.Y);
                var x1 = Math.Min(Width, rect.X + rect.Width);
                var y1 = Math.Min(Height, rect.Y + rect.Height);
                if(x0 >= x1 || y0 >= y1)
                    return;

                if(_dataDirtyCellRects.Count >= MaxQueuedDataDirtyRects)
                {
                    // Same large-stroke rule as the render queue: one full-map
                    // flag is cheaper than unbounded bookkeeping.
                    _dataAllDirty = true;
                    _dataDirtyCellRects.Clear();
                    return;
                }

                _dataDirtyCellRects.Enqueue(new MapCellRect(x0, y0, x1 - x0, y1 - y0));
            }
        }

        /// <summary>
        /// Consumes queued data-dirty state (collider system only). Returns
        /// false when nothing changed since the last drain; otherwise fills
        /// <paramref name="buffer"/> with the queued cell rects and
        /// <paramref name="allDirty"/> says whether the whole map's colliders
        /// must be rebuilt.
        /// </summary>
        public bool DrainCellDataDirty(List<MapCellRect> buffer, out bool allDirty)
        {
            lock(_dataDirtyGate)
            {
                allDirty = _dataAllDirty;
                if(buffer != null)
                {
                    buffer.Clear();
                    while(_dataDirtyCellRects.Count > 0)
                        buffer.Add(_dataDirtyCellRects.Dequeue());
                }

                _dataAllDirty = false;
                return allDirty || (buffer?.Count ?? 0) > 0;
            }
        }


        [Browsable(false)]
        [DatabaseIgnore]
        public List<int> GridFlattened
        {
            get
            {
                _gridFlattened.Clear();
                int w = Width;
                int h = Height;

                if(_grid == null || _grid.GetLength(0) != w || _grid.GetLength(1) != h)
                {
                    _grid = new int[w, h];
                }

                // Flatten in Row-Major order (Row by Row)
                for(int y = 0; y < h; y++)
                {
                    for(int x = 0; x < w; x++)
                    {
                        _gridFlattened.Add(_grid[x, y]);
                    }
                }
                return _gridFlattened;
            }
            set
            {
                _gridFlattened = value ?? new List<int>();

                int w = Width;
                int h = Height;

                if(w > 0 && h > 0)
                {
                    _grid = new int[w, h];
                    int index = 0;

                    for(int y = 0; y < h; y++)
                    {
                        for(int x = 0; x < w; x++)
                        {
                            if(index < _gridFlattened.Count)
                            {
                                _grid[x, y] = _gridFlattened[index++];
                            }
                            else
                            {
                                _grid[x, y] = 0; // Default fill if array ends early
                            }
                        }
                    }
                }

                // Deserialization/load replaced the whole grid content.
                MarkAllChunksDirty();
                // Phase 6b: grid content replacement invalidates the whole
                // solid mask (data re-stamps happen in RebuildTileDataGrid).
                MarkAllCellDataDirty();
                Version++;
            }
        }

        [Browsable(false)]
        [DatabaseIgnore]
        public Dictionary<int, DataComponent> TileIndexDataDictionary
        {
            get => _tileIndexDataDictionary;
            set
            {
                _tileIndexDataDictionary = value ?? new Dictionary<int, DataComponent>();
                RebuildTileDataGrid();
            }
        }

        /// <summary>
        /// Monotonic mutation counter, bumped on every ACTUAL grid/data mutation:
        /// the <see cref="Grid"/> and <see cref="TileDataGrid"/> setters,
        /// <see cref="TileSize"/>/<see cref="TileSetPath"/> changes, the YAML
        /// grid-load path (<see cref="GridFlattened"/>), <see cref="Resize"/>,
        /// <see cref="SetGridValue"/> (same-value writes are a no-op) and
        /// <see cref="SetTileData"/>/<see cref="RebuildTileDataGrid"/> via their
        /// per-cell data writes. Consumers holding cheap cached snapshots of the
        /// map (e.g. pathfinding's <c>NavigationGrid</c> walkability snapshot)
        /// compare this to detect staleness and rebuild only on change. Never
        /// serialized — it only has meaning within a live session.
        /// </summary>
        [Browsable(false)]
        [DatabaseIgnore]
        [YamlIgnore]
        public int Version { get; private set; }

        public Map(int width, int height)
        {
            _tileSize = GameWorldManager.TileSize;
            _grid = new int[width, height];
            _tileDataGrid = new DataComponent[width, height];
        }

        public void Resize(int newWidth, int newHeight)
        {
            var newGrid = new int[newWidth, newHeight];
            var newDataGrid = new DataComponent[newWidth, newHeight];
            int minWidth = Math.Min(_grid.GetLength(0), newWidth);
            int minHeight = Math.Min(_grid.GetLength(1), newHeight);

            for(int x = 0; x < minWidth; x++)
            {
                for(int y = 0; y < minHeight; y++)
                {
                    newGrid[x, y] = _grid[x, y];
                    newDataGrid[x, y] = _tileDataGrid[x, y];
                }
            }
            _grid = newGrid;
            _tileDataGrid = newDataGrid;
            MarkAllChunksDirty();
            // Phase 6b: the resized data grid invalidates the whole solid mask.
            MarkAllCellDataDirty();
            Version++;
        }

        public int GetGridValue(int x, int y)
        {
            if(x >= 0 && x < Width && y >= 0 && y < Height)
                return _tileSource != null ? _tileSource.GetGridValue(x, y, _sliceZ) : _grid[x, y];
            return 0;
        }

        public void SetGridValue(int x, int y, int value)
        {
            if(x >= 0 && x < Width && y >= 0 && y < Height)
            {
                // Same-value writes are a no-op for snapshot consumers: the
                // version only moves on real content change.
                var changed = _grid[x, y] != value;
                _grid[x, y] = value;
                // Phase 6a: the edited cell's chunk (plus neighbour-resolving
                // chunks) re-bakes; projection-specific expansion happens in
                // TileMapRenderSystem.ConsumeDirtyChunks.
                MarkCellsDirty(x, y);
                if(changed)
                    Version++;
            }
        }

        /// <summary>
        /// Queries the grid value at (x, y) and looks up the corresponding tile index key in TileProperties.
        /// </summary>
        public int GetTileAt(int x, int y)
        {
            int gridVal = GetGridValue(x, y);
            foreach(var kvp in _tileProperties)
            {
                if(kvp.Value == gridVal)
                {
                    return kvp.Key;
                }
            }
            return gridVal;
        }

        public Guid GetTileDataId(int x, int y)
        {
            if(x >= 0 && x < Width && y >= 0 && y < Height)
            {
                if (_tileSource != null)
                {
                    var sourceTile = _tileSource.GetTileData(x, y, _sliceZ);
                    return sourceTile?.AssetID ?? Guid.Empty;
                }

                if(_tileDataGrid[x, y] != null)
                {
                    return _tileDataGrid[x, y].AssetID;
                }
            }
            return Guid.Empty;
        }

        public void SetTileData(int x, int y, DataComponent data)
        {
            if(TileDatabase == null)
                return;
            if(x < 0 || x >= Width || y < 0 || y >= Height)
                return;
            // Writing the identical instance back is a no-op for snapshot
            // consumers; only a real slot change moves the version.
            var changed = !ReferenceEquals(_tileDataGrid[x, y], data);
            TileDataGrid[x, y] = data;
            // Phase 6b: the collider solid mask reads per-cell data, so any
            // direct data write (runtime or rebuild) marks the cell data-dirty.
            MarkCellDataDirty(x, y);
            if(changed)
                Version++;
        }

     

        public DataComponent? GetTileData(int x, int y )
        {
            if (_tileSource != null)
            {
                if (x >= 0 && x < Width && y >= 0 && y < Height)
                    return _tileSource.GetTileData(x, y, _sliceZ);
                return null;
            }

            Guid dataId = GetTileDataId(x, y);
            if(dataId == Guid.Empty || TileDatabase == null)
                return null;

            return TileDatabase.GetComponent(dataId);
        }

        // ------------------------------------------------------------------
        // Batch deferral: callers that mutate tile bindings in bursts (the
        // editor's command.batch) open a deferral scope so repeated
        // RebuildTileDataGrid calls coalesce into one flush when the scope
        // closes. Outside a deferral scope behavior is unchanged: every call
        // rebuilds immediately. Purely in-memory; never serialized.
        // ------------------------------------------------------------------

        private int _tileDataGridDeferDepth;
        private bool _tileDataGridRebuildPending;

        /// <summary>
        /// Defers <see cref="RebuildTileDataGrid"/> until the returned scope is
        /// disposed: while the scope is open, each rebuild request only marks
        /// the grid dirty, and disposing the last nested scope flushes exactly
        /// one rebuild when anything is pending. Dispose the scope (in a
        /// finally) or readers inside it may observe a stale grid — data reads
        /// can call <see cref="FlushPendingTileDataGridRebuild"/> to force the
        /// coalesced rebuild without closing the scope.
        /// </summary>
        public IDisposable BeginTileDataGridRebuildDeferral()
        {
            _tileDataGridDeferDepth++;
            return new TileDataGridRebuildDeferral(this);
        }

        /// <summary>
        /// Forces one rebuild now when a deferral scope has pending work,
        /// without closing the scope. No-op when nothing is pending.
        /// </summary>
        public void FlushPendingTileDataGridRebuild()
        {
            if(!_tileDataGridRebuildPending)
                return;

            _tileDataGridRebuildPending = false;
            RebuildTileDataGridCore();
        }

        private void EndTileDataGridRebuildDeferral()
        {
            if(--_tileDataGridDeferDepth > 0)
                return;

            if(!_tileDataGridRebuildPending)
                return;

            _tileDataGridRebuildPending = false;
            RebuildTileDataGridCore();
        }

        private sealed class TileDataGridRebuildDeferral : IDisposable
        {
            private Map? _map;

            public TileDataGridRebuildDeferral(Map map)
            {
                _map = map;
            }

            public void Dispose()
            {
                var map = _map;
                _map = null;
                map?.EndTileDataGridRebuildDeferral();
            }
        }

        public void RebuildTileDataGrid()
        {
            // Inside a deferral scope only mark dirty; the scope flush applies
            // the coalesced rebuild exactly once when it closes.
            if(_tileDataGridDeferDepth > 0)
            {
                _tileDataGridRebuildPending = true;
                return;
            }

            RebuildTileDataGridCore();
        }

        private void RebuildTileDataGridCore()
        {
            

            int width = Width;
            int height = Height;

            // Ensure TileDataGrid matches the int grid dimensions
            if(TileDataGrid == null || TileDataGrid.GetLength(0) != width || TileDataGrid.GetLength(1) != height)
            {
                TileDataGrid = new DataComponent[width, height];
            }

            for(int x = 0; x < width; x++)
            {
                for(int y = 0; y < height; y++)
                {
                    // 1. Get custom int value from map.Grid
                    int customInt = GetGridValue(x, y);

                    // 2. Resolve custom int to Tile Index via TileProperties
                    int tileIndex = customInt;
                    if(TileProperties != null)
                    {
                        foreach(var kvp in TileProperties)
                        {
                            if(kvp.Value == customInt)
                            {
                                tileIndex = kvp.Key;
                                break;
                            }
                        }
                    }

                    // 3. Query TileIndexDataDictionary for assigned DataComponent
                    if(TileIndexDataDictionary != null && TileIndexDataDictionary.TryGetValue(tileIndex, out var templateComponent))
                    {
                        // Instantiate a fresh per-tile copy so each tile can be modified independently at runtime
                        SetTileData(x, y, (DataComponent) templateComponent.Clone());
                    }
                    else
                    {
                       SetTileData(x, y, null);
                    }
                }
            }
        }

        public void ResolveDatabase(GameScene scene = null)
        {
            var activeScene = scene ?? ContextScene;

            if(activeScene?.Database?.Databases == null || string.IsNullOrEmpty(TileDatabaseName))
            {
                TileDatabase = null;
                return;
            }

            // Extract clean name if TileDatabaseName is a relative path like "Databases/ItemDb.database"
            string cleanName = Path.GetFileNameWithoutExtension(TileDatabaseName).Trim();

            TileDatabase = activeScene.Database.Databases.FirstOrDefault(db =>
                db.Name.Trim().Equals(cleanName, StringComparison.OrdinalIgnoreCase));
            RebuildTileDataGrid();
        }

    

        public int GetCustomValueForTile(int tileIndex)
        {
            if(_tileProperties.ContainsKey(tileIndex))
            {
                return _tileProperties[tileIndex];
            }
            return tileIndex;
        }

        // ------------------------------------------------------------------
        // Phase 6b: solid-mask seam + tag queries. Both are engine-side pure
        // readers over TileDataGrid; no editor references, and tags stay data.
        // ------------------------------------------------------------------

        /// <summary>
        /// Solid-mask seam for <see cref="TileMapColliderSystem"/>/
        /// <see cref="TileColliderMesh"/>: a cell is collider-solid when its
        /// TileDataComponent exists and has <see cref="TileDataComponent.hasCollider"/>
        /// set. Out-of-bounds cells are not solid.
        /// </summary>
        public bool IsCellColliderSolid(int x, int y)
        {
            if(x < 0 || x >= Width || y < 0 || y >= Height)
                return false;

            if (_tileSource != null)
                return GetTileData(x, y) is TileDataComponent sourceData && sourceData.hasCollider;

            var grid = TileDataGrid;
            if(grid == null)
                return false;

            return grid[x, y] is TileDataComponent data && data.hasCollider;
        }

        /// <summary>
        /// Enumerates every logical cell whose tile data carries
        /// <paramref name="tag"/> (ordinal match against
        /// <see cref="TileDataComponent.Tags"/>). Pure enumeration over the
        /// grid, O(w×h) per call — deliberately uncached: per-cell tag edits
        /// have no version bump to invalidate a cached index against, and map
        /// sizes make a linear rescan cheap. Empty/null tag yields nothing.
        /// </summary>
        public IEnumerable<(int X, int Y)> GetCellsWithTag(string tag)
        {
            if(string.IsNullOrEmpty(tag))
                yield break;

            int w = Width;
            int h = Height;
            if (_tileSource != null)
            {
                for(int y = 0; y < h; y++)
                {
                    for(int x = 0; x < w; x++)
                    {
                        if(GetTileData(x, y) is TileDataComponent sourceData
                           && sourceData.Tags != null
                           && sourceData.Tags.Contains(tag, StringComparer.Ordinal))
                        {
                            yield return (x, y);
                        }
                    }
                }
                yield break;
            }

            var grid = TileDataGrid;
            if(grid == null)
                yield break;

            for(int y = 0; y < h; y++)
            {
                for(int x = 0; x < w; x++)
                {
                    if(grid[x, y] is TileDataComponent data
                       && data.Tags != null
                       && data.Tags.Contains(tag, StringComparer.Ordinal))
                    {
                        yield return (x, y);
                    }
                }
            }
        }

        /// <summary>
        /// First cell whose tile data carries <paramref name="tag"/> (scan
        /// order x-then-y), or null when no cell matches. Same O(w×h) cost and
        /// no-cache reasoning as <see cref="GetCellsWithTag"/>.
        /// </summary>
        public (int X, int Y)? FirstCellWithTag(string tag)
        {
            if(string.IsNullOrEmpty(tag))
                return null;

            int w = Width;
            int h = Height;
            if (_tileSource != null)
            {
                for(int y = 0; y < h; y++)
                {
                    for(int x = 0; x < w; x++)
                    {
                        if(GetTileData(x, y) is TileDataComponent sourceData
                           && sourceData.Tags != null
                           && sourceData.Tags.Contains(tag, StringComparer.Ordinal))
                        {
                            return (x, y);
                        }
                    }
                }
                return null;
            }

            var grid = TileDataGrid;
            if(grid == null)
                return null;

            for(int y = 0; y < h; y++)
            {
                for(int x = 0; x < w; x++)
                {
                    if(grid[x, y] is TileDataComponent data
                       && data.Tags != null
                       && data.Tags.Contains(tag, StringComparer.Ordinal))
                    {
                        return (x, y);
                    }
                }
            }

            return null;
        }
    }
}

