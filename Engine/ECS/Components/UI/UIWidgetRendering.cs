using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Doc 35 sec. 3.4/3.5: shared draw helpers for the visible focus
    /// indication and the standard widgets. Everything rides the owning
    /// canvas's existing SpriteBatch draw path -- one lazily-created 1x1 white
    /// pixel stands in for tinted rects and borders -- so there is no parallel
    /// renderer, and nothing here runs unless a new widget or focus
    /// navigation was authored (default-mode invariance).
    /// </summary>
    public static class UIWidgetRendering
    {
        [Ignore]
        private static Texture2D? _whitePixel;
        private static GraphicsDevice? _whitePixelDevice;

        /// <summary>
        /// The shared 1x1 white pixel used for tinted rects, borders, progress
        /// fills without an authored sprite, and scrollbar thumbs. Created
        /// once per GraphicsDevice (matching the fallback pattern
        /// SpriteRenderSystem/LightingSystem already use).
        /// </summary>
        public static Texture2D GetWhitePixel(GraphicsDevice device)
        {
            if(_whitePixel != null && ReferenceEquals(_whitePixelDevice, device))
                return _whitePixel;

            _whitePixel?.Dispose();
            var texture = new Texture2D(device, 1, 1);
            texture.SetData(new[] { Color.White });
            _whitePixel = texture;
            _whitePixelDevice = device;
            return texture;
        }

        /// <summary>
        /// Draws <paramref name="texture"/> stretched into the axis-aligned
        /// rect (<paramref name="destTopLeft"/>, <paramref name="destSize"/>).
        /// When <paramref name="clip"/> is set, only the intersecting slice is
        /// drawn, with the source rect cropped proportionally so the visible
        /// content is exact -- this is the scroll-view clipping (doc 35
        /// sec. 3.5) applied to widget fills and scrollbar thumbs.
        /// </summary>
        public static void DrawRect(SpriteBatch sb, Texture2D texture, Vector2 destTopLeft,
            Vector2 destSize, Color color, Rectangle? clip)
        {
            if(texture == null)
                return;

            DrawRect(sb, texture, new Rectangle(0, 0, texture.Width, texture.Height),
                destTopLeft, destSize, color, clip);
        }

        /// <summary>
        /// Draws a sub-rect (<paramref name="source"/>) of <paramref name="texture"/>
        /// into the destination rect, with the same proportional clip crop as
        /// the whole-texture overload.
        /// </summary>
        public static void DrawRect(SpriteBatch sb, Texture2D texture, Rectangle source,
            Vector2 destTopLeft, Vector2 destSize, Color color, Rectangle? clip)
        {
            if(sb == null || texture == null)
                return;
            if(destSize.X <= 0f || destSize.Y <= 0f)
                return;
            if(source.Width <= 0 || source.Height <= 0)
                return;

            float scaleSourceX = source.Width;
            float scaleSourceY = source.Height;

            if(clip is Rectangle clipRect)
            {
                int destX = (int)MathF.Floor(destTopLeft.X);
                int destY = (int)MathF.Floor(destTopLeft.Y);
                int destW = (int)MathF.Ceiling(destTopLeft.X + destSize.X) - destX;
                int destH = (int)MathF.Ceiling(destTopLeft.Y + destSize.Y) - destY;
                var visible = Rectangle.Intersect(new Rectangle(destX, destY, destW, destH), clipRect);
                if(visible.Width <= 0 || visible.Height <= 0)
                    return;

                // Proportional source crop: the visible slice of the dest rect
                // maps to the matching slice of the texture.
                float u0 = (visible.X - destTopLeft.X) / destSize.X;
                float v0 = (visible.Y - destTopLeft.Y) / destSize.Y;
                float u1 = (visible.Right - destTopLeft.X) / destSize.X;
                float v1 = (visible.Bottom - destTopLeft.Y) / destSize.Y;

                source = new Rectangle(
                    source.X + (int)(source.Width * u0),
                    source.Y + (int)(source.Height * v0),
                    Math.Max(1, (int)(source.Width * (u1 - u0))),
                    Math.Max(1, (int)(source.Height * (v1 - v0))));

                destTopLeft = new Vector2(visible.X, visible.Y);
                destSize = new Vector2(visible.Width, visible.Height);
                scaleSourceX = source.Width;
                scaleSourceY = source.Height;
            }

            var scale = new Vector2(destSize.X / scaleSourceX, destSize.Y / scaleSourceY);
            sb.Draw(texture, destTopLeft, source, color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }

        /// <summary>
        /// Draws <paramref name="source"/> tiled at native pixel size into
        /// <paramref name="destination"/>, clipped to <paramref name="clip"/>
        /// through the shared DrawRect path (UIImageComponent tiled mode).
        /// </summary>
        public static void DrawTiled(SpriteBatch sb, Texture2D texture, Rectangle source,
            Rectangle destination, Color color, Rectangle? clip)
        {
            foreach(var piece in UIImageMath.BuildTilePieces(source, destination, clip))
            {
                DrawRect(sb, texture, piece.Source,
                    new Vector2(piece.Destination.X, piece.Destination.Y),
                    new Vector2(piece.Destination.Width, piece.Destination.Height),
                    color, null);
            }
        }

        /// <summary>
        /// Draws <paramref name="source"/> cropped to <paramref name="fillAmount"/>
        /// in <paramref name="direction"/> (UIImageComponent filled mode). The
        /// source is cropped, not squashed, so the visible slice matches the
        /// filled portion of the destination rect.
        /// </summary>
        public static void DrawFilled(SpriteBatch sb, Texture2D texture, Rectangle source,
            Vector2 destTopLeft, Vector2 destSize, UIFillDirection direction, float fillAmount,
            Color color, Rectangle? clip)
        {
            float amount = UIImageMath.ClampFillAmount(fillAmount);
            if(amount <= 0f)
                return;

            var sourceRect = UIImageMath.ComputeFillSourceRect(source, amount, direction);
            if(sourceRect.Width <= 0 || sourceRect.Height <= 0)
                return;

            UIProgressBarMath.ComputeFillRect(destTopLeft, destSize, amount, direction,
                out var fillTopLeft, out var fillSize);
            DrawRect(sb, texture, sourceRect, fillTopLeft, fillSize, color, clip);
        }

        /// <summary>
        /// A frame border around the rect: four filled rects through the same
        /// DrawRect path. This is the focus indication (doc 35 sec. 3.4) and
        /// deliberately reuses the canvas's sprite batch rather than a
        /// separate renderer.
        /// </summary>
        public static void DrawBorder(SpriteBatch sb, Texture2D pixel, Vector2 topLeft,
            Vector2 size, float thickness, Color color)
        {
            if(size.X <= 0f || size.Y <= 0f)
                return;

            float t = Math.Clamp(thickness, 1f, MathF.Max(1f, MathF.Min(size.X, size.Y) * 0.5f));

            DrawRect(sb, pixel, topLeft, new Vector2(size.X, t), color, null);
            DrawRect(sb, pixel, topLeft + new Vector2(0f, size.Y - t), new Vector2(size.X, t), color, null);
            DrawRect(sb, pixel, topLeft + new Vector2(0f, t), new Vector2(t, MathF.Max(0f, size.Y - 2f * t)), color, null);
            DrawRect(sb, pixel, topLeft + new Vector2(size.X - t, t), new Vector2(t, MathF.Max(0f, size.Y - 2f * t)), color, null);
        }

        /// <summary>
        /// Draws the widget overlays of <paramref name="child"/> (progress
        /// fill, slider fill, toggle check visual, scrollbar thumb) after the
        /// canvas's sprite/label pass drew the child's own presentation.
        /// Dispatched by concrete type: the canvas render loop cannot look
        /// components up by interface (GameObject.GetComponent<T> is
        /// constrained to GameComponent).
        /// </summary>
        public static void DrawWidgetOverlays(UIElementComponent child, SpriteBatch sb,
            TransformComponent transform, Vector2 drawPosition, in UICanvasScreenLayout layout, Rectangle? clip,
            UICanvasComponent? canvas = null)
        {
            switch(child)
            {
                case UITextFieldComponent textField:
                    if(canvas != null)
                        textField.DrawOverlay(sb, transform, drawPosition, layout, clip, canvas);
                    break;

                case UIProgressBarComponent progressBar:
                    progressBar.DrawOverlay(sb, transform, drawPosition, layout, clip);
                    break;

                case UISliderComponent slider:
                    slider.DrawOverlay(sb, transform, drawPosition, layout, clip);
                    break;

                case UIToggleComponent toggle:
                    toggle.DrawOverlay(sb, transform, drawPosition, layout, clip);
                    break;

                case UIScrollViewComponent scrollView:
                    scrollView.DrawOverlay(sb, transform, drawPosition, layout, clip);
                    break;

                case UIDropdownComponent dropdown:
                    dropdown.DrawOverlay(sb, transform, drawPosition, layout, clip, canvas);
                    break;

                case UIWindowComponent window:
                    window.DrawOverlay(sb, transform, drawPosition, layout, clip, canvas);
                    break;
            }
        }
    }
}
