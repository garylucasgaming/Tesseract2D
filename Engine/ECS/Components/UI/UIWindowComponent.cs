using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.ComponentModel;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// SpriteFont-based window/modal frame built on the existing canvas stack.
    /// The window root is a <see cref="LabelComponent"/> so its title text rides
    /// the same font load/asset lifecycle as every other label; the canvas skips
    /// the normal label pass for windows and draws a title bar, title text and
    /// close button through <see cref="UIWidgetRendering.DrawWidgetOverlays"/>.
    ///
    /// <see cref="IsOpen"/> gates the window and its whole subtree through
    /// <see cref="UIElementVisibility"/> (closed windows render and hit-test as
    /// hidden). <see cref="IsModal"/> makes an open window own pointer input:
    /// elements outside it are blocked while it is open. <see cref="DragEnabled"/>
    /// allows pressing the title bar to move the window transform. Inert when
    /// no window component is authored.
    /// </summary>
    public class UIWindowComponent : LabelComponent
    {
        private bool _isOpen = true;
        private bool _isModal;
        private bool _dragEnabled = true;
        private bool _showCloseButton = true;
        private float _titleBarHeight = 28f;
        private float _closeButtonSize = 20f;
        private float _titlePadding = 6f;
        private Vector3 _titleBarColor = new Vector3(45f, 50f, 62f);
        private Vector3 _closeButtonColor = new Vector3(180f, 60f, 60f);
        private bool _isDragging;

        public UIWindowComponent()
        {
            // The window frame is the interactive root of its subtree.
            RaycastTarget = true;
        }

        /// <summary>
        /// Convenience alias for the inherited serialized <see cref="LabelComponent.Text"/>
        /// (the title drawn inside the title bar).
        /// </summary>
        [Browsable(false)]
        [Ignore]
        public string Title
        {
            get => Text;
            set => Text = value ?? "";
        }

        /// <summary>Open state; closed hides the window and its descendants and fires Opened/Closed on transitions.</summary>
        public bool IsOpen
        {
            get => _isOpen;
            set
            {
                if(_isOpen == value)
                    return;
                _isOpen = value;
                if(_isOpen)
                    Opened?.Invoke();
                else
                    Closed?.Invoke();
            }
        }

        /// <summary>When true, an open window blocks pointer interaction outside its subtree.</summary>
        public bool IsModal
        {
            get => _isModal;
            set => _isModal = value;
        }

        /// <summary>Allow dragging the window by pressing and moving on its title bar (play mode only).</summary>
        public bool DragEnabled
        {
            get => _dragEnabled;
            set => _dragEnabled = value;
        }

        /// <summary>Whether the title bar draws an interactive close button.</summary>
        public bool ShowCloseButton
        {
            get => _showCloseButton;
            set => _showCloseButton = value;
        }

        /// <summary>Title bar height in authored canvas-local units.</summary>
        public float TitleBarHeight
        {
            get => _titleBarHeight;
            set => _titleBarHeight = float.IsNaN(value) ? 0f : MathF.Max(0f, value);
        }

        /// <summary>Close button side length in authored canvas-local units (0 = proportional fallback).</summary>
        public float CloseButtonSize
        {
            get => _closeButtonSize;
            set => _closeButtonSize = float.IsNaN(value) ? 0f : MathF.Max(0f, value);
        }

        /// <summary>Horizontal padding of the title text in authored canvas-local units.</summary>
        public float TitlePadding
        {
            get => _titlePadding;
            set => _titlePadding = float.IsNaN(value) ? 0f : MathF.Max(0f, value);
        }

        /// <summary>Title bar fill tint (serialized 0-255 RGB contract).</summary>
        public Vector3 TitleBarColor
        {
            get => _titleBarColor;
            set => _titleBarColor = value;
        }

        /// <summary>Close button fill tint (serialized 0-255 RGB contract).</summary>
        public Vector3 CloseButtonColor
        {
            get => _closeButtonColor;
            set => _closeButtonColor = value;
        }

        /// <summary>System-owned readback: true while the window is being dragged by its title bar.</summary>
        [Browsable(false)]
        [Ignore]
        public bool IsDragging => _isDragging;

        /// <summary>Engine.Core-internal mutation surface for UIInputSystem.</summary>
        internal void SetDragging(bool dragging) => _isDragging = dragging;

        public GameEvent? Opened { get; set; } = new GameEvent();
        public GameEvent? Closed { get; set; } = new GameEvent();

        public void Open() => IsOpen = true;
        public void Close() => IsOpen = false;
        public void ToggleOpen() => IsOpen = !IsOpen;

        /// <summary>True when <paramref name="point"/> lies inside the title bar rect.</summary>
        public bool IsPointInTitleBar(Vector2 point, Vector2 topLeft, Vector2 size, float scaleY)
        {
            float titleHeight = GetTitleBarHeightPixels(size, scaleY);
            if(titleHeight <= 0f)
                return false;
            return point.X >= topLeft.X && point.X <= topLeft.X + size.X &&
                   point.Y >= topLeft.Y && point.Y <= topLeft.Y + titleHeight;
        }

        /// <summary>True when <paramref name="point"/> lies inside the drawn close button rect.</summary>
        public bool IsPointInCloseButton(Vector2 point, Vector2 topLeft, Vector2 size, float scaleY)
        {
            if(!ShowCloseButton)
                return false;
            float side = GetCloseButtonSidePixels(size, scaleY);
            if(side <= 0f)
                return false;
            float left = topLeft.X + size.X - side;
            return point.X >= left && point.X <= topLeft.X + size.X &&
                   point.Y >= topLeft.Y && point.Y <= topLeft.Y + side;
        }

        private float GetTitleBarHeightPixels(Vector2 size, float scaleY)
        {
            float scaled = MathF.Max(0f, TitleBarHeight) * MathF.Abs(scaleY);
            return MathF.Min(size.Y, scaled);
        }

        private float GetCloseButtonSidePixels(Vector2 size, float scaleY)
        {
            float titleHeight = GetTitleBarHeightPixels(size, scaleY);
            if(titleHeight <= 0f)
                return 0f;
            float scaled = CloseButtonSize > 0f
                ? CloseButtonSize * MathF.Abs(scaleY)
                : titleHeight * 0.75f;
            return MathF.Min(scaled, titleHeight);
        }

        private static Rectangle ToRect(Vector2 topLeft, Vector2 size)
        {
            int x = (int)MathF.Floor(topLeft.X);
            int y = (int)MathF.Floor(topLeft.Y);
            return new Rectangle(x, y,
                Math.Max(0, (int)MathF.Ceiling(topLeft.X + size.X) - x),
                Math.Max(0, (int)MathF.Ceiling(topLeft.Y + size.Y) - y));
        }

        /// <summary>
        /// Draws the title bar, close button and title text. Called by the
        /// canvas render loop through <see cref="UIWidgetRendering.DrawWidgetOverlays"/>
        /// after the window's own sprite drew, before its children draw.
        /// </summary>
        public void DrawOverlay(SpriteBatch sb, TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, Rectangle? clip, UICanvasComponent? canvas)
        {
            if(!IsOpen)
                return;

            UICanvasLayoutMath.GetElementRect(transform, drawPosition, layout, out var topLeft, out var size);
            if(size.X <= 0f || size.Y <= 0f)
                return;

            float scaleX = MathF.Abs(transform.ScaleX * layout.Scale.X);
            float scaleY = MathF.Abs(transform.ScaleY * layout.Scale.Y);
            float titleHeight = GetTitleBarHeightPixels(size, scaleY);
            var pixel = UIWidgetRendering.GetWhitePixel(sb.GraphicsDevice);

            if(titleHeight > 0f)
            {
                UIWidgetRendering.DrawRect(sb, pixel, topLeft, new Vector2(size.X, titleHeight),
                    SpriteColor.FromRgb255(TitleBarColor), clip);
            }

            var closeRect = Rectangle.Empty;
            float closeSide = GetCloseButtonSidePixels(size, scaleY);
            if(ShowCloseButton && closeSide > 0f)
            {
                closeRect = ToRect(new Vector2(topLeft.X + size.X - closeSide, topLeft.Y),
                    new Vector2(closeSide, closeSide));
                UIWidgetRendering.DrawRect(sb, pixel, new Vector2(closeRect.X, closeRect.Y),
                    new Vector2(closeRect.Width, closeRect.Height),
                    SpriteColor.FromRgb255(CloseButtonColor), clip);

                if(clip == null || closeRect.Intersects(clip.Value))
                {
                    float cx = closeRect.X + closeRect.Width * 0.5f;
                    float cy = closeRect.Y + closeRect.Height * 0.5f;
                    float barLength = MathF.Max(2f, closeRect.Width * 0.55f);
                    float barThickness = MathF.Max(1f, closeRect.Width * 0.1f);
                    var glyphColor = Color.White;
                    Vector2 origin = new Vector2(0.5f, 0.5f);
                    sb.Draw(pixel, new Vector2(cx, cy), null, glyphColor, MathF.PI / 4f, origin,
                        new Vector2(barLength, barThickness), SpriteEffects.None, 0f);
                    sb.Draw(pixel, new Vector2(cx, cy), null, glyphColor, -MathF.PI / 4f, origin,
                        new Vector2(barLength, barThickness), SpriteEffects.None, 0f);
                }
            }

            var font = Font;
            if(font == null || canvas == null || string.IsNullOrEmpty(Text) || titleHeight <= 0f)
                return;

            if(clip is Rectangle clipRect)
            {
                var titleBarRect = ToRect(topLeft, new Vector2(size.X, titleHeight));
                if(titleBarRect.Width <= 0 || titleBarRect.Height <= 0 || !titleBarRect.Intersects(clipRect))
                    return;
            }

            float textScale = UICanvasLayoutMath.ComputeTextScale(
                TextSize, canvas.TextScaleBase, canvas.TextScaleRelativeToFont, font.LineSpacing);
            Vector2 fontScale = new Vector2(textScale) * transform.Scale * layout.Scale;
            if(fontScale.X <= 0f || fontScale.Y <= 0f)
                return;

            string sanitized = UILabelTextLayout.Sanitize(font, Text, out _);
            if(sanitized.Length == 0)
                return;

            float padding = MathF.Max(0f, TitlePadding) * scaleX;
            float textHeight = font.LineSpacing * fontScale.Y;
            float titleY = topLeft.Y + MathF.Max(0f, (titleHeight - textHeight) * 0.5f);
            float titleX = topLeft.X + padding;
            float titleColorAlpha = UICanvasGroupComponent.GetEffectiveAlpha(this);
            Color titleColor = UICanvasGroupComponent.ApplyAlpha(
                new Color((byte)Math.Clamp(TextColor.X, 0f, 255f),
                          (byte)Math.Clamp(TextColor.Y, 0f, 255f),
                          (byte)Math.Clamp(TextColor.Z, 0f, 255f)),
                titleColorAlpha);
            sb.DrawString(font, sanitized, new Vector2(titleX, titleY), titleColor, 0f, Vector2.Zero,
                fontScale, SpriteEffects.None, 0f);
        }

        /// <summary>
        /// Finds the nearest enclosing <see cref="UIWindowComponent"/> for a UI
        /// element (including the element's own GameObject), walking up to its
        /// owning canvas. Null when the element is not inside a window.
        /// </summary>
        public static UIWindowComponent? FindEnclosingWindow(UIElementComponent? element)
        {
            if(element?.gameObject == null)
                return null;

            var node = element.gameObject;
            while(node != null)
            {
                var window = node.GetComponent<UIWindowComponent>();
                if(window != null)
                    return window;
                if(node.HasComponent<UICanvasComponent>())
                    break;
                node = node.Parent;
            }
            return null;
        }

        /// <summary>True when <paramref name="element"/> is <paramref name="window"/> itself or one of its descendants.</summary>
        public static bool IsElementInsideWindow(UIElementComponent? element, UIWindowComponent? window)
        {
            if(element?.gameObject == null || window == null)
                return false;

            var node = element.gameObject;
            while(node != null)
            {
                if(ReferenceEquals(node.GetComponent<UIWindowComponent>(), window))
                    return true;
                if(node.HasComponent<UICanvasComponent>())
                    break;
                node = node.Parent;
            }
            return false;
        }
    }
}
