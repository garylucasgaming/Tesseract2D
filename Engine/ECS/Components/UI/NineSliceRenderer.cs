using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// doc 35 sec. 3.2: nine-slice drawing for the existing sprite/image path.
    /// Draws a texture in up to nine pieces so borders keep their pixel size
    /// while the middle stretches to fill the destination rect. Consumed by
    /// the canvas render pass (UICanvasComponent.Render) when a
    /// <see cref="SpriteComponent"/> opts in with NineSliceEnabled -- no
    /// parallel UI renderer is created.
    /// </summary>
    public static class NineSliceRenderer
    {
        /// <summary>One nine-slice piece: a source rect drawn into a destination rect.</summary>
        public readonly struct NineSlicePiece
        {
            public readonly Rectangle Source;
            public readonly Rectangle Destination;

            public NineSlicePiece(Rectangle source, Rectangle destination)
            {
                Source = source;
                Destination = destination;
            }
        }

        /// <summary>
        /// Pure piece decomposition: clamps the authored corner insets to the
        /// source bounds (never more than half the source size per side) and
        /// to the destination size, then yields up to nine
        /// (source -> destination) rects: 4 corners, 4 edges, 1 center. Insets
        /// of 0 mean "no border on that side"; all-zero insets yield the
        /// single stretched piece (a plain sprite). Exposed separately from
        /// the draw call so corner behavior is testable headlessly.
        /// </summary>
        public static List<NineSlicePiece> BuildPieces(Rectangle source, Rectangle destination,
            int left, int top, int right, int bottom)
        {
            var pieces = new List<NineSlicePiece>(9);

            left = Math.Max(0, left);
            top = Math.Max(0, top);
            right = Math.Max(0, right);
            bottom = Math.Max(0, bottom);

            if(destination.Width <= 0 || destination.Height <= 0)
                return pieces;

            // Degenerate: no insets at all -> plain stretched draw.
            if(left == 0 && top == 0 && right == 0 && bottom == 0)
            {
                pieces.Add(new NineSlicePiece(source, destination));
                return pieces;
            }

            // Clamp insets to half the source size so pieces never overlap.
            int srcL = Math.Min(left, source.Width / 2);
            int srcT = Math.Min(top, source.Height / 2);
            int srcR = Math.Min(right, source.Width / 2);
            int srcB = Math.Min(bottom, source.Height / 2);

            int srcMidW = source.Width - srcL - srcR;
            int srcMidH = source.Height - srcT - srcB;

            // Clamp destination corner sizes so tiny rects still compose.
            int dstL = Math.Min(srcL, destination.Width / 2);
            int dstT = Math.Min(srcT, destination.Height / 2);
            int dstR = Math.Min(srcR, destination.Width - dstL);
            int dstB = Math.Min(srcB, destination.Height - dstT);

            int dstMidW = destination.Width - dstL - dstR;
            int dstMidH = destination.Height - dstT - dstB;

            int srcX = source.X;
            int srcY = source.Y;
            int dstX = destination.X;
            int dstY = destination.Y;

            // Corners (native pixel size).
            if(srcL > 0 && srcT > 0 && dstL > 0 && dstT > 0)
                pieces.Add(new NineSlicePiece(
                    new Rectangle(srcX, srcY, srcL, srcT),
                    new Rectangle(dstX, dstY, dstL, dstT)));
            if(srcR > 0 && srcT > 0 && dstR > 0 && dstT > 0)
                pieces.Add(new NineSlicePiece(
                    new Rectangle(srcX + srcL + srcMidW, srcY, srcR, srcT),
                    new Rectangle(dstX + dstL + dstMidW, dstY, dstR, dstT)));
            if(srcL > 0 && srcB > 0 && dstL > 0 && dstB > 0)
                pieces.Add(new NineSlicePiece(
                    new Rectangle(srcX, srcY + srcT + srcMidH, srcL, srcB),
                    new Rectangle(dstX, dstY + dstT + dstMidH, dstL, dstB)));
            if(srcR > 0 && srcB > 0 && dstR > 0 && dstB > 0)
                pieces.Add(new NineSlicePiece(
                    new Rectangle(srcX + srcL + srcMidW, srcY + srcT + srcMidH, srcR, srcB),
                    new Rectangle(dstX + dstL + dstMidW, dstY + dstT + dstMidH, dstR, dstB)));

            // Horizontal edges (stretch across, native height).
            if(srcT > 0 && dstT > 0 && srcMidW > 0 && dstMidW > 0)
                pieces.Add(new NineSlicePiece(
                    new Rectangle(srcX + srcL, srcY, srcMidW, srcT),
                    new Rectangle(dstX + dstL, dstY, dstMidW, dstT)));
            if(srcB > 0 && dstB > 0 && srcMidW > 0 && dstMidW > 0)
                pieces.Add(new NineSlicePiece(
                    new Rectangle(srcX + srcL, srcY + srcT + srcMidH, srcMidW, srcB),
                    new Rectangle(dstX + dstL, dstY + dstT + dstMidH, dstMidW, dstB)));

            // Vertical edges (native width, stretch down).
            if(srcL > 0 && dstL > 0 && srcMidH > 0 && dstMidH > 0)
                pieces.Add(new NineSlicePiece(
                    new Rectangle(srcX, srcY + srcT, srcL, srcMidH),
                    new Rectangle(dstX, dstY + dstT, dstL, dstMidH)));
            if(srcR > 0 && dstR > 0 && srcMidH > 0 && dstMidH > 0)
                pieces.Add(new NineSlicePiece(
                    new Rectangle(srcX + srcL + srcMidW, srcY + srcT, srcR, srcMidH),
                    new Rectangle(dstX + dstL + dstMidW, dstY + dstT, dstR, dstMidH)));

            // Center (stretch both axes).
            if(srcMidW > 0 && srcMidH > 0 && dstMidW > 0 && dstMidH > 0)
                pieces.Add(new NineSlicePiece(
                    new Rectangle(srcX + srcL, srcY + srcT, srcMidW, srcMidH),
                    new Rectangle(dstX + dstL, dstY + dstT, dstMidW, dstMidH)));

            return pieces;
        }

        /// <summary>
        /// Draws <paramref name="source"/> of <paramref name="texture"/> into
        /// <paramref name="destination"/> as a nine-slice (see
        /// <see cref="BuildPieces"/> for the decomposition rules). Corners are
        /// drawn 1:1 (native pixels, crisp under any canvas scale), edges
        /// stretch along one axis, the center stretches both. SpriteEffects
        /// are not applied (borders must stay unflipped to read as a frame).
        /// </summary>
        public static void Draw(SpriteBatch spriteBatch, Texture2D texture, Rectangle source, Rectangle destination,
            int left, int top, int right, int bottom, Color color, float layerDepth)
        {
            if(spriteBatch == null || texture == null)
                return;

            foreach(var piece in BuildPieces(source, destination, left, top, right, bottom))
            {
                spriteBatch.Draw(texture, piece.Destination, piece.Source, color, 0f, Vector2.Zero, SpriteEffects.None, layerDepth);
            }
        }
    }
}
