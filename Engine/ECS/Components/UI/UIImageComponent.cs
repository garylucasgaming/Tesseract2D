using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Xna.Framework;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Visual mode for <see cref="UIImageComponent"/>. Simple is the legacy
    /// stretched sprite; Sliced reuses the existing nine-slice insets on the
    /// element's SpriteComponent; Tiled repeats the source texture at native
    /// pixel size; Filled crops the source along <see cref="UIFillDirection"/>
    /// by <see cref="UIImageComponent.FillAmount"/>.
    /// </summary>
    public enum UIImageMode
    {
        Simple,
        Sliced,
        Tiled,
        Filled
    }

    /// <summary>
    /// Pure, headless-testable math behind the image modes. Drawing itself
    /// rides the canvas SpriteBatch through <see cref="UIWidgetRendering"/>.
    /// </summary>
    public static class UIImageMath
    {
        public static float ClampFillAmount(float fillAmount)
        {
            if(float.IsNaN(fillAmount))
                return 0f;
            return Math.Clamp(fillAmount, 0f, 1f);
        }

        /// <summary>
        /// Source rectangle visible when <paramref name="source"/> is filled
        /// to <paramref name="fillAmount"/> in <paramref name="direction"/>.
        /// Empty when the amount is 0; the full source at 1.
        /// </summary>
        public static Rectangle ComputeFillSourceRect(Rectangle source, float fillAmount, UIFillDirection direction)
        {
            if(source.Width <= 0 || source.Height <= 0)
                return Rectangle.Empty;

            float amount = ClampFillAmount(fillAmount);
            if(amount <= 0f)
                return Rectangle.Empty;
            if(amount >= 1f)
                return source;

            switch(direction)
            {
                case UIFillDirection.RightToLeft:
                {
                    int width = Math.Min(source.Width, Math.Max(1, (int)MathF.Round(source.Width * amount)));
                    return new Rectangle(source.Right - width, source.Y, width, source.Height);
                }

                case UIFillDirection.TopToBottom:
                {
                    int height = Math.Min(source.Height, Math.Max(1, (int)MathF.Round(source.Height * amount)));
                    return new Rectangle(source.X, source.Y, source.Width, height);
                }

                case UIFillDirection.BottomToTop:
                {
                    int height = Math.Min(source.Height, Math.Max(1, (int)MathF.Round(source.Height * amount)));
                    return new Rectangle(source.X, source.Bottom - height, source.Width, height);
                }

                default: // LeftToRight
                {
                    int width = Math.Min(source.Width, Math.Max(1, (int)MathF.Round(source.Width * amount)));
                    return new Rectangle(source.X, source.Y, width, source.Height);
                }
            }
        }

        /// <summary>
        /// Decomposes a destination rect into native-size tile pieces of
        /// <paramref name="source"/>, clipped to <paramref name="clip"/> when
        /// supplied (clipped tiles also crop their source proportionally).
        /// </summary>
        public static List<NineSliceRenderer.NineSlicePiece> BuildTilePieces(Rectangle source,
            Rectangle destination, Rectangle? clip = null)
        {
            var pieces = new List<NineSliceRenderer.NineSlicePiece>();
            if(source.Width <= 0 || source.Height <= 0 || destination.Width <= 0 || destination.Height <= 0)
                return pieces;

            Rectangle visible = destination;
            if(clip is Rectangle clipRect)
            {
                visible = Rectangle.Intersect(destination, clipRect);
                if(visible.Width <= 0 || visible.Height <= 0)
                    return pieces;
            }

            int tileWidth = source.Width;
            int tileHeight = source.Height;
            int columns = (destination.Width + tileWidth - 1) / tileWidth;
            int rows = (destination.Height + tileHeight - 1) / tileHeight;

            int firstColumn = Math.Max(0, (int)Math.Floor((visible.Left - destination.Left) / (double)tileWidth));
            int lastColumn = Math.Min(columns - 1, (int)Math.Floor((visible.Right - 1 - destination.Left) / (double)tileWidth));
            int firstRow = Math.Max(0, (int)Math.Floor((visible.Top - destination.Top) / (double)tileHeight));
            int lastRow = Math.Min(rows - 1, (int)Math.Floor((visible.Bottom - 1 - destination.Top) / (double)tileHeight));

            for(int row = firstRow; row <= lastRow; row++)
            {
                int tileY = destination.Y + row * tileHeight;
                int fullHeight = Math.Min(tileHeight, destination.Bottom - tileY);
                for(int column = firstColumn; column <= lastColumn; column++)
                {
                    int tileX = destination.X + column * tileWidth;
                    int fullWidth = Math.Min(tileWidth, destination.Right - tileX);
                    var tileRect = new Rectangle(tileX, tileY, fullWidth, fullHeight);
                    var clipped = Rectangle.Intersect(tileRect, visible);
                    if(clipped.Width <= 0 || clipped.Height <= 0)
                        continue;

                    int srcX = source.X + (clipped.X - tileX);
                    int srcY = source.Y + (clipped.Y - tileY);
                    pieces.Add(new NineSliceRenderer.NineSlicePiece(
                        new Rectangle(srcX, srcY, clipped.Width, clipped.Height),
                        clipped));
                }
            }

            return pieces;
        }
    }

    public class UIImageComponent : UIElementComponent
    {
        private float _fillAmount = 1f;

        [Browsable(false)]
        public SpriteComponent Sprite
        {
        get; set; }

        /// <summary>Stretch (Simple), nine-slice (Sliced), repeat (Tiled) or cropped fill (Filled).</summary>
        public UIImageMode ImageMode { get; set; } = UIImageMode.Simple;

        /// <summary>0..1 fill fraction used by <see cref="UIImageMode.Filled"/>.</summary>
        public float FillAmount
        {
            get => _fillAmount;
            set => _fillAmount = UIImageMath.ClampFillAmount(value);
        }

        /// <summary>Direction the filled portion grows in.</summary>
        public UIFillDirection FillDirection { get; set; } = UIFillDirection.LeftToRight;

        public override void OnEnabled()
        {
            if(!gameObject.HasComponent<SpriteComponent>())
            {

                Sprite = gameObject.AddComponent<SpriteComponent>();
                Sprite.isUI = true;
            }
            else
            {
                Sprite = gameObject.GetComponent<SpriteComponent>();
                Sprite.isUI = true;
            }
        }


    }
}
