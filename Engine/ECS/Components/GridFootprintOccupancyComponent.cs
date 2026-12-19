using Engine.Core.ECS.Attributes;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Genre-neutral multi-cell footprint occupancy on a tile map (doc 35
    /// §4.2). A footprint is <see cref="Width"/>×<see cref="Height"/> map
    /// cells anchored either at the owning entity's transform position (the
    /// cell containing <see cref="TransformComponent.WorldPosition"/>, treated
    /// as the min corner) or at the explicit <see cref="OriginCellX"/> /
    /// <see cref="OriginCellY"/> override.
    ///
    /// The <see cref="Systems.GridFootprintOccupancySystem"/> executes the
    /// deferred requests: on register it snapshots the original grid values
    /// and per-cell tile data, then (optionally) writes
    /// <see cref="OccupiedTileValue"/> into the grid and the resolved
    /// <see cref="TileDataComponent"/> row into each cell (so collider/pathing
    /// snapshots built from <see cref="Map.IsCellColliderSolid"/> see the
    /// footprint). On unregister it restores the snapshotted cells verbatim —
    /// never hardcoded replacement tiles. Every actual cell write goes through
    /// <see cref="Map.SetGridValue"/> / <see cref="Map.SetTileData"/>, which
    /// bump <see cref="Map.Version"/> so cached map snapshots (navigation
    /// grids, collider masks, render chunks) rebuild.
    ///
    /// Consumers (RTS buildings/resources, Survival building placement) call
    /// <see cref="RequestRegister"/> on spawn and
    /// <see cref="RequestUnregister"/> on destruction/depletion; the system
    /// also auto-unregisters when the component is disabled, and the
    /// component's <see cref="OnDestroy"/> restores its cells even outside the
    /// update loop (scene teardown). No overlap conflict checking here —
    /// placement validation is a placement-layer concern; consumers can query
    /// <see cref="Systems.GridFootprintOccupancySystem.IsAreaOccupied"/>.
    /// </summary>
    public class GridFootprintOccupancyComponent : GameComponent
    {
        [Header("Footprint")]
        [Min(1)]
        [Step(1)]
        public int Width = 1;

        [Min(1)]
        [Step(1)]
        public int Height = 1;

        /// <summary>Name (<see cref="Map.MapName"/>) of the map this footprint occupies. Empty = the scene's ActiveMap.</summary>
        public string MapName = string.Empty;

        /// <summary>Register automatically on the next system update while enabled (pre-placed buildings need no script call).</summary>
        public bool AutoRegister = true;

        [Header("Occupied cells")]
        /// <summary>Grid value written into every occupied cell while registered.</summary>
        [Min(0)]
        [Step(1)]
        public int OccupiedTileValue = 1;

        /// <summary>When false, registration snapshots/restores cells but never rewrites the grid values (tile-data-only occupancy).</summary>
        public bool ApplyTileValues = true;

        // Optional occupied tile-data binding (DataLink-style id/name): when it
        // resolves to a row, each occupied cell's tile data is replaced with it
        // (hasCollider rows make the cells solid to colliders and pathing).
        public Guid OccupiedTileDataId = Guid.Empty;
        public string OccupiedTileDataDatabase = string.Empty;
        public string OccupiedTileDataName = string.Empty;

        [Header("Anchor")]
        /// <summary>When true, the footprint anchors at the explicit cell below instead of the entity's transform position.</summary>
        public bool UseExplicitOrigin = false;

        [Min(0)]
        [Step(1)]
        public int OriginCellX = 0;

        [Min(0)]
        [Step(1)]
        public int OriginCellY = 0;

        // ------------------------------------------------------------------
        // Registration state (getter-only public; internal mutation surface
        // for GridFootprintOccupancySystem, same assembly).
        // ------------------------------------------------------------------

        private Map? _registeredMap;
        private int _anchorX;
        private int _anchorY;
        private bool _isRegistered;
        private bool _registerRequested;
        private bool _unregisterRequested;
        private List<OccupiedCell>? _snapshot;

        /// <summary>True while the footprint occupies map cells (register executed, restore not yet run).</summary>
        [Browsable(false)]
        public bool IsRegistered => _isRegistered;

        /// <summary>The map the footprint is currently registered on (null while unregistered).</summary>
        [Browsable(false)]
        public Map? RegisteredMap => _registeredMap;

        /// <summary>Anchor (min-corner) cell the footprint was registered at.</summary>
        [Browsable(false)]
        public (int X, int Y) AnchorCell => (_anchorX, _anchorY);

        internal bool RegisterRequested => _registerRequested;
        internal bool UnregisterRequested => _unregisterRequested;

        /// <summary>Queues registration; the occupancy system executes it on its next update (deferred, after its scan).</summary>
        public void RequestRegister() => _registerRequested = true;

        /// <summary>Queues unregistration (tile restore); the occupancy system executes it on its next update.</summary>
        public void RequestUnregister() => _unregisterRequested = true;

        internal void ClearRequests()
        {
            _registerRequested = false;
            _unregisterRequested = false;
        }

        /// <summary>
        /// Snapshot of one occupied cell at register time: original grid value
        /// and original tile-data row reference, restored verbatim on
        /// unregister (never a hardcoded replacement tile).
        /// </summary>
        internal readonly struct OccupiedCell
        {
            public readonly int X;
            public readonly int Y;
            public readonly int OriginalGridValue;
            public readonly DataComponent? OriginalTileData;

            public OccupiedCell(int x, int y, int originalGridValue, DataComponent? originalTileData)
            {
                X = x;
                Y = y;
                OriginalGridValue = originalGridValue;
                OriginalTileData = originalTileData;
            }
        }

        /// <summary>Executes registration immediately. Internal: the occupancy system (and tests) drive it.</summary>
        internal bool TryRegisterNow(GameScene scene, out string failureReason)
        {
            failureReason = string.Empty;

            var map = ResolveMap(scene);
            if(map == null)
            {
                failureReason = "map not found";
                return false;
            }

            if(!TryResolveAnchor(scene, map, out _anchorX, out _anchorY, out failureReason))
                return false;

            var tileData = ResolveOccupiedTileData(scene);
            _snapshot = new List<OccupiedCell>(Width * Height);

            for(var y = _anchorY; y < _anchorY + Height; y++)
            {
                for(var x = _anchorX; x < _anchorX + Width; x++)
                {
                    if(x < 0 || x >= map.Width || y < 0 || y >= map.Height)
                        continue; // partial off-map footprints clamp to the map bounds

                    _snapshot.Add(new OccupiedCell(x, y, map.GetGridValue(x, y), map.GetTileData(x, y)));

                    if(ApplyTileValues)
                        map.SetGridValue(x, y, OccupiedTileValue);

                    if(tileData != null)
                        map.SetTileData(x, y, tileData);
                }
            }

            _registeredMap = map;
            _isRegistered = true;
            return true;
        }

        /// <summary>Restores the snapshotted cells immediately. Internal: the occupancy system, disable handling and OnDestroy drive it.</summary>
        internal void RestoreNow()
        {
            if(!_isRegistered)
            {
                _snapshot = null;
                _registeredMap = null;
                return;
            }

            var map = _registeredMap;
            var snapshot = _snapshot;
            if(map != null && snapshot != null)
            {
                foreach(var cell in snapshot)
                {
                    if(cell.X < 0 || cell.X >= map.Width || cell.Y < 0 || cell.Y >= map.Height)
                        continue;

                    map.SetGridValue(cell.X, cell.Y, cell.OriginalGridValue);
                    map.SetTileData(cell.X, cell.Y, cell.OriginalTileData);
                }
            }

            _snapshot = null;
            _registeredMap = null;
            _isRegistered = false;
        }

        public override void OnDestroy()
        {
            // Scene teardown or runtime destroy outside the update loop: the
            // cells must not keep the occupied write. Restore is harmless when
            // the map is already gone.
            RestoreNow();
            base.OnDestroy();
        }

        private Map? ResolveMap(GameScene scene)
        {
            if(scene.SceneMaps == null || scene.SceneMaps.Count == 0)
                return null;

            if(string.IsNullOrWhiteSpace(MapName))
                return scene.ActiveMap;

            return scene.GetMapByName(MapName.Trim());
        }

        private bool TryResolveAnchor(GameScene scene, Map map, out int anchorX, out int anchorY, out string failureReason)
        {
            anchorX = 0;
            anchorY = 0;

            if(UseExplicitOrigin)
            {
                anchorX = OriginCellX;
                anchorY = OriginCellY;
                if(anchorX < 0 || anchorY < 0 || anchorX >= map.Width || anchorY >= map.Height)
                {
                    failureReason = $"explicit origin ({OriginCellX}, {OriginCellY}) outside map '{map.MapName}'";
                    return false;
                }

                failureReason = string.Empty;
                return true;
            }

            var transform = gameObject?.GetComponent<TransformComponent>();
            if(transform == null)
            {
                failureReason = "no TransformComponent to derive the anchor from";
                return false;
            }

            var position = transform.WorldPosition;
            if(!MapGridMath.TryWorldToCell(
                    map.GridType,
                    position.X,
                    position.Y,
                    map.Width,
                    map.Height,
                    map.TileSize,
                    map.TileSize,
                    out anchorX,
                    out anchorY))
            {
                failureReason = $"transform position ({position.X}, {position.Y}) is not on map '{map.MapName}'";
                return false;
            }

            failureReason = string.Empty;
            return true;
        }

        private DataComponent? ResolveOccupiedTileData(GameScene scene)
        {
            var database = scene.Database;
            if(database == null)
                return null;

            if(OccupiedTileDataId != Guid.Empty)
                return database.FindRowByAssetId(OccupiedTileDataId);

            if(string.IsNullOrWhiteSpace(OccupiedTileDataName))
                return null;

            var cleanName = OccupiedTileDataDatabase?.Trim() ?? string.Empty;
            var target = database.GetDatabaseByName(cleanName);
            if(target == null && !string.IsNullOrWhiteSpace(cleanName) &&
                cleanName.EndsWith(".database", StringComparison.OrdinalIgnoreCase))
            {
                target = database.GetDatabaseByName(cleanName.Substring(0, cleanName.Length - ".database".Length));
            }

            if(target == null)
                return null;

            return target.GetComponent(OccupiedTileDataName.Trim());
        }
    }
}
