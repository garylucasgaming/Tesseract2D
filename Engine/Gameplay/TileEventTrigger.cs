using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;

namespace Engine.Core.Gameplay
{
    /// <summary>
    /// Phase 6b: fires a tile's <see cref="TileDataComponent.TileEvent"/> the
    /// way GameEvents are normally fired elsewhere in the engine — resolve the
    /// target GameObject, then invoke the event (InputActionSystem and the
    /// AnimTree per-cell events follow the same resolve-then-Invoke shape).
    ///
    /// Tile rows load from database/map files before scene entities exist, so
    /// the event's live target reference is usually unset after a load; the
    /// trigger re-resolves it from <see cref="TileDataComponent.TileEventTargetId"/>
    /// (see the field's docs for why the key is a serialized Guid string).
    ///
    /// Mode-agnostic by design (pure resolve + invoke): callers gate it on play
    /// state the same way they gate any other GameEvent dispatch.
    /// </summary>
    public static class TileEventTrigger
    {
        /// <summary>
        /// Fires the tile event of the cell at (<paramref name="x"/>,
        /// <paramref name="y"/>) on <paramref name="map"/>, resolving the
        /// target against the map's context scene. Returns true when an event
        /// was resolved and invoked; false when the cell has no tile data, no
        /// event target, or the target no longer exists (all safe no-ops,
        /// mirroring GameEvent's own empty guards).
        /// </summary>
        public static bool Trigger(Map map, int x, int y)
            => map == null ? false : Trigger(map.ContextScene, map, x, y);

        /// <summary>
        /// Fires the tile event of the cell at (<paramref name="x"/>,
        /// <paramref name="y"/>) on <paramref name="map"/>, resolving the
        /// target against <paramref name="scene"/> (an explicit scene override
        /// for callers driving maps outside their own context).
        /// </summary>
        public static bool Trigger(GameScene scene, Map map, int x, int y)
        {
            if(scene == null || map == null)
                return false;

            // Per-cell instance from the painted grid (same read the editor's
            // per-cell data editor uses) — Map.GetTileData would resolve the
            // tile-database ROW template instead, losing per-cell edits.
            var grid = map.TileDataGrid;
            if(grid == null
               || x < 0 || x >= map.Width || y < 0 || y >= map.Height
               || grid[x, y] is not TileDataComponent tileData)
            {
                return false;
            }

            var tileEvent = tileData.TileEvent;
            if(tileEvent == null)
                return false;

            if(tileEvent.TargetGameObject == null
               && Guid.TryParse(tileData.TileEventTargetId, out var targetId)
               && targetId != Guid.Empty)
            {
                var target = scene.Entities?.Find(targetId);
                if(target == null)
                {
                    Log.Error($"[TileEvent] Cell ({x}, {y}) on map '{map.MapName}' references missing entity {targetId}.");
                    return false;
                }

                tileEvent.TargetGameObject = target;
                tileEvent.ClearCache();
            }

            if(tileEvent.TargetGameObject == null)
                return false;

            tileEvent.Invoke();
            return true;
        }
    }
}
