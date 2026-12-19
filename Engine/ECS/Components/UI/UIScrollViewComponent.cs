using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.ComponentModel;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Doc 35 sec. 3.5: minimal vertical scroll view. The element's own rect
    /// is the viewport; its UI descendants are the content, drawn shifted up
    /// by <see cref="ScrollY"/> and clipped to the viewport. The shared offset
    /// is applied by BOTH the canvas render pass and the UIInputSystem
    /// hit-test, so clicks land on scrolled content.
    ///
    /// Clipping is implemented without scissor rects: sprites crop their
    /// source rect to the visible slice (axis-aligned, unrotated, top-left
    /// origin sprites -- the standard UI case), labels cull per line, and
    /// widget fills crop through <see cref="UIWidgetRendering.DrawRect"/>.
    /// Nine-slice and rotated/center-origin sprites draw unclipped when they
    /// intersect. NOTE: the engine has no general scissor-clipped UI draw
    /// path (scissor rects are only used by the private tile-map and lighting
    /// batches); if that changes, this manual crop can move there.
    /// </summary>
    public class UIScrollViewComponent : UIElementComponent
    {
        private float _scrollY;

        /// <summary>How much of the content is scrolled down (0..MaxScroll, authored px). Runtime state.</summary>
        [Browsable(false)]
        [Ignore]
        public float ScrollY => _scrollY;

        public bool ShowScrollbar { get; set; } = true;

        /// <summary>Authored px one mouse-wheel notch scrolls.</summary>
        public float WheelScrollAmount { get; set; } = 48f;

        public float ScrollbarWidth { get; set; } = 4f;

        public Vector3 ScrollbarColor { get; set; } = new Vector3(255f, 255f, 255f);

        /// <summary>
        /// The scrollable range: the content's bottom edge (authored local
        /// units, from all UI descendants) minus the viewport height, at least
        /// 0. Computed on demand; scroll views own a handful of children.
        /// </summary>
        public float MaxScroll
        {
            get
            {
                var transform = gameObject?.GetComponent<TransformComponent>();
                if(transform == null || gameObject == null)
                    return 0f;

                Vector2 scrollWorld = transform.WorldPosition;
                float viewportHeight = transform.SizeY * transform.ScaleY;
                float contentBottom = viewportHeight;

                foreach(var descendant in gameObject.GetAllChildren())
                {
                    if(descendant == null)
                        continue;

                    var childTransform = descendant.GetComponent<TransformComponent>();
                    if(descendant.GetComponent<UIElementComponent>() == null || childTransform == null)
                        continue;

                    float localTop = (childTransform.WorldPosition - scrollWorld).Y - childTransform.GetOriginOffsetUnscaled().Y;
                    contentBottom = MathF.Max(contentBottom, localTop + childTransform.SizeY * childTransform.ScaleY);
                }

                return MathF.Max(0f, contentBottom - viewportHeight);
            }
        }

        /// <summary>Sets the scroll offset, clamped into [0, <see cref="MaxScroll"/>].</summary>
        public void ScrollTo(float y)
        {
            _scrollY = Math.Clamp(y, 0f, MaxScroll);
        }

        /// <summary>Scrolls by <paramref name="delta"/>, clamped into range.</summary>
        public void ScrollBy(float delta) => ScrollTo(_scrollY + delta);

        public void DrawOverlay(SpriteBatch sb, TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, Rectangle? clip)
        {
            if(!ShowScrollbar)
                return;

            float max = MaxScroll;
            if(max <= 0f)
                return;

            UICanvasLayoutMath.GetElementRect(transform, drawPosition, layout, out var topLeft, out var size);

            float width = Math.Clamp(ScrollbarWidth, 1f, 64f);
            float trackHeight = size.Y;
            float thumbHeight = MathF.Max(8f, trackHeight * trackHeight / (trackHeight + max));
            float thumbY = topLeft.Y + (_scrollY / max) * (trackHeight - thumbHeight);

            var pixel = UIWidgetRendering.GetWhitePixel(sb.GraphicsDevice);
            UIWidgetRendering.DrawRect(sb, pixel,
                new Vector2(topLeft.X + size.X - width, thumbY), new Vector2(width, thumbHeight),
                SpriteColor.FromRgb255(ScrollbarColor), clip);
        }

        // --- shared geometry (render + hit-test) --------------------------------

        /// <summary>
        /// The scroll view owning <paramref name="element"/>, if any: the
        /// nearest <see cref="UIScrollViewComponent"/> ancestor up to the
        /// owning canvas. Null (cheap walk) for every element outside a
        /// scroll view.
        /// </summary>
        public static UIScrollViewComponent? FindOwner(UIElementComponent element)
        {
            var node = element.gameObject?.Parent;
            while(node != null)
            {
                var scroll = node.GetComponent<UIScrollViewComponent>();
                if(scroll != null)
                    return scroll;

                if(node.HasComponent<UICanvasComponent>())
                    return null;

                node = node.Parent;
            }

            return null;
        }

        /// <summary>The content shift in screen pixels for this frame's layout (authored offset scaled).</summary>
        public static Vector2 GetContentOffset(UIScrollViewComponent owner, in UICanvasScreenLayout layout)
            => new Vector2(0f, owner.ScrollY * layout.Scale.Y);

        /// <summary>
        /// The viewport rect (screen pixels) of <paramref name="owner"/>'s own
        /// element, through the same layout math as the render/hit-test passes.
        /// </summary>
        public static Rectangle ComputeClipRect(UIScrollViewComponent owner, Vector2 canvasWorldPos,
            in UICanvasScreenLayout layout)
        {
            var transform = owner.gameObject?.GetComponent<TransformComponent>();
            if(transform == null)
                return Rectangle.Empty;

            var drawPosition = UICanvasLayoutMath.GetElementDrawPosition(owner, transform, canvasWorldPos, layout);
            UICanvasLayoutMath.GetElementRect(transform, drawPosition, layout, out var topLeft, out var size);

            int x = (int)MathF.Floor(topLeft.X);
            int y = (int)MathF.Floor(topLeft.Y);
            return new Rectangle(x, y,
                Math.Max(0, (int)MathF.Ceiling(topLeft.X + size.X) - x),
                Math.Max(0, (int)MathF.Ceiling(topLeft.Y + size.Y) - y));
        }

        /// <summary>Result flags of <see cref="CropSpriteToClip"/>.</summary>
        public enum UISpriteCropResult
        {
            /// <summary>The sprite lies fully outside the viewport; skip the draw.</summary>
            Skip,
            /// <summary>The visible slice was computed into the out params.</summary>
            Cropped,
            /// <summary>Crop is unsupported for this sprite; draw unclipped at the (already offset) position.</summary>
            DrawUnclipped
        }

        /// <summary>
        /// Crops a sprite draw to the visible slice of <paramref name="clip"/>:
        /// the pivot becomes the visible slice's top-left and the source rect
        /// is cut proportionally, so the drawn destination is exactly the
        /// intersect (the caller keeps its original scale, which was derived
        /// from the full source). Exact for axis-aligned, unrotated sprites
        /// with a top-left origin; unsupported cases report
        /// <see cref="UISpriteCropResult.DrawUnclipped"/> with the original
        /// values when they intersect.
        /// </summary>
        public static UISpriteCropResult CropSpriteToClip(TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, Rectangle clip, Rectangle? sourceRectangle, int textureWidth, int textureHeight,
            out Vector2 newDrawPosition, out Rectangle? newSourceRectangle)
        {
            newDrawPosition = drawPosition;
            newSourceRectangle = sourceRectangle;

            UICanvasLayoutMath.GetElementRect(transform, drawPosition, layout, out var rectTopLeft, out var rectSize);

            int destX = (int)MathF.Floor(rectTopLeft.X);
            int destY = (int)MathF.Floor(rectTopLeft.Y);
            int destW = (int)MathF.Ceiling(rectTopLeft.X + rectSize.X) - destX;
            int destH = (int)MathF.Ceiling(rectTopLeft.Y + rectSize.Y) - destY;
            var dest = new Rectangle(destX, destY, Math.Max(0, destW), Math.Max(0, destH));

            var visible = Rectangle.Intersect(dest, clip);
            if(visible.Width <= 0 || visible.Height <= 0)
                return UISpriteCropResult.Skip;

            bool unsupported = transform.Rotation != 0f
                || transform.GetOriginOffsetUnscaled() != Vector2.Zero
                || dest.Width <= 0 || dest.Height <= 0;

            if(unsupported)
                return UISpriteCropResult.DrawUnclipped;

            var src = sourceRectangle ?? new Rectangle(0, 0, textureWidth, textureHeight);
            float u0 = (visible.X - dest.X) / (float)dest.Width;
            float v0 = (visible.Y - dest.Y) / (float)dest.Height;
            float u1 = (visible.Right - dest.X) / (float)dest.Width;
            float v1 = (visible.Bottom - dest.Y) / (float)dest.Height;

            newSourceRectangle = new Rectangle(
                src.X + (int)(src.Width * u0),
                src.Y + (int)(src.Height * v0),
                Math.Max(1, (int)(src.Width * (u1 - u0))),
                Math.Max(1, (int)(src.Height * (v1 - v0))));

            newDrawPosition = new Vector2(visible.X, visible.Y);
            return UISpriteCropResult.Cropped;
        }
    }
}
