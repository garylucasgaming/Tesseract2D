using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Doc 35 sec. 3.5: focus-aware slider. Draggable (pointer maps to the
    /// value along the fill axis), keyboard-adjustable while focused
    /// (arrows/D-pad step along the axis via <see cref="TryConsumeDirection"/>),
    /// and fires <see cref="ValueChanged"/> exactly once per actual change.
    /// The element's own sprite is the track; the fill rides the canvas's
    /// existing SpriteBatch through <see cref="UIWidgetRendering"/>.
    /// </summary>
    public class UISliderComponent : UIElementComponent, IUIFocusable, IUISelectableVisual
    {
        private float _value;
        private UISelectableComponent? _selectable;

        /// <summary>
        /// Optional shared selectable visual layer (attached to the same
        /// GameObject) driving the track's hover/pressed/disabled/selected
        /// visuals. Inert when unauthored.
        /// </summary>
        [System.ComponentModel.Browsable(false)]
        [Ignore]
        public UISelectableComponent? Selectable
        {
            get => _selectable ?? gameObject?.GetComponent<UISelectableComponent>();
            set => _selectable = value;
        }

        /// <summary>Shared selectable selection state (inert when no selectable is authored).</summary>
        public bool IsSelected { get; set; }

        public void UpdateVisualState(float deltaTime = 0f)
        {
            var selectable = Selectable;
            if(selectable == null)
                return;

            var sprite = gameObject?.GetComponent<SpriteComponent>();
            selectable.Apply(sprite, isHovered, isClicked, !isEnabled || !IsActive, IsSelected, deltaTime);
        }

        public void RefreshSelectableVisual(float deltaTime) => UpdateVisualState(deltaTime);

        public override void OnEnabled()
        {
            base.OnEnabled();
            UpdateVisualState();
        }

        public float Min { get; set; }

        public float Max { get; set; } = 100f;

        /// <summary>Step size for keyboard/gamepad adjustment (and snapping). 0 = continuous.</summary>
        public float Step { get; set; }

        public UIFillDirection FillDirection { get; set; } = UIFillDirection.LeftToRight;

        public string? FillSpritePath { get; set; }

        public Vector3 FillColor { get; set; } = new Vector3(255f, 255f, 255f);

        public GameEvent? ValueChanged { get; set; } = new GameEvent();

        public bool IsFocusable { get; set; } = true;

        public float Value
        {
            get => _value;
            set => SetValue(value);
        }

        public float Fraction => UIProgressBarMath.FractionOf(Min, Max, _value);

        /// <summary>The per-press increment keyboard/gamepad focus adjustment uses.</summary>
        public float KeyboardStep => Step > 0f ? Step : MathF.Max((Max - Min) / 20f, 0.001f);

        /// <summary>
        /// Sets the value: clamped into [Min, Max], snapped to the Step grid
        /// from Min when a step is authored, and fires
        /// <see cref="ValueChanged"/> only when the value actually changed.
        /// </summary>
        public void SetValue(float newValue)
        {
            float clamped = Math.Clamp(newValue, MathF.Min(Min, Max), MathF.Max(Min, Max));

            if(Step > 0f)
            {
                clamped = Min + MathF.Round((clamped - Min) / Step) * Step;
                clamped = Math.Clamp(clamped, MathF.Min(Min, Max), MathF.Max(Min, Max));
            }

            if(clamped == _value)
                return;

            _value = clamped;
            ValueChanged?.Invoke();
        }

        /// <summary>
        /// Pointer input (called by the UIInputSystem while the pointer is
        /// down on the slider): maps the pointer position onto the fill axis
        /// of the element rect (top-left + size in hit-test space) and sets
        /// the value from it.
        /// </summary>
        public void ApplyPointer(Vector2 pointerPos, Vector2 rectTopLeft, Vector2 rectSize)
        {
            float fraction = FillDirection switch
            {
                UIFillDirection.RightToLeft => (rectTopLeft.X + rectSize.X - pointerPos.X) / MathF.Max(rectSize.X, 0.001f),
                UIFillDirection.TopToBottom => (pointerPos.Y - rectTopLeft.Y) / MathF.Max(rectSize.Y, 0.001f),
                UIFillDirection.BottomToTop => (rectTopLeft.Y + rectSize.Y - pointerPos.Y) / MathF.Max(rectSize.Y, 0.001f),
                _ => (pointerPos.X - rectTopLeft.X) / MathF.Max(rectSize.X, 0.001f),
            };

            fraction = Math.Clamp(fraction, 0f, 1f);
            SetValue(Min + fraction * (Max - Min));
        }

        /// <summary>
        /// While focused, a directional edge along the slider's fill axis
        /// adjusts its value instead of moving focus. Returns true when
        /// <paramref name="direction"/> belongs to the axis (the edge is
        /// consumed even at the ends of the range).
        /// </summary>
        public bool TryConsumeDirection(UIFocusDirection direction)
        {
            bool horizontal = FillDirection is UIFillDirection.LeftToRight or UIFillDirection.RightToLeft;

            if(horizontal)
            {
                if(direction == UIFocusDirection.Left)
                {
                    SetValue(_value - KeyboardStep);
                    return true;
                }

                if(direction == UIFocusDirection.Right)
                {
                    SetValue(_value + KeyboardStep);
                    return true;
                }

                return false;
            }

            if(direction == UIFocusDirection.Up)
            {
                SetValue(_value + KeyboardStep);
                return true;
            }

            if(direction == UIFocusDirection.Down)
            {
                SetValue(_value - KeyboardStep);
                return true;
            }

            return false;
        }

        public void ResolveWidgetTextures(ContentManager cm)
        {
            Selectable?.ResolveStateTextures(cm);

            if(cm == null || string.IsNullOrWhiteSpace(FillSpritePath))
                return;

            if(_fillTexture != null && string.Equals(FillSpritePath, _fillResolvedPath, StringComparison.Ordinal))
                return;

            try
            {
                string relativePath = AssetManager.GetContentRelativePath(FillSpritePath, AssetType.Texture);
                _fillTexture = cm.Load<Texture2D>(relativePath);
                _fillResolvedPath = FillSpritePath;
            }
            catch(Exception ex)
            {
                Log.Error($"[UISliderComponent] Failed to load fill sprite '{FillSpritePath}': {ex.Message}");
                _fillTexture = null;
            }
        }

        public void DrawOverlay(SpriteBatch sb, TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, Rectangle? clip)
        {
            UICanvasLayoutMath.GetElementRect(transform, drawPosition, layout, out var topLeft, out var size);
            UIProgressBarMath.ComputeFillRect(topLeft, size, Fraction, FillDirection, out var fillTopLeft, out var fillSize);

            var texture = _fillTexture ?? UIWidgetRendering.GetWhitePixel(sb.GraphicsDevice);
            var color = SpriteColor.FromRgb255(FillColor);
            UIWidgetRendering.DrawRect(sb, texture, fillTopLeft, fillSize, color, clip);
        }

        [Ignore]
        private Texture2D? _fillTexture;
        private string? _fillResolvedPath;
    }
}
