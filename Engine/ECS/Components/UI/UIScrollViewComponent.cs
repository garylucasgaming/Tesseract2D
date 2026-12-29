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
        private float _scrollX;
        private float _scrollVelocityX;
        private float _scrollVelocityY;
        private ScrollbarDragAxis _scrollbarDragAxis;
        private float _scrollbarPointerOffset;

        private enum ScrollbarDragAxis
        {
            None,
            Vertical,
            Horizontal
        }

        /// <summary>How much of the content is scrolled down (0..MaxScroll, authored px). Runtime state.</summary>
        [Browsable(false)]
        [Ignore]
        public float ScrollY => _scrollY;

        /// <summary>
        /// How much of the content is scrolled right (0..MaxScrollX, authored
        /// px). Runtime state; always 0 unless horizontal scrolling is used.
        /// </summary>
        [Browsable(false)]
        [Ignore]
        public float ScrollX => _scrollX;

        public bool ShowScrollbar { get; set; } = true;

        /// <summary>
        /// Opt-in horizontal scrolling (default false = legacy vertical-only
        /// behavior). Enables the horizontal wheel path and horizontal thumb.
        /// </summary>
        public bool HorizontalScrollEnabled { get; set; }

        /// <summary>Draw the horizontal thumb when <see cref="HorizontalScrollEnabled"/> and content overflows.</summary>
        public bool ShowHorizontalScrollbar { get; set; } = true;

        /// <summary>
        /// Opt-in scroll physics (default false = legacy immediate, hard-clamped
        /// scrolling). When true, wheel input carries inertia and can overscroll
        /// past either bound with resistance before springing back. Both axes
        /// participate; the horizontal input path still requires
        /// <see cref="HorizontalScrollEnabled"/>.
        /// </summary>
        public bool ScrollPhysicsEnabled { get; set; }

        /// <summary>Exponential inertia damping rate (1/s): higher stops faster. 0 = no decay until bounds.</summary>
        public float ScrollInertiaDamping { get; set; } = 8f;

        /// <summary>Inertia stops once speed falls below this authored px/s threshold.</summary>
        public float ScrollMinInertiaSpeed { get; set; } = 8f;

        /// <summary>Maximum speed (authored px/s) an inertia impulse or wheel flick can apply.</summary>
        public float ScrollMaxSpeed { get; set; } = 2500f;

        /// <summary>Fraction (0..1) of input applied while pushing past a scroll bound (rubber-band resistance).</summary>
        public float ElasticOverscrollResistance { get; set; } = 0.35f;

        /// <summary>Maximum distance (authored px) the view may rubber-band past either bound.</summary>
        public float ElasticOverscrollMax { get; set; } = 96f;

        /// <summary>Exponential return rate (1/s) pulling an overscrolled view back to its bound.</summary>
        public float ElasticReturnRate { get; set; } = 14f;

        /// <summary>Current inertia velocity in authored px/s (runtime state).</summary>
        [Browsable(false)]
        [Ignore]
        public Vector2 ScrollVelocity => new Vector2(_scrollVelocityX, _scrollVelocityY);

        /// <summary>Authored px one mouse-wheel notch scrolls.</summary>
        public float WheelScrollAmount { get; set; } = 48f;

        public float ScrollbarWidth { get; set; } = 4f;

        /// <summary>Minimum thumb length in screen pixels (vertical or horizontal).</summary>
        public float ScrollbarMinThumbSize { get; set; } = 8f;

        /// <summary>Whether pressing a scrollbar track/thumb starts a drag.</summary>
        public bool ScrollbarDraggable { get; set; } = true;

        /// <summary>Draw a track behind the thumb (default false = legacy inert).</summary>
        public bool ShowScrollbarTrack { get; set; }

        /// <summary>Track color (0-255 RGBA).</summary>
        public Vector4 ScrollbarTrackColor { get; set; } = new Vector4(255f, 255f, 255f, 96f);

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

        /// <summary>
        /// Horizontal scrollable range: content's right edge (authored local
        /// units, from all UI descendants) minus the viewport width, at least 0.
        /// </summary>
        public float MaxScrollX
        {
            get
            {
                var transform = gameObject?.GetComponent<TransformComponent>();
                if(transform == null || gameObject == null)
                    return 0f;

                Vector2 scrollWorld = transform.WorldPosition;
                float viewportWidth = transform.SizeX * transform.ScaleX;
                float contentRight = viewportWidth;

                foreach(var descendant in gameObject.GetAllChildren())
                {
                    if(descendant == null)
                        continue;

                    var childTransform = descendant.GetComponent<TransformComponent>();
                    if(descendant.GetComponent<UIElementComponent>() == null || childTransform == null)
                        continue;

                    float localLeft = (childTransform.WorldPosition - scrollWorld).X - childTransform.GetOriginOffsetUnscaled().X;
                    contentRight = MathF.Max(contentRight, localLeft + childTransform.SizeX * childTransform.ScaleX);
                }

                return MathF.Max(0f, contentRight - viewportWidth);
            }
        }

        /// <summary>Sets the scroll offset, clamped into [0, <see cref="MaxScroll"/>].</summary>
        public void ScrollTo(float y)
        {
            _scrollY = Math.Clamp(y, 0f, MaxScroll);
            _scrollVelocityY = 0f;
        }

        /// <summary>Sets both scroll offsets, each clamped into its own range.</summary>
        public void ScrollTo(float x, float y)
        {
            ScrollToX(x);
            ScrollTo(y);
        }

        /// <summary>Sets the horizontal scroll offset, clamped into [0, <see cref="MaxScrollX"/>].</summary>
        public void ScrollToX(float x)
        {
            _scrollX = Math.Clamp(x, 0f, MaxScrollX);
            _scrollVelocityX = 0f;
        }

        /// <summary>Scrolls vertically by <paramref name="delta"/>, clamped into range.</summary>
        public void ScrollBy(float delta) => ScrollTo(_scrollY + delta);

        /// <summary>Scrolls by a horizontal/vertical delta, each clamped into range.</summary>
        public void ScrollBy(float deltaX, float deltaY)
        {
            ScrollByX(deltaX);
            ScrollBy(deltaY);
        }

        /// <summary>Scrolls horizontally by <paramref name="delta"/>, clamped into range.</summary>
        public void ScrollByX(float delta) => ScrollToX(_scrollX + delta);

        /// <summary>
        /// Applies an inertia velocity (authored px/s, positive = increasing
        /// scroll offset) when <see cref="ScrollPhysicsEnabled"/> is on. Inert
        /// otherwise. The velocity is capped by <see cref="ScrollMaxSpeed"/>.
        /// </summary>
        public void ApplyScrollVelocity(float velocityX, float velocityY)
        {
            if(!ScrollPhysicsEnabled)
                return;

            float maxSpeed = MathF.Max(0f, ScrollMaxSpeed);
            _scrollVelocityX = Math.Clamp(velocityX, -maxSpeed, maxSpeed);
            _scrollVelocityY = Math.Clamp(velocityY, -maxSpeed, maxSpeed);
        }

        /// <summary>Stops any live inertia velocity (overscroll still springs back via the physics tick).</summary>
        public void StopScrollInertia()
        {
            _scrollVelocityX = 0f;
            _scrollVelocityY = 0f;
        }

        /// <summary>
        /// Applies one frame of scroll physics: integrates inertia, decays it,
        /// clamps rubber-band overscroll and springs back toward [0, max] on
        /// both axes. No-op unless <see cref="ScrollPhysicsEnabled"/> is on.
        /// </summary>
        internal void StepScrollPhysics(float deltaTime)
        {
            if(!ScrollPhysicsEnabled || deltaTime <= 0f)
                return;

            if(IsDraggingScrollbar)
            {
                StopScrollInertia();
                return;
            }

            StepScrollAxis(ref _scrollX, ref _scrollVelocityX, MaxScrollX, deltaTime);
            StepScrollAxis(ref _scrollY, ref _scrollVelocityY, MaxScroll, deltaTime);
        }

        private void StepScrollAxis(ref float position, ref float velocity, float max, float deltaTime)
        {
            float boundMax = MathF.Max(0f, max);
            float returnRate = MathF.Max(0f, ElasticReturnRate);

            if(boundMax <= 0f)
            {
                velocity = 0f;
                if(position != 0f)
                {
                    position += (0f - position) * (1f - MathF.Exp(-returnRate * deltaTime));
                    if(MathF.Abs(position) < 0.01f)
                        position = 0f;
                }
                return;
            }

            float damping = MathF.Max(0f, ScrollInertiaDamping);
            float minSpeed = MathF.Max(0f, ScrollMinInertiaSpeed);
            float limit = MathF.Max(0f, ElasticOverscrollMax);

            if(velocity != 0f)
            {
                position += velocity * deltaTime;
                velocity *= MathF.Exp(-damping * deltaTime);
                if(MathF.Abs(velocity) < minSpeed)
                    velocity = 0f;
            }

            position = Math.Clamp(position, -limit, boundMax + limit);

            if(position < 0f)
            {
                if(velocity < 0f)
                    velocity = 0f;
                position += (0f - position) * (1f - MathF.Exp(-returnRate * deltaTime));
                if(MathF.Abs(position) < 0.01f)
                    position = 0f;
            }
            else if(position > boundMax)
            {
                if(velocity > 0f)
                    velocity = 0f;
                position += (boundMax - position) * (1f - MathF.Exp(-returnRate * deltaTime));
                if(MathF.Abs(position - boundMax) < 0.01f)
                    position = boundMax;
            }
        }

        /// <summary>
        /// Wheel input path: legacy clamped scroll when physics is off; with
        /// physics on, applies the delta through rubber-band resistance and
        /// turns this frame's movement into an inertia velocity.
        /// </summary>
        internal void ApplyWheelScroll(float deltaX, float deltaY, float deltaTime)
        {
            if(!ScrollPhysicsEnabled)
            {
                if(deltaX != 0f)
                    ScrollByX(deltaX);
                if(deltaY != 0f)
                    ScrollBy(deltaY);
                return;
            }

            float dt = MathF.Max(deltaTime, 1f / 240f);
            float maxSpeed = MathF.Max(0f, ScrollMaxSpeed);

            if(deltaX != 0f)
            {
                float beforeX = _scrollX;
                _scrollX = ApplyElasticDelta(_scrollX, deltaX, MaxScrollX);
                _scrollVelocityX = Math.Clamp((_scrollX - beforeX) / dt, -maxSpeed, maxSpeed);
            }

            if(deltaY != 0f)
            {
                float beforeY = _scrollY;
                _scrollY = ApplyElasticDelta(_scrollY, deltaY, MaxScroll);
                _scrollVelocityY = Math.Clamp((_scrollY - beforeY) / dt, -maxSpeed, maxSpeed);
            }
        }

        private float ApplyElasticDelta(float current, float delta, float max)
        {
            float boundMax = MathF.Max(0f, max);
            if(boundMax <= 0f)
                return 0f;

            float target = current + delta;
            if(target >= 0f && target <= boundMax)
                return target;

            // Moving back toward the valid range from an overscrolled state is 1:1.
            if(current < 0f && delta > 0f)
                return MathF.Min(0f, current + delta);
            if(current > boundMax && delta < 0f)
                return MathF.Max(boundMax, current + delta);

            float resistance = Math.Clamp(ElasticOverscrollResistance, 0f, 1f);
            float limit = MathF.Max(0f, ElasticOverscrollMax);

            if(target < 0f)
            {
                float negativeOvershoot = current < 0f
                    ? current + delta * resistance
                    : target * resistance;
                return Math.Clamp(negativeOvershoot, -limit, 0f);
            }

            float positiveOvershoot = current > boundMax
                ? current + delta * resistance
                : boundMax + (target - boundMax) * resistance;
            return Math.Clamp(positiveOvershoot, boundMax, boundMax + limit);
        }

        /// <summary>True while a pointer drag on this scroll view's thumb/track is live.</summary>
        [Browsable(false)]
        [Ignore]
        public bool IsDraggingScrollbar => _scrollbarDragAxis != ScrollbarDragAxis.None;

        // --- effective scrollbar configuration (optional UIScrollbarComponent) ---

        private UIScrollbarComponent? ActiveScrollbarConfig
        {
            get
            {
                var config = gameObject?.GetComponent<UIScrollbarComponent>();
                return config != null && config.isEnabled ? config : null;
            }
        }

        private bool VerticalScrollbarAllowed
        {
            get
            {
                if(!ShowScrollbar)
                    return false;
                var config = ActiveScrollbarConfig;
                return config == null || (config.ShowScrollbar && config.ShowsVertical);
            }
        }

        private bool HorizontalScrollbarAllowed
        {
            get
            {
                if(!HorizontalScrollEnabled || !ShowHorizontalScrollbar)
                    return false;
                var config = ActiveScrollbarConfig;
                return config == null || (config.ShowScrollbar && config.ShowsHorizontal);
            }
        }

        private float EffectiveThickness
        {
            get
            {
                var config = ActiveScrollbarConfig;
                return Math.Clamp(config != null ? config.Thickness : ScrollbarWidth, 1f, 64f);
            }
        }

        private float EffectiveMinThumbSize
        {
            get
            {
                var config = ActiveScrollbarConfig;
                return MathF.Max(1f, config != null ? config.MinThumbSize : ScrollbarMinThumbSize);
            }
        }

        private Vector3 EffectiveThumbColor
            => ActiveScrollbarConfig != null ? ActiveScrollbarConfig.ThumbColor : ScrollbarColor;

        private bool EffectiveShowTrack
            => ActiveScrollbarConfig != null ? ActiveScrollbarConfig.ShowTrack : ShowScrollbarTrack;

        private Vector4 EffectiveTrackColor
            => ActiveScrollbarConfig != null ? ActiveScrollbarConfig.TrackColor : ScrollbarTrackColor;

        private bool EffectiveDraggable
            => ScrollbarDraggable && (ActiveScrollbarConfig == null || ActiveScrollbarConfig.Draggable);

        private static bool PointInRect(Vector2 point, float left, float top, float width, float height)
            => width > 0f && height > 0f &&
               point.X >= left && point.X <= left + width &&
               point.Y >= top && point.Y <= top + height;

        private bool ComputeVerticalThumb(Vector2 topLeft, Vector2 size,
            out Vector2 thumbTopLeft, out Vector2 thumbSize, out float trackHeight)
        {
            thumbTopLeft = default;
            thumbSize = default;
            trackHeight = 0f;

            if(!VerticalScrollbarAllowed)
                return false;

            float max = MaxScroll;
            if(max <= 0f)
                return false;

            float thickness = EffectiveThickness;
            bool horizontalShown = IsHorizontalBarVisible();
            trackHeight = MathF.Max(0f, size.Y - (horizontalShown ? thickness : 0f));
            if(trackHeight <= 0f)
                return false;

            float thumbHeight = MathF.Max(EffectiveMinThumbSize, trackHeight * trackHeight / (trackHeight + max));
            thumbHeight = MathF.Min(thumbHeight, trackHeight);
            float scrollFraction = Math.Clamp(_scrollY / max, 0f, 1f);
            float thumbY = topLeft.Y + scrollFraction * (trackHeight - thumbHeight);

            thumbTopLeft = new Vector2(topLeft.X + size.X - thickness, thumbY);
            thumbSize = new Vector2(thickness, thumbHeight);
            return true;
        }

        private bool ComputeHorizontalThumb(Vector2 topLeft, Vector2 size,
            out Vector2 thumbTopLeft, out Vector2 thumbSize, out float trackWidth)
        {
            thumbTopLeft = default;
            thumbSize = default;
            trackWidth = 0f;

            if(!HorizontalScrollbarAllowed)
                return false;

            float max = MaxScrollX;
            if(max <= 0f)
                return false;

            float thickness = EffectiveThickness;
            bool verticalShown = IsVerticalBarVisible();
            trackWidth = MathF.Max(0f, size.X - (verticalShown ? thickness : 0f));
            if(trackWidth <= 0f)
                return false;

            float thumbWidth = MathF.Max(EffectiveMinThumbSize, trackWidth * trackWidth / (trackWidth + max));
            thumbWidth = MathF.Min(thumbWidth, trackWidth);
            float scrollFraction = Math.Clamp(_scrollX / max, 0f, 1f);
            float thumbX = topLeft.X + scrollFraction * (trackWidth - thumbWidth);

            thumbTopLeft = new Vector2(thumbX, topLeft.Y + size.Y - thickness);
            thumbSize = new Vector2(thumbWidth, thickness);
            return true;
        }

        private bool IsVerticalBarVisible()
            => VerticalScrollbarAllowed && MaxScroll > 0f;

        private bool IsHorizontalBarVisible()
            => HorizontalScrollbarAllowed && MaxScrollX > 0f;

        /// <summary>
        /// Computes the vertical thumb rect in screen pixels for an element
        /// whose resolved rect is (<paramref name="topLeft"/>, <paramref name="size"/>).
        /// Returns false when no vertical bar is visible.
        /// </summary>
        public bool TryGetVerticalThumbRect(Vector2 topLeft, Vector2 size, out Rectangle thumbRect)
        {
            thumbRect = default;
            if(!ComputeVerticalThumb(topLeft, size, out var thumbTopLeft, out var thumbSize, out _))
                return false;

            thumbRect = new Rectangle(
                (int)MathF.Floor(thumbTopLeft.X), (int)MathF.Floor(thumbTopLeft.Y),
                Math.Max(1, (int)MathF.Ceiling(thumbSize.X)), Math.Max(1, (int)MathF.Ceiling(thumbSize.Y)));
            return true;
        }

        /// <summary>
        /// Computes the horizontal thumb rect in screen pixels for an element
        /// whose resolved rect is (<paramref name="topLeft"/>, <paramref name="size"/>).
        /// Returns false when no horizontal bar is visible.
        /// </summary>
        public bool TryGetHorizontalThumbRect(Vector2 topLeft, Vector2 size, out Rectangle thumbRect)
        {
            thumbRect = default;
            if(!ComputeHorizontalThumb(topLeft, size, out var thumbTopLeft, out var thumbSize, out _))
                return false;

            thumbRect = new Rectangle(
                (int)MathF.Floor(thumbTopLeft.X), (int)MathF.Floor(thumbTopLeft.Y),
                Math.Max(1, (int)MathF.Ceiling(thumbSize.X)), Math.Max(1, (int)MathF.Ceiling(thumbSize.Y)));
            return true;
        }

        /// <summary>
        /// Starts a scrollbar drag when a pointer press lands on the vertical
        /// or horizontal scrollbar track/thumb. Clicking the track jumps the
        /// thumb under the pointer; pressing the thumb preserves the grab offset.
        /// </summary>
        internal bool BeginScrollbarDrag(Vector2 pointer, Vector2 topLeft, Vector2 size)
        {
            _scrollbarDragAxis = ScrollbarDragAxis.None;
            if(!EffectiveDraggable)
                return false;

            float thickness = EffectiveThickness;

            if(ComputeVerticalThumb(topLeft, size, out var vTopLeft, out var vSize, out var trackHeight))
            {
                float trackLeft = topLeft.X + size.X - thickness;
                if(PointInRect(pointer, trackLeft, topLeft.Y, thickness, trackHeight))
                {
                    _scrollbarDragAxis = ScrollbarDragAxis.Vertical;
                    StopScrollInertia();
                    var thumb = new Rectangle(
                        (int)MathF.Floor(vTopLeft.X), (int)MathF.Floor(vTopLeft.Y),
                        Math.Max(1, (int)MathF.Ceiling(vSize.X)), Math.Max(1, (int)MathF.Ceiling(vSize.Y)));
                    float pointerX = pointer.X;
                    float pointerY = pointer.Y;
                    bool onThumb = pointerX >= thumb.Left && pointerX <= thumb.Right &&
                                   pointerY >= thumb.Top && pointerY <= thumb.Bottom;
                    _scrollbarPointerOffset = onThumb ? pointer.Y - vTopLeft.Y : vSize.Y * 0.5f;
                    if(!onThumb)
                        ApplyScrollbarDrag(pointer, topLeft, size);
                    return true;
                }
            }

            if(ComputeHorizontalThumb(topLeft, size, out var hTopLeft, out var hSize, out var trackWidth))
            {
                float trackTop = topLeft.Y + size.Y - thickness;
                if(PointInRect(pointer, topLeft.X, trackTop, trackWidth, thickness))
                {
                    _scrollbarDragAxis = ScrollbarDragAxis.Horizontal;
                    StopScrollInertia();
                    var thumb = new Rectangle(
                        (int)MathF.Floor(hTopLeft.X), (int)MathF.Floor(hTopLeft.Y),
                        Math.Max(1, (int)MathF.Ceiling(hSize.X)), Math.Max(1, (int)MathF.Ceiling(hSize.Y)));
                    float pointerX = pointer.X;
                    float pointerY = pointer.Y;
                    bool onThumb = pointerX >= thumb.Left && pointerX <= thumb.Right &&
                                   pointerY >= thumb.Top && pointerY <= thumb.Bottom;
                    _scrollbarPointerOffset = onThumb ? pointer.X - hTopLeft.X : hSize.X * 0.5f;
                    if(!onThumb)
                        ApplyScrollbarDrag(pointer, topLeft, size);
                    return true;
                }
            }

            return false;
        }

        /// <summary>Applies a live scrollbar drag: maps the pointer position along the track onto the scroll range.</summary>
        internal void ApplyScrollbarDrag(Vector2 pointer, Vector2 topLeft, Vector2 size)
        {
            if(_scrollbarDragAxis == ScrollbarDragAxis.Vertical)
            {
                if(!ComputeVerticalThumb(topLeft, size, out var thumbTopLeft, out var thumbSize, out var trackHeight))
                    return;

                float travel = trackHeight - thumbSize.Y;
                if(travel <= 0.0001f)
                    return;

                float thumbTop = pointer.Y - _scrollbarPointerOffset - topLeft.Y;
                float fraction = Math.Clamp(thumbTop / travel, 0f, 1f);
                ScrollTo(fraction * MaxScroll);
            }
            else if(_scrollbarDragAxis == ScrollbarDragAxis.Horizontal)
            {
                if(!ComputeHorizontalThumb(topLeft, size, out _, out var thumbSize, out var trackWidth))
                    return;

                float travel = trackWidth - thumbSize.X;
                if(travel <= 0.0001f)
                    return;

                float thumbLeft = pointer.X - _scrollbarPointerOffset - topLeft.X;
                float fraction = Math.Clamp(thumbLeft / travel, 0f, 1f);
                ScrollToX(fraction * MaxScrollX);
            }
        }

        /// <summary>Ends any live scrollbar drag.</summary>
        internal void EndScrollbarDrag()
        {
            _scrollbarDragAxis = ScrollbarDragAxis.None;
            _scrollbarPointerOffset = 0f;
        }

        public void DrawOverlay(SpriteBatch sb, TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, Rectangle? clip)
        {
            UICanvasLayoutMath.GetElementRect(transform, drawPosition, layout, out var topLeft, out var size);
            var pixel = UIWidgetRendering.GetWhitePixel(sb.GraphicsDevice);

            if(ComputeVerticalThumb(topLeft, size, out var vTopLeft, out var vSize, out var vTrackHeight))
            {
                float trackLeft = topLeft.X + size.X - vSize.X;
                if(EffectiveShowTrack)
                {
                    var trackColor = EffectiveTrackColor;
                    UIWidgetRendering.DrawRect(sb, pixel,
                        new Vector2(trackLeft, topLeft.Y), new Vector2(vSize.X, vTrackHeight),
                        new Color((byte)trackColor.X, (byte)trackColor.Y, (byte)trackColor.Z, (byte)trackColor.W), clip);
                }

                UIWidgetRendering.DrawRect(sb, pixel, vTopLeft, vSize,
                    SpriteColor.FromRgb255(EffectiveThumbColor), clip);
            }

            if(ComputeHorizontalThumb(topLeft, size, out var hTopLeft, out var hSize, out var hTrackWidth))
            {
                float trackTop = topLeft.Y + size.Y - hSize.Y;
                if(EffectiveShowTrack)
                {
                    var trackColor = EffectiveTrackColor;
                    UIWidgetRendering.DrawRect(sb, pixel,
                        new Vector2(topLeft.X, trackTop), new Vector2(hTrackWidth, hSize.Y),
                        new Color((byte)trackColor.X, (byte)trackColor.Y, (byte)trackColor.Z, (byte)trackColor.W), clip);
                }

                UIWidgetRendering.DrawRect(sb, pixel, hTopLeft, hSize,
                    SpriteColor.FromRgb255(EffectiveThumbColor), clip);
            }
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
            => new Vector2(owner.ScrollX * layout.Scale.X, owner.ScrollY * layout.Scale.Y);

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
