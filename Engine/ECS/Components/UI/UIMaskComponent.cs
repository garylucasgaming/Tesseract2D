using System;
using Microsoft.Xna.Framework;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Rectangular UI clip mask: clips every UI descendant beneath it (up to
    /// the owning canvas) to the mask element's own resolved screen rect.
    /// Clipping is intersectional for nested masks and follows the existing
    /// scroll-view model: sprites crop their source rect, labels cull outside
    /// the rect, and widget overlays/text-field caret/selection crop through
    /// <see cref="UIWidgetRendering.DrawRect"/>. The component is inert when
    /// absent: <see cref="ComputeClipRect"/> returns null and nothing changes.
    /// </summary>
    public class UIMaskComponent : UIElementComponent
    {
        public UIMaskComponent()
        {
            // Masks are structural: they draw nothing and must not steal
            // pointer input from controls underneath.
            RaycastTarget = false;
        }

        /// <summary>
        /// Intersection of all active ancestor mask rects affecting
        /// <paramref name="element"/>, in screen pixels for the current frame's
        /// layout. Null when no mask is authored on the element's chain (the
        /// inert default). An empty rect means the element is fully clipped.
        /// </summary>
        public static Rectangle? ComputeClipRect(UIElementComponent element, Vector2 canvasWorldPos,
            in UICanvasScreenLayout layout)
        {
            if(element?.gameObject == null)
                return null;

            Rectangle? clip = null;
            var node = element.gameObject.Parent;
            while(node != null)
            {
                var mask = node.GetComponent<UIMaskComponent>();
                if(mask != null && mask.IsActive)
                {
                    var maskRect = ComputeMaskRect(mask, canvasWorldPos, layout);
                    clip = clip.HasValue ? Rectangle.Intersect(clip.Value, maskRect) : maskRect;
                }

                if(node.HasComponent<UICanvasComponent>())
                    break;
                node = node.Parent;
            }

            return clip;
        }

        /// <summary>
        /// The mask's own rect (screen pixels) through the same layout math
        /// as the render/hit-test passes, shifted by any owning scroll view's
        /// content offset so a mask inside scrolled content moves with it.
        /// </summary>
        public static Rectangle ComputeMaskRect(UIMaskComponent mask, Vector2 canvasWorldPos,
            in UICanvasScreenLayout layout)
        {
            var transform = mask.gameObject?.GetComponent<TransformComponent>();
            if(transform == null)
                return Rectangle.Empty;

            var drawPosition = UICanvasLayoutMath.GetElementDrawPosition(mask, transform, canvasWorldPos, layout);
            var scrollOwner = UIScrollViewComponent.FindOwner(mask);
            if(scrollOwner != null)
                drawPosition -= UIScrollViewComponent.GetContentOffset(scrollOwner, layout);

            UICanvasLayoutMath.GetElementRect(transform, drawPosition, layout, out var topLeft, out var size);

            int x = (int)MathF.Floor(topLeft.X);
            int y = (int)MathF.Floor(topLeft.Y);
            return new Rectangle(x, y,
                Math.Max(0, (int)MathF.Ceiling(topLeft.X + size.X) - x),
                Math.Max(0, (int)MathF.Ceiling(topLeft.Y + size.Y) - y));
        }
    }
}
