using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using System;
using System.ComponentModel;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Doc 35-followup: SpriteFont-based tooltip overlay (no TextMeshPro or
    /// rich-text spans). Extends <see cref="LabelComponent"/> so the authored
    /// Text/FontAssetPath/TextSize/TextColor ride the canvas's existing font
    /// load pass and asset enumeration unchanged. The normal label draw is
    /// skipped by the canvas; a visible tooltip is drawn last, on top of the
    /// canvas's children, through the same SpriteBatch (white-pixel background
    /// via <see cref="UIWidgetRendering"/> + SpriteFont.DrawString).
    ///
    /// Hover timing/follow-cursor state is advanced by UIInputSystem; the pure
    /// <see cref="AdvanceHover"/> state machine is headless-testable. Inert
    /// when unauthored, and an empty Text never shows.
    /// </summary>
    public class UITooltipComponent : LabelComponent
    {
        private float _showDelay = 0.5f;
        private bool _followCursor = true;
        private Vector2 _cursorOffset = new Vector2(16f, 16f);
        private Vector3 _backgroundColor = new Vector3(32f, 32f, 32f);
        private float _backgroundOpacity = 0.9f;
        private float _padding = 6f;

        public UITooltipComponent()
        {
            // Presentation-only overlay: never steals pointer input from the
            // controls underneath it.
            RaycastTarget = false;
        }

        /// <summary>
        /// Optional element to observe for hover. When null the tooltip falls
        /// back to its UI parent (when parented under a non-canvas element) or
        /// its own GameObject's UI element.
        /// </summary>
        public GameObject? Target { get; set; }

        /// <summary>Seconds the target must stay hovered before the tooltip appears (0 = immediate).</summary>
        public float ShowDelay
        {
            get => _showDelay;
            set => _showDelay = float.IsNaN(value) ? 0f : MathF.Max(0f, value);
        }

        /// <summary>When true the tooltip is placed at the pointer plus <see cref="CursorOffset"/>; otherwise at its own element rect.</summary>
        public bool FollowCursor
        {
            get => _followCursor;
            set => _followCursor = value;
        }

        /// <summary>Screen-space offset from the pointer when <see cref="FollowCursor"/> is enabled.</summary>
        public Vector2 CursorOffset
        {
            get => _cursorOffset;
            set => _cursorOffset = value;
        }

        /// <summary>Tooltip background tint (serialized 0-255 RGB contract).</summary>
        public Vector3 BackgroundColor
        {
            get => _backgroundColor;
            set => _backgroundColor = value;
        }

        /// <summary>Tooltip background alpha multiplier in [0, 1].</summary>
        public float BackgroundOpacity
        {
            get => _backgroundOpacity;
            set => _backgroundOpacity = Math.Clamp(value, 0f, 1f);
        }

        /// <summary>Inner padding around the text, in canvas-local units.</summary>
        public float Padding
        {
            get => _padding;
            set => _padding = float.IsNaN(value) ? 0f : MathF.Max(0f, value);
        }

        /// <summary>Runtime hover accumulation (not serialized).</summary>
        [Browsable(false)]
        [Ignore]
        public float HoverTime { get; private set; }

        /// <summary>True while the tooltip should be drawn by the canvas overlay pass.</summary>
        [Browsable(false)]
        [Ignore]
        public bool IsTooltipVisible { get; private set; }

        /// <summary>Last pointer position in the owning canvas's input space.</summary>
        [Browsable(false)]
        [Ignore]
        public Vector2 PointerPosition { get; private set; }

        /// <summary>Resolves the hover source for this tooltip (Target, else UI parent, else self).</summary>
        public UIElementComponent? ResolveTargetElement()
        {
            GameObject? targetGo = Target;
            if(targetGo == null)
            {
                var parent = gameObject?.Parent;
                if(parent != null && !parent.HasComponent<UICanvasComponent>())
                    targetGo = parent;
            }
            targetGo ??= gameObject;
            return targetGo?.GetComponent<UIElementComponent>();
        }

        /// <summary>Records the current pointer position for follow-cursor placement.</summary>
        public void SetPointerPosition(Vector2 pointerPosition)
        {
            PointerPosition = pointerPosition;
        }

        /// <summary>
        /// Advances the hover delay state by <paramref name="deltaTime"/>.
        /// Hidden immediately (and timer reset) when the target is not hovered,
        /// the component is disabled, or no text is authored. Returns whether
        /// the tooltip is visible after the step.
        /// </summary>
        public bool AdvanceHover(float deltaTime, bool targetHovered)
        {
            if(!targetHovered || !isEnabled || string.IsNullOrEmpty(Text))
            {
                HoverTime = 0f;
                IsTooltipVisible = false;
                return false;
            }

            if(deltaTime > 0f && !float.IsNaN(deltaTime))
                HoverTime += deltaTime;

            IsTooltipVisible = HoverTime >= ShowDelay;
            return IsTooltipVisible;
        }

        /// <summary>Clears runtime tooltip state (e.g. when the tooltip or its target disappears).</summary>
        public void ResetTooltip()
        {
            HoverTime = 0f;
            IsTooltipVisible = false;
        }
    }
}
