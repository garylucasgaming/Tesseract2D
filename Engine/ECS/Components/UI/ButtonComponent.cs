using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Vector3 = Microsoft.Xna.Framework.Vector3;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// doc 35 sec. 3.1: the visual state a button is currently presenting,
    /// derived from its enabled/active state and the input system's
    /// hover/press flags. Disabled wins over pressed, pressed wins over
    /// hovered, hovered wins over base.
    /// </summary>
    public enum ButtonVisualState
    {
        Base,
        Hovered,
        Pressed,
        Disabled,
        Selected
    }

    public class ButtonComponent : UIElementComponent, IUIFocusable, IUIFocusActivatable, IUISelectableVisual
    {

        private string _baseSprite = "";
        private string _hoverSprite = "";
        private string _clickedSprite = "";
        private Vector3 _hoverColor;
        private Vector3 _clickedColor;

        // --- doc 35 sec. 3.4: focus additions -----------------------------------
        // Focusable by default (sensible for buttons) but inert unless the
        // owning canvas enables focus navigation, so existing scenes are
        // unchanged. Submit on the focused button pulses the same events a
        // click fires (Clicked now, Released when the pulse frame closes).

        public bool IsFocusable { get; set; } = true;

        public void ActivateByFocus()
        {
            if(gameObject == null || !UIElementVisibility.IsInteractive(this))
                return;

            // One-frame pressed pulse: the hit-test pass recomputes isClicked
            // from the real mouse state next frame, which fires Released —
            // exactly the press-then-release sequence of a real click.
            isClicked = true;
            Clicked?.Invoke();
        }


        [Browsable(false)]
        public SpriteComponent? Sprite
        {
            get; set;
        }

        [Browsable(true)]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? BaseSprite
        {
            get => _baseSprite;
            set
            {
                _baseSprite = value;
            }
        }

        [Browsable(true)]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? HoverSprite
        {
            get => _hoverSprite;
            set
            {
                _hoverSprite = value;
            }
        }
        [Browsable(true)]
        public Vector3 HoverColor
        {
            get => _hoverColor;
            set => _hoverColor = value;
        }

        [Browsable(true)]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? ClickedSprite
        {
            get => _clickedSprite;
            set
            {
                _clickedSprite = value;
            }
        }

        [Browsable (true)]
        public Vector3 ClickedColor
        {
            get => _clickedColor;
            set => _clickedColor = value;
        }

        // --- doc 35 sec. 3.1: visual state machine ---------------------------------

        /// <summary>
        /// Multiplier applied to the base tint while the button is disabled
        /// (the serialized contract has no disabled sprite/color slot, so the
        /// disabled state is the base presentation dimmed).
        /// </summary>
        public const float DisabledTintMultiplier = 0.4f;

        /// <summary>
        /// Optional shared selectable visual layer. When attached to the same
        /// GameObject (AddComponent&lt;UISelectableComponent&gt;) it drives the
        /// hover/pressed/disabled/selected visuals; otherwise the legacy
        /// <see cref="HoverColor"/>/<see cref="ClickedColor"/>/state sprite
        /// fields keep their existing behavior.
        /// </summary>
        [Browsable(false)]
        [Ignore]
        public UISelectableComponent? Selectable
        {
            get => _selectable ?? gameObject?.GetComponent<UISelectableComponent>();
            set => _selectable = value;
        }

        [Browsable(false)]
        [Ignore]
        private UISelectableComponent? _selectable;

        /// <summary>Shared selectable selection state (inert when no selectable is authored).</summary>
        public bool IsSelected
        {
            get;
            set;
        }

        [Browsable(false)]
        [Ignore]
        private readonly UISelectableComponent _legacySelectable = new();

        /// <summary>The visual state applied by the most recent <see cref="UpdateVisualState()"/>.</summary>
        [Browsable(false)]
        [Ignore]
        public ButtonVisualState CurrentVisualState { get; private set; } = ButtonVisualState.Base;

        /// <summary>
        /// Resolves the serialized Hover/Clicked sprite paths into textures
        /// using the canvas's ContentManager. Safe to call repeatedly: paths
        /// are resolved once and cached until the path changes. A failed load
        /// degrades to "no state texture" (the tint still communicates the
        /// state) and retries on the next load pass.
        /// </summary>
        public void ResolveStateTextures(ContentManager cm)
        {
            if(cm == null)
                return;

            BindLegacySelectable();
            _legacySelectable.ResolveStateTextures(cm);

            var attached = _selectable ?? gameObject?.GetComponent<UISelectableComponent>();
            attached?.ResolveStateTextures(cm);
        }

        private UISelectableComponent BindLegacySelectable()
        {
            _legacySelectable.HoverSprite = HoverSprite;
            _legacySelectable.PressedSprite = ClickedSprite;
            _legacySelectable.HoverColor = HoverColor;
            _legacySelectable.PressedColor = ClickedColor;
            _legacySelectable.DisabledTintMultiplier = DisabledTintMultiplier;
            _legacySelectable.TransitionMode = UISelectableTransitionMode.Instant;
            return _legacySelectable;
        }

        /// <summary>
        /// The state the button should present right now: disabled first, then
        /// pressed, then selected, then hovered, then base.
        /// </summary>
        public ButtonVisualState ComputeVisualState()
        {
            if(!isEnabled || !IsActive)
                return ButtonVisualState.Disabled;
            if(isClicked)
                return ButtonVisualState.Pressed;
            if(IsSelected || Selectable?.IsSelected == true)
                return ButtonVisualState.Selected;
            if(isHovered)
                return ButtonVisualState.Hovered;
            return ButtonVisualState.Base;
        }

        /// <summary>
        /// Applies the current visual state to this button's sprite through the
        /// shared selectable visual layer: swaps the override texture to the
        /// state's sprite and multiplies the base tint by the state's color.
        /// Called by the <c>UIInputSystem</c> every frame for every button
        /// (including hidden ones, so a disabled button never keeps stale
        /// hover/pressed visuals).
        /// </summary>
        public void UpdateVisualState() => UpdateVisualState(0f);

        public void UpdateVisualState(float deltaTime)
        {
            var activeSelectable = _selectable ?? gameObject?.GetComponent<UISelectableComponent>();
            var selectable = activeSelectable ?? BindLegacySelectable();

            var sprite = Sprite;
            if(sprite == null && gameObject != null && gameObject.HasComponent<SpriteComponent>())
                sprite = gameObject.GetComponent<SpriteComponent>();

            bool disabled = !isEnabled || !IsActive;
            selectable.Apply(sprite, isHovered, isClicked, disabled, IsSelected, deltaTime);
            CurrentVisualState = selectable.CurrentVisualState switch
            {
                UISelectableVisualState.Disabled => ButtonVisualState.Disabled,
                UISelectableVisualState.Pressed => ButtonVisualState.Pressed,
                UISelectableVisualState.Hovered => ButtonVisualState.Hovered,
                UISelectableVisualState.Selected => ButtonVisualState.Selected,
                _ => ButtonVisualState.Base
            };
        }

        public void RefreshSelectableVisual(float deltaTime) => UpdateVisualState(deltaTime);

        public override void OnEnabled()
        {
            if(gameObject == null)
                return;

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

            // Present a coherent state immediately (e.g. re-enabled while
            // disabled visuals were showing); the input system keeps it fresh
            // per frame from here.
            UpdateVisualState();
        }


    }
}
