using System;
using System.Collections.Generic;

namespace Engine.Core.Gameplay
{
    /// <summary>
    /// Phase 6b: greedy maximal-rectangle merge over a solid-cell mask plus the
    /// incremental re-merge used by <see cref="TileMapColliderSystem"/> when a
    /// small region of the grid changes.
    ///
    /// The merge is the standard greedy meshing scan: for each unvisited solid
    /// cell, extend right while solid/unvisited, then extend down while the
    /// whole row span stays solid/unvisited, and emit one rect. This collapses
    /// typical level masks (rows, slabs, plates) from thousands of single-cell
    /// boxes to a handful of rectangles; decompositions of L/T shaped regions
    /// are not guaranteed to be the theoretical minimum, only greedy-maximal.
    ///
    /// Pure math — no scene, physics, or editor references, so it is directly
    /// unit-testable.
    /// </summary>
    public static class TileColliderMesh
    {
        /// <summary>
        /// Builds the full rect set for the mask described by
        /// <paramref name="isSolid"/> over the [0,width)×[0,height) logical grid.
        /// Returns an empty list when nothing is solid.
        /// </summary>
        public static List<MapCellRect> BuildRects(int width, int height, Func<int, int, bool> isSolid)
            => BuildWindowRects(new MapCellRect(0, 0, width, height), width, height, isSolid);

        /// <summary>
        /// Incremental patch window for a dirty region: the dirty rect expanded
        /// by a 1-cell ring, clamped to the grid. The ring makes a rect that
        /// merely touches the changed cells re-merge with them instead of
        /// leaving a permanently split seam.
        /// </summary>
        public static MapCellRect PatchWindow(MapCellRect dirty, int width, int height)
        {
            var x0 = Math.Max(0, dirty.X - 1);
            var y0 = Math.Max(0, dirty.Y - 1);
            var x1 = Math.Min(width, dirty.X + dirty.Width + 1);
            var y1 = Math.Min(height, dirty.Y + dirty.Height + 1);
            return new MapCellRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
        }

        /// <summary>
        /// Re-merges ONLY <paramref name="window"/> against the mask: returns
        /// the rects covering the window's current solid cells (empty when the
        /// window has none). Callers that keep a live rect set must first drop
        /// their rects overlapping the window — any rect covering a window
        /// cell overlaps it — then append these results
        /// (see <see cref="PatchRects"/> for that convenience wrapper).
        /// </summary>
        public static List<MapCellRect> BuildWindowRects(
            MapCellRect window,
            int width,
            int height,
            Func<int, int, bool> isSolid)
        {
            var rects = new List<MapCellRect>();
            if(isSolid == null || window.Width <= 0 || window.Height <= 0)
                return rects;

            var wx1 = Math.Min(width, window.X + window.Width);
            var wy1 = Math.Min(height, window.Y + window.Height);
            if(window.X >= wx1 || window.Y >= wy1)
                return rects;

            var windowWidth = wx1 - window.X;
            var windowHeight = wy1 - window.Y;
            var visited = new bool[windowWidth, windowHeight];
            for(var y = window.Y; y < wy1; y++)
            {
                for(var x = window.X; x < wx1; x++)
                {
                    if(visited[x - window.X, y - window.Y] || !isSolid(x, y))
                        continue;

                    // Extend right along this row while the run stays solid and unclaimed.
                    var runWidth = 1;
                    while(x + runWidth < wx1
                          && !visited[x + runWidth - window.X, y - window.Y]
                          && isSolid(x + runWidth, y))
                    {
                        runWidth++;
                    }

                    // Extend down while the entire row span is solid and unclaimed.
                    var runHeight = 1;
                    while(y + runHeight < wy1 && RowSpanSolid(x, y + runHeight, runWidth, isSolid, window, visited))
                        runHeight++;

                    for(var cy = y; cy < y + runHeight; cy++)
                        for(var cx = x; cx < x + runWidth; cx++)
                            visited[cx - window.X, cy - window.Y] = true;

                    rects.Add(new MapCellRect(x, y, runWidth, runHeight));
                }
            }

            return rects;
        }

        /// <summary>
        /// Incremental patch of an existing rect list for one dirty region:
        /// drops every list entry overlapping the dirty region's
        /// <see cref="PatchWindow"/> and appends the re-merge result. Rects
        /// outside the re-merge region stay untouched, which bounds the work to
        /// the edited area instead of the whole map.
        ///
        /// The re-merge region starts as the dirty window (1-cell ring, see
        /// <see cref="PatchWindow"/>) and grows to the bounding box of every
        /// rect it removes, to a fixpoint: a removed rect may extend beyond the
        /// window (e.g. a long row), and its out-of-window cells must be
        /// re-derived too, along with any further rects they touch. Without the
        /// fixpoint those cells would silently lose coverage. The returned
        /// lists report exactly which rects were replaced, so callers keeping
        /// fixture state can remove/rebuild just those.
        /// </summary>
        public static (List<MapCellRect> Removed, List<MapCellRect> Added) PatchRects(
            List<MapCellRect> rects,
            MapCellRect dirty,
            int width,
            int height,
            Func<int, int, bool> isSolid)
        {
            var removed = new List<MapCellRect>();
            var added = new List<MapCellRect>();
            if(rects == null || isSolid == null)
                return (removed, added);

            var region = PatchWindow(dirty, width, height);
            if(region.Width <= 0 || region.Height <= 0)
                return (removed, added);

            // Fixpoint expansion: remove every rect overlapping the growing
            // region and fold its extent into the region.
            var doomed = new HashSet<int>();
            bool grew = true;
            while(grew)
            {
                grew = false;
                for(var i = 0; i < rects.Count; i++)
                {
                    if(doomed.Contains(i) || !Overlaps(rects[i], region))
                        continue;

                    doomed.Add(i);
                    removed.Add(rects[i]);
                    region = BoundingBox(region, rects[i]);
                    grew = true;
                }
            }

            for(var i = rects.Count - 1; i >= 0; i--)
            {
                if(doomed.Contains(i))
                    rects.RemoveAt(i);
            }

            added.AddRange(BuildWindowRects(region, width, height, isSolid));
            rects.AddRange(added);
            return (removed, added);
        }

        private static MapCellRect BoundingBox(MapCellRect a, MapCellRect b)
        {
            var x0 = Math.Min(a.X, b.X);
            var y0 = Math.Min(a.Y, b.Y);
            var x1 = Math.Max(a.X + a.Width, b.X + b.Width);
            var y1 = Math.Max(a.Y + a.Height, b.Y + b.Height);
            return new MapCellRect(x0, y0, x1 - x0, y1 - y0);
        }

        public static bool Overlaps(MapCellRect a, MapCellRect b)
            => a.X < b.X + b.Width
               && a.X + a.Width > b.X
               && a.Y < b.Y + b.Height
               && a.Y + a.Height > b.Y;

        private static bool RowSpanSolid(
            int x,
            int y,
            int runWidth,
            Func<int, int, bool> isSolid,
            MapCellRect window,
            bool[,] visited)
        {
            for(var i = 0; i < runWidth; i++)
            {
                if(visited[x + i - window.X, y - window.Y] || !isSolid(x + i, y))
                    return false;
            }

            return true;
        }
    }
}
