using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Executes <see cref="GridFootprintOccupancyComponent"/> register /
    /// unregister requests (doc 35 §4.2). Deferred semantics: the per-frame
    /// scan only collects requests; every map mutation happens after the scan,
    /// so event handlers and scripts that toggle components cannot re-enter
    /// mid-scan.
    ///
    /// Per frame, for every enabled footprint component:
    /// - an <see cref="GridFootprintOccupancyComponent.RequestUnregister"/>
    ///   request runs first (snapshot restore), and a same-frame register
    ///   request re-runs after it (a "relocate" = restore, then re-register);
    /// - an auto-register component (<c>AutoRegister</c>, default on) that is
    ///   not yet registered registers on the first update after it becomes
    ///   enabled;
    /// - a DISABLED component that is still registered unregisters
    ///   automatically, so disabling a building always releases its cells.
    ///
    /// Every cell write goes through <see cref="Map.SetGridValue"/> /
    /// <see cref="Map.SetTileData"/>, which bump <see cref="Map.Version"/> on
    /// real content change — navigation grids, collider masks and render
    /// chunks rebuild from that stamp.
    ///
    /// Play-mode only (<c>UsedInEditor</c> stays false, the <c>GameSystem</c>
    /// default). Registered after the pathfinding band and before the UI /
    /// script bands, so footprint edits land before pathfinding snapshots and
    /// scripts observe them.
    /// </summary>
    public class GridFootprintOccupancySystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; }

        private readonly List<GridFootprintOccupancyComponent> _registered = new();
        private readonly List<GridFootprintOccupancyComponent> _toRegister = new();
        private readonly List<GridFootprintOccupancyComponent> _toUnregister = new();

        public GridFootprintOccupancySystem()
        {
            RequiredComponents = Query.Has<GridFootprintOccupancyComponent>();
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var scene = ContextScene;
            if(scene == null)
                return;

            // Pass 1 — classify requests (no map mutation here).
            foreach(var entity in gameObjects)
            {
                var component = entity.GetComponent<GridFootprintOccupancyComponent>();
                if(component is null)
                    continue;

                if(!component.isEnabled)
                {
                    if(component.IsRegistered)
                        _toUnregister.Add(component);
                    continue;
                }

                if(component.UnregisterRequested)
                    _toUnregister.Add(component);

                if(component.RegisterRequested || (component.AutoRegister && !component.IsRegistered))
                    _toRegister.Add(component);
            }

            // Pass 2 — execute the deferred requests. Unregister before
            // register so a same-frame re-request re-snapshots the restored
            // cells rather than the footprint's own writes.
            foreach(var component in _toUnregister)
            {
                Unregister(component);
                component.ClearRequests();
            }

            foreach(var component in _toRegister)
            {
                component.ClearRequests();
                if(component.IsRegistered || !component.isEnabled)
                    continue;

                if(component.TryRegisterNow(scene, out var failureReason))
                {
                    _registered.Add(component);
                }
                else
                {
                    // One failed attempt per request (bad anchor, missing
                    // map, ...). Scripts can RequestRegister again; auto-
                    // register components retry next frame while enabled.
                    Utilities.Log.Warning(
                        $"[GridFootprintOccupancySystem] Register failed for '{(component.gameObject?.Name ?? "?")}': {failureReason}");
                }
            }

            _toRegister.Clear();
            _toUnregister.Clear();
        }

        private void Unregister(GridFootprintOccupancyComponent component)
        {
            component.RestoreNow();
            _registered.Remove(component);
        }

        /// <summary>
        /// True when any currently registered footprint covers any cell of the
        /// given area. Placement-layer seam: callers validate BEFORE they
        /// spawn/commit a building. Destroyed components are pruned lazily.
        /// </summary>
        public bool IsAreaOccupied(Map map, int cellX, int cellY, int width, int height)
        {
            if(map == null || width <= 0 || height <= 0)
                return false;

            for(var i = _registered.Count - 1; i >= 0; i--)
            {
                var component = _registered[i];
                var gameObject = component.gameObject;
                if(gameObject == null || gameObject.ContextScene == null || gameObject._isDestroyed)
                {
                    _registered.RemoveAt(i);
                    continue;
                }

                if(!ReferenceEquals(component.RegisteredMap, map))
                    continue;

                var (anchorX, anchorY) = component.AnchorCell;
                if(cellX < anchorX + component.Width &&
                    cellX + width > anchorX &&
                    cellY < anchorY + component.Height &&
                    cellY + height > anchorY)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
