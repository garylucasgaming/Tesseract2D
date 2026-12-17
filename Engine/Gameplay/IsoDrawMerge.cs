using System;
using System.Collections.Generic;

namespace Engine.Core.Gameplay
{
    /// <summary>
    /// Iso entity-vs-tile painter merge (doc 27 §4). Both streams carry ONE
    /// shared depth key — the quad/entity center's map-relative world Y — and
    /// are merged into a single painter's sequence:
    ///
    /// - tile key: the iso diamond center's authored world Y
    ///   (<c>Origin + topLeft.Y + tileHeight/2</c>, see
    ///   <c>TileMapRenderSystem.DrawIsoCell</c>'s merge sink);
    /// - sprite key: <c>TransformComponent.WorldPosition.Y</c>.
    ///
    /// A unit snapped to a cell center ties exactly with its own diamond, and
    /// tiles draw FIRST on ties, so the unit paints over its own floor while
    /// the diamond one row down (key = unit key + half a tile) occludes it.
    ///
    /// Iso diamonds never overlap each other. Cell (x, y)'s diamond is
    /// inscribed in its tile-size box centered at
    /// ((x−y)·w/2 + w/2, (x+y)·h/2 + h/2) (MapGridMath.CellToWorld plus the
    /// half-box center). Two such diamonds (of equal size) overlap iff
    /// |Δcx|/w + |Δcy|/h &lt; 1; substituting the center deltas gives
    /// (|Δx−Δy| + |Δx+Δy|)/2 = max(|Δx|, |Δy|), which is ≥ 1 for any two
    /// distinct integer cells — diagonal neighbours touch at exactly 1, never
    /// overlap. This relies on the SQUARE tile-size box DrawIsoCell always
    /// draws (tileWidth = tileHeight = tileSize); a future w≠h iso path would
    /// have to re-check. So re-keying the row-major tile order cannot break
    /// tile-vs-tile occlusion. Square/DualGrid maps never join the merge.
    ///
    /// Pure decision core, headless-testable (Engine.Tests/IsoDrawMergeTests).
    /// </summary>
    public static class IsoDrawMerge
    {
        /// <summary>Extracts the (Key, Seq) sort pair: Seq breaks equal-key ties in stream order.</summary>
        public delegate (float Key, int Seq) KeyOf<in T>(T item);

        /// <summary>
        /// Two-pointer merge of two (Key, Seq)-sorted streams into a draw order.
        /// <c>order[i] = (IsTile, index into the respective stream)</c>; equal
        /// keys draw the tile first. Inputs must already be sorted ascending by
        /// (Key, Seq) — the callers sort with the same tie rule.
        /// </summary>
        public static void BuildOrder<TTile, TSprite>(
            List<TTile> tiles, KeyOf<TTile> tileKey,
            List<TSprite> sprites, KeyOf<TSprite> spriteKey,
            List<(bool IsTile, int Index)> order)
        {
            if(order == null)
                throw new ArgumentNullException(nameof(order));
            order.Clear();
            if(tiles == null || sprites == null || tileKey == null || spriteKey == null)
                throw new ArgumentNullException(tiles == null ? nameof(tiles) : sprites == null ? nameof(sprites) : tileKey == null ? nameof(tileKey) : nameof(spriteKey));

            int ti = 0, si = 0;
            while(ti < tiles.Count || si < sprites.Count)
            {
                if(si >= sprites.Count)
                {
                    order.Add((true, ti++));
                    continue;
                }

                if(ti >= tiles.Count)
                {
                    order.Add((false, si++));
                    continue;
                }

                var tk = tileKey(tiles[ti]);
                var sk = spriteKey(sprites[si]);
                if(tk.Key <= sk.Key)
                    order.Add((true, ti++));
                else
                    order.Add((false, si++));
            }
        }

        /// <summary>
        /// Stable in-place sort by (Key, Seq) — the merge precondition. List.Sort
        /// is unstable, so Seq must be the caller's insertion order and the
        /// comparer falls back to it for equal keys.
        /// </summary>
        public static void SortByDepth<T>(List<T> items, KeyOf<T> keyOf)
        {
            if(items == null || keyOf == null || items.Count < 2)
                return;
            items.Sort((a, b) =>
            {
                var ka = keyOf(a);
                var kb = keyOf(b);
                if(ka.Key != kb.Key)
                    return ka.Key.CompareTo(kb.Key);
                return ka.Seq.CompareTo(kb.Seq);
            });
        }

        /// <summary>
        /// The tile key for one iso cell draw, matching the drawn quad
        /// (<c>Origin + topLeft.Y + offsetY + tileHeight/2</c>) — unrounded, so
        /// an entity whose WorldPosition sits at the authored diamond center
        /// ties exactly with its own tile.
        /// </summary>
        public static float TileKey(float originY, float topLeftY, float offsetY, float tileHeight)
            => originY + topLeftY + offsetY + tileHeight * 0.5f;
    }
}
