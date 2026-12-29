using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// doc 35 sec. 3.2: how an authored design resolution maps onto the live
    /// viewport. <c>None</c> (the default) keeps the legacy behavior exactly:
    /// the canvas auto-sizes to viewport/4 and no scale/offset is applied, so
    /// existing scenes render identically unless they opt in.
    /// </summary>
    public enum UIAspectMode
    {
        /// <summary>Legacy behavior: no reference resolution, scale 1.</summary>
        None,
        /// <summary>Uniform scale = min(ratio), letterboxed inside the safe rect.</summary>
        Fit,
        /// <summary>Uniform scale = max(ratio), cropped/expanded past the safe rect.</summary>
        Fill,
        /// <summary>Non-uniform scale that stretches the design rect onto the whole safe rect.</summary>
        Stretch,
        /// <summary>Uniform scale = min(ratio), no letterbox: the canvas area grows past the design rect on the shorter axis (anchored corners still reach the screen edges).</summary>
        Expand
    }

    /// <summary>
    /// doc 35 sec. 3.2: which point of the canvas's screen rect an element's
    /// pivot is pinned to. <c>None</c> (the default) keeps authored positions
    /// relative to the canvas top-left exactly as before.
    /// </summary>
    public enum UIAnchorMode
    {
        None,
        TopLeft, TopCenter, TopRight,
        MiddleLeft, Center, MiddleRight,
        BottomLeft, BottomCenter, BottomRight
    }

    /// <summary>
    /// The per-canvas mapping from authored canvas-local coordinates to screen
    /// pixels, computed once per frame and shared by the render pass
    /// (UICanvasComponent.Render) and the hit-test pass (UIInputSystem) so the
    /// two can never drift. <see cref="Legacy"/> reproduces the pre-3.2 math
    /// bit-for-bit (scale 1, no offset, no anchoring of any element authored
    /// with <see cref="UIAnchorMode.None"/>).
    /// </summary>
    public struct UICanvasScreenLayout
    {
        /// <summary>True when an authored design resolution + aspect mode is engaged.</summary>
        public bool Active;

        /// <summary>Authored -> screen pixel scale (per axis; uniform except for Stretch).</summary>
        public Vector2 Scale;

        /// <summary>Letterbox offset in screen pixels (top-left of the scaled design rect).</summary>
        public Vector2 Offset;

        /// <summary>The usable screen rect (viewport shrunk by safe-area insets when enabled) in screen pixels. Anchor points are computed on it.</summary>
        public Rectangle ScreenRect;

        public static UICanvasScreenLayout Legacy(Rectangle viewportBounds) => new UICanvasScreenLayout
        {
            Active = false,
            Scale = Vector2.One,
            Offset = Vector2.Zero,
            ScreenRect = viewportBounds
        };
    }

    /// <summary>
    /// Shared math for the responsive canvas path (doc 35 sec. 3.2): reference
    /// resolution scaling, aspect handling, safe area, and anchors. The render
    /// pass and the input/hit-test pass both route through these methods.
    /// </summary>
    public static class UICanvasLayoutMath
    {
        /// <summary>Clamp for authored safe-area fractions so the usable rect can never invert.</summary>
        private const float MaxSafeAreaFraction = 0.45f;

        /// <summary>
        /// Computes the canvas's screen layout for this frame. When
        /// <paramref name="screenSpace"/> is false (editor preview / world
        /// space) the legacy identity mapping is returned so the editor and
        /// world-space canvases are untouched.
        /// </summary>
        public static UICanvasScreenLayout ComputeLayout(UICanvasComponent canvas, Viewport viewport, bool screenSpace)
        {
            var bounds = viewport.Bounds;
            if(!screenSpace || canvas == null)
                return UICanvasScreenLayout.Legacy(bounds);

            Rectangle safeRect = ComputeSafeRect(canvas, bounds);

            if(canvas.AspectMode == UIAspectMode.None ||
               canvas.DesignResolutionX <= 0f || canvas.DesignResolutionY <= 0f)
            {
                // Legacy sizing (viewport/4 is applied by the render pass); the
                // safe rect still exists so authored anchors can work without
                // a reference resolution.
                return UICanvasScreenLayout.Legacy(safeRect);
            }

            float designW = canvas.DesignResolutionX;
            float designH = canvas.DesignResolutionY;
            float rectW = safeRect.Width;
            float rectH = safeRect.Height;

            Vector2 scale;
            // Default offset: the safe rect origin (also the correct value for
            // Stretch/Expand; Fit/Fill recompute a centered offset below).
            Vector2 offset = new Vector2(safeRect.X, safeRect.Y);
            bool letterbox = false;

            switch(canvas.AspectMode)
            {
                case UIAspectMode.Fit:
                    scale = Vector2.One * MathF.Min(rectW / designW, rectH / designH);
                    letterbox = true;
                    break;
                case UIAspectMode.Fill:
                    scale = Vector2.One * MathF.Max(rectW / designW, rectH / designH);
                    letterbox = true;
                    break;
                case UIAspectMode.Stretch:
                    scale = new Vector2(rectW / designW, rectH / designH);
                    break;
                case UIAspectMode.Expand:
                    scale = Vector2.One * MathF.Min(rectW / designW, rectH / designH);
                    break;
                default:
                    return UICanvasScreenLayout.Legacy(safeRect);
            }

            // Pixel-perfect option (doc 35 sec. 3.2): floor to whole integers
            // so pixel-art templates keep crisp texel mapping. Never below 1.
            if(canvas.PixelPerfect)
            {
                scale = new Vector2(
                    MathF.Max(1f, MathF.Floor(scale.X)),
                    MathF.Max(1f, MathF.Floor(scale.Y)));
            }

            if(letterbox)
            {
                offset = new Vector2(
                    safeRect.X + (rectW - designW * scale.X) * 0.5f,
                    safeRect.Y + (rectH - designH * scale.Y) * 0.5f);
            }

            return new UICanvasScreenLayout
            {
                Active = true,
                Scale = scale,
                Offset = offset,
                ScreenRect = safeRect
            };
        }

        /// <summary>The usable screen rect: the viewport shrunk by the canvas's authored safe-area fractions (doc 35 sec. 3.2).</summary>
        public static Rectangle ComputeSafeRect(UICanvasComponent canvas, Rectangle viewportBounds)
        {
            if(canvas == null || !canvas.SafeAreaEnabled)
                return viewportBounds;

            float left = Math.Clamp(canvas.SafeAreaLeft, 0f, MaxSafeAreaFraction);
            float top = Math.Clamp(canvas.SafeAreaTop, 0f, MaxSafeAreaFraction);
            float right = Math.Clamp(canvas.SafeAreaRight, 0f, MaxSafeAreaFraction);
            float bottom = Math.Clamp(canvas.SafeAreaBottom, 0f, MaxSafeAreaFraction);

            int x = viewportBounds.X + (int)(viewportBounds.Width * left);
            int y = viewportBounds.Y + (int)(viewportBounds.Height * top);
            int w = viewportBounds.Width - (int)(viewportBounds.Width * (left + right));
            int h = viewportBounds.Height - (int)(viewportBounds.Height * (top + bottom));
            if(w <= 0 || h <= 0)
                return viewportBounds;

            return new Rectangle(x, y, w, h);
        }

        /// <summary>The anchor point on <paramref name="rect"/> for <paramref name="anchor"/>.</summary>
        public static Vector2 GetAnchorPoint(Rectangle rect, UIAnchorMode anchor)
        {
            float x = anchor switch
            {
                UIAnchorMode.TopLeft or UIAnchorMode.MiddleLeft or UIAnchorMode.BottomLeft => rect.X,
                UIAnchorMode.TopCenter or UIAnchorMode.Center or UIAnchorMode.BottomCenter => rect.X + rect.Width * 0.5f,
                UIAnchorMode.TopRight or UIAnchorMode.MiddleRight or UIAnchorMode.BottomRight => rect.Right,
                _ => rect.X
            };

            float y = anchor switch
            {
                UIAnchorMode.TopLeft or UIAnchorMode.TopCenter or UIAnchorMode.TopRight => rect.Y,
                UIAnchorMode.MiddleLeft or UIAnchorMode.Center or UIAnchorMode.MiddleRight => rect.Y + rect.Height * 0.5f,
                UIAnchorMode.BottomLeft or UIAnchorMode.BottomCenter or UIAnchorMode.BottomRight => rect.Bottom,
                _ => rect.Y
            };

            return new Vector2(x, y);
        }

        /// <summary>
        /// The draw/pivot position of a UI element in the same space the mouse
        /// is tested in (canvas-local screen space for a screen-space canvas).
        /// Legacy path (no authored scaling, <see cref="UIAnchorMode.None"/>):
        /// <c>WorldPosition - canvasWorldPos</c> exactly as before 3.2.
        /// </summary>
        public static Vector2 GetElementDrawPosition(UIElementComponent element, TransformComponent transform,
            Vector2 canvasWorldPos, in UICanvasScreenLayout layout)
        {
            if(element != null && HasStretch(element))
            {
                ResolveElementGeometry(element, transform, canvasWorldPos, layout,
                    out var stretchedDrawPosition, out _, out _);
                return stretchedDrawPosition;
            }

            return GetBaseElementDrawPosition(element, transform, canvasWorldPos, layout);
        }

        private static Vector2 GetBaseElementDrawPosition(UIElementComponent? element, TransformComponent transform,
            Vector2 canvasWorldPos, in UICanvasScreenLayout layout)
        {
            Vector2 authored = transform.WorldPosition - canvasWorldPos;

            if(element != null && element.AnchorMode != UIAnchorMode.None)
            {
                // Anchored (doc 35 sec. 3.2): the element's pivot sits at the
                // anchor point plus the authored canvas-local offset, scaled.
                // The whole subtree moves rigidly with it.
                return GetAnchorPoint(layout.ScreenRect, element.AnchorMode) + authored * layout.Scale;
            }

            if(!layout.Active)
                return authored;

            return authored * layout.Scale + layout.Offset;
        }

        /// <summary>True when the element has stretch-anchored sizing authored on at least one axis.</summary>
        public static bool HasStretch(UIElementComponent? element)
            => element != null && (element.StretchHorizontal || element.StretchVertical);

        /// <summary>Origin fraction (0..1 per axis) for the transform's authored Origin.</summary>
        public static Vector2 GetOriginFraction(TransformComponent transform)
        {
            float x = transform.Origin switch
            {
                TransformComponent.TransformOrigin.TopRight or TransformComponent.TransformOrigin.MiddleRight or TransformComponent.TransformOrigin.BottomRight => 1f,
                TransformComponent.TransformOrigin.Top or TransformComponent.TransformOrigin.Center or TransformComponent.TransformOrigin.Bottom => 0.5f,
                _ => 0f
            };
            float y = transform.Origin switch
            {
                TransformComponent.TransformOrigin.MiddleLeft or TransformComponent.TransformOrigin.Center or TransformComponent.TransformOrigin.MiddleRight => 0.5f,
                TransformComponent.TransformOrigin.BottomLeft or TransformComponent.TransformOrigin.Bottom or TransformComponent.TransformOrigin.BottomRight => 1f,
                _ => 0f
            };
            return new Vector2(x, y);
        }

        /// <summary>
        /// Origin vector (matching TransformComponent.OriginVector semantics)
        /// computed from an effective element size rather than the authored
        /// Transform.Size. For unstretched elements the effective size equals
        /// Transform.Size, so this returns OriginVector exactly.
        /// </summary>
        public static Vector2 GetOriginVectorForSize(TransformComponent transform, Vector2 size)
            => GetOriginFraction(transform) * size * transform.Scale;

        private const int MaxParentResolveDepth = 64;

        private static void GetCanvasScreenRect(in UICanvasScreenLayout layout, out Vector2 topLeft, out Vector2 size)
        {
            topLeft = new Vector2(layout.ScreenRect.X, layout.ScreenRect.Y);
            size = new Vector2(layout.ScreenRect.Width, layout.ScreenRect.Height);
        }

        private static void ResolveParentRect(UIElementComponent element, Vector2 canvasWorldPos,
            in UICanvasScreenLayout layout, int depth, out Vector2 parentTopLeft, out Vector2 parentSize)
        {
            if(depth >= MaxParentResolveDepth)
            {
                GetCanvasScreenRect(layout, out parentTopLeft, out parentSize);
                return;
            }

            var parentGo = element.gameObject?.Parent;
            while(parentGo != null)
            {
                var uiParent = parentGo.GetComponent<UIElementComponent>();
                if(uiParent is UICanvasComponent)
                {
                    GetCanvasScreenRect(layout, out parentTopLeft, out parentSize);
                    return;
                }

                if(uiParent != null)
                {
                    var parentTransform = parentGo.GetComponent<TransformComponent>();
                    if(parentTransform != null)
                    {
                        ResolveElementGeometryCore(uiParent, parentTransform, canvasWorldPos, layout, depth + 1,
                            out _, out parentTopLeft, out parentSize);
                        return;
                    }
                }

                parentGo = parentGo.Parent;
            }

            GetCanvasScreenRect(layout, out parentTopLeft, out parentSize);
        }

        /// <summary>
        /// Resolves an element's full screen-space geometry, honoring
        /// stretch-anchored sizing relative to its parent rect (the canvas
        /// screen rect for top-level elements, or the nearest UI parent's
        /// resolved rect). Unstretched elements return exactly the legacy
        /// draw-position / Size * Scale results.
        /// </summary>
        public static void ResolveElementGeometry(UIElementComponent? element, TransformComponent transform,
            Vector2 canvasWorldPos, in UICanvasScreenLayout layout,
            out Vector2 drawPosition, out Vector2 topLeft, out Vector2 size)
        {
            ResolveElementGeometryCore(element, transform, canvasWorldPos, layout, 0,
                out drawPosition, out topLeft, out size);
        }

        private static void ResolveElementGeometryCore(UIElementComponent? element, TransformComponent transform,
            Vector2 canvasWorldPos, in UICanvasScreenLayout layout, int depth,
            out Vector2 drawPosition, out Vector2 topLeft, out Vector2 size)
        {
            drawPosition = GetBaseElementDrawPosition(element, transform, canvasWorldPos, layout);
            Vector2 originFraction = GetOriginFraction(transform);
            size = new Vector2(
                transform.SizeX * transform.ScaleX * layout.Scale.X,
                transform.SizeY * transform.ScaleY * layout.Scale.Y);
            topLeft = drawPosition - originFraction * size;

            if(!HasStretch(element))
                return;

            ResolveParentRect(element!, canvasWorldPos, layout, depth, out var parentTopLeft, out var parentSize);

            if(element!.StretchHorizontal)
            {
                float left = parentTopLeft.X + element.StretchMarginLeft * layout.Scale.X;
                float right = parentTopLeft.X + parentSize.X - element.StretchMarginRight * layout.Scale.X;
                float width = MathF.Max(0f, right - left);
                topLeft.X = left;
                size.X = width;
                drawPosition.X = left + originFraction.X * width;
            }

            if(element.StretchVertical)
            {
                float top = parentTopLeft.Y + element.StretchMarginTop * layout.Scale.Y;
                float bottom = parentTopLeft.Y + parentSize.Y - element.StretchMarginBottom * layout.Scale.Y;
                float height = MathF.Max(0f, bottom - top);
                topLeft.Y = top;
                size.Y = height;
                drawPosition.Y = top + originFraction.Y * height;
            }
        }

        /// <summary>
        /// Resolves an element's full geometry including stretch-anchored
        /// sizing. Prefer this over <see cref="GetElementDrawPosition"/> +
        /// <see cref="GetElementRect(TransformComponent, Vector2, in UICanvasScreenLayout, out Vector2, out Vector2)"/>
        /// in render/hit-test paths so stretched elements report their real
        /// rect and pivot.
        /// </summary>
        public static void GetElementRect(UIElementComponent? element, TransformComponent transform,
            Vector2 drawPosition, Vector2 canvasWorldPos, in UICanvasScreenLayout layout,
            out Vector2 topLeft, out Vector2 size)
        {
            if(!HasStretch(element))
            {
                GetElementRect(transform, drawPosition, layout, out topLeft, out size);
                return;
            }

            ResolveElementGeometry(element, transform, canvasWorldPos, layout, out _, out topLeft, out size);
        }

        /// <summary>
        /// Top-left and scaled size of an element's rect (hit-test and
        /// nine-slice destination). Mirrors the render math: the pivot is
        /// <paramref name="drawPosition"/>, the origin offset and the element
        /// size both scale with the canvas layout scale.
        /// </summary>
        public static void GetElementRect(TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, out Vector2 topLeft, out Vector2 size)
        {
            topLeft = drawPosition - transform.OriginVector * layout.Scale;
            size = new Vector2(
                transform.SizeX * transform.ScaleX * layout.Scale.X,
                transform.SizeY * transform.ScaleY * layout.Scale.Y);
        }

        /// <summary>Point-in-rect test using <see cref="GetElementRect"/> semantics.</summary>
        public static bool IsInsideRect(TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, Vector2 point)
        {
            GetElementRect(transform, drawPosition, layout, out var topLeft, out var size);
            return point.X >= topLeft.X && point.X <= topLeft.X + size.X &&
                   point.Y >= topLeft.Y && point.Y <= topLeft.Y + size.Y;
        }

        /// <summary>
        /// Inverse of the canvas-local mapping: converts a screen-space target
        /// pivot position back to authored canvas-local coordinates (used by
        /// the drag path, which writes transforms in authored space).
        /// </summary>
        public static Vector2 ScreenToAuthored(Vector2 screenPos, in UICanvasScreenLayout layout)
        {
            if(!layout.Active)
                return screenPos;
            return (screenPos - layout.Offset) / layout.Scale;
        }

        /// <summary>
        /// Label text scale (doc 35 sec. 3.2): the authored TextSize relative
        /// to a base size. Legacy base is the canvas's TextScaleBase (default
        /// 48, the historical hardcoded value -- existing scenes render
        /// identically); with <paramref name="relativeToFont"/> the base is
        /// the loaded font's own line height, removing the hardcoded
        /// assumption for authored canvases.
        /// </summary>
        public static float ComputeTextScale(float textSize, float textScaleBase, bool relativeToFont, float fontLineSpacing)
        {
            float baseFontSize = relativeToFont
                ? MathF.Max(1f, fontLineSpacing)
                : MathF.Max(1f, textScaleBase);
            return textSize / baseFontSize;
        }
    }
}
