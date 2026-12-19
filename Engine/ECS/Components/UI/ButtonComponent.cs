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
        Disabled
    }

    public class ButtonComponent : UIElementComponent, IUIFocusable, IUIFocusActivatable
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

        /// <summary>The visual state applied by the most recent <see cref="UpdateVisualState"/>.</summary>
        [Browsable(false)]
        [Ignore]
        public ButtonVisualState CurrentVisualState { get; private set; } = ButtonVisualState.Base;

        // State texture caches. Resolved from the serialized sprite paths by
        // ResolveStateTextures (called from the owning canvas's load pass,
        // which owns the ContentManager) and applied through the sprite's
        // animation-override slot so the canvas render picks them up while the
        // authored BaseSprite stays intact on the sprite itself.
        [Browsable(false)]
        [Ignore]
        private Texture2D? _hoverTexture;
        [Browsable(false)]
        [Ignore]
        private Texture2D? _clickedTexture;
        private string? _hoverResolvedPath;
        private string? _clickedResolvedPath;

        // The tint this component last wrote to the sprite, and the base tint
        // it multiplies from. An external write to sprite.Colour (scripts,
        // controllers restyling a map node) is detected as "current != last
        // applied" and adopted as the new base, so runtime restyles keep
        // working under hover/press.
        [Browsable(false)]
        [Ignore]
        private Vector3 _baseTint;
        [Browsable(false)]
        [Ignore]
        private Vector3 _lastAppliedTint;
        [Browsable(false)]
        [Ignore]
        private bool _hasBaseTint;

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

            _hoverTexture = ResolveTexture(HoverSprite, _hoverTexture, ref _hoverResolvedPath, cm);
            _clickedTexture = ResolveTexture(ClickedSprite, _clickedTexture, ref _clickedResolvedPath, cm);
        }

        private static Texture2D? ResolveTexture(string? path, Texture2D? current, ref string? resolvedPath, ContentManager cm)
        {
            if(string.IsNullOrWhiteSpace(path))
                return null;

            if(current != null && string.Equals(path, resolvedPath, StringComparison.Ordinal))
                return current;

            try
            {
                string relativePath = AssetManager.GetContentRelativePath(path, AssetType.Texture);
                var texture = cm.Load<Texture2D>(relativePath);
                resolvedPath = path;
                return texture;
            }
            catch(Exception ex)
            {
                Log.Error($"[ButtonComponent] Failed to load state sprite '{path}': {ex.Message}");
                return null; // not cached as resolved; the next load pass retries
            }
        }

        /// <summary>
        /// The state the button should present right now: disabled first, then
        /// pressed, then hovered, then base.
        /// </summary>
        public ButtonVisualState ComputeVisualState()
        {
            if(!isEnabled || !IsActive)
                return ButtonVisualState.Disabled;
            if(isClicked)
                return ButtonVisualState.Pressed;
            if(isHovered)
                return ButtonVisualState.Hovered;
            return ButtonVisualState.Base;
        }

        /// <summary>
        /// Applies <see cref="ComputeVisualState"/> to this button's sprite:
        /// swaps the override texture to the state's sprite (hover/pressed) and
        /// multiplies the base tint by the state's color. Called by the
        /// <c>UIInputSystem</c> every frame for every button (including hidden
        /// ones, so a disabled button never keeps stale hover/pressed visuals).
        /// </summary>
        public void UpdateVisualState()
        {
            var state = ComputeVisualState();
            CurrentVisualState = state;

            var sprite = Sprite;
            if(sprite == null && gameObject != null && gameObject.HasComponent<SpriteComponent>())
                sprite = gameObject.GetComponent<SpriteComponent>();
            if(sprite == null)
                return;

            // External tint writes become the new base. On the very first call
            // (nothing applied yet) the sprite's current color is the base.
            var current = sprite.Colour;
            if(!_hasBaseTint || current != _lastAppliedTint)
            {
                _baseTint = current;
                _hasBaseTint = true;
            }

            switch(state)
            {
                case ButtonVisualState.Disabled:
                    sprite.OverrideTexture = null;
                    ApplyTint(sprite, _baseTint * DisabledTintMultiplier);
                    break;

                case ButtonVisualState.Pressed:
                    sprite.OverrideTexture = _clickedTexture ?? _hoverTexture;
                    ApplyTint(sprite, _baseTint * EffectiveColor(ClickedColor));
                    break;

                case ButtonVisualState.Hovered:
                    sprite.OverrideTexture = _hoverTexture;
                    ApplyTint(sprite, _baseTint * EffectiveColor(HoverColor));
                    break;

                default:
                    sprite.OverrideTexture = null;
                    ApplyTint(sprite, _baseTint);
                    break;
            }

            _lastAppliedTint = sprite.Colour;
        }

        /// <summary>An unauthored (all-zero) state color means "no change", matching the serialized contract.</summary>
        private static Vector3 EffectiveColor(Vector3 authored)
            => authored == Vector3.Zero ? Vector3.One : authored;

        private static void ApplyTint(SpriteComponent sprite, Vector3 tint)
            => sprite.Colour = tint;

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
