using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.ComponentModel;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Shared visual state a selectable UI element is currently presenting.
    /// Disabled wins over pressed, pressed wins over selected, selected wins
    /// over hovered, hovered wins over base (selection stays visible while
    /// the pointer rests on a selected item).
    /// </summary>
    public enum UISelectableVisualState
    {
        Base,
        Hovered,
        Pressed,
        Disabled,
        Selected
    }

    /// <summary>
    /// How a selectable element moves between state tints.
    /// <see cref="Instant"/> (default) snaps; <see cref="Smooth"/> lerps
    /// the tint toward the target over <see cref="UISelectableComponent.TransitionDuration"/>.
    /// Sprite swaps are always applied immediately.
    /// </summary>
    public enum UISelectableTransitionMode
    {
        Instant,
        Smooth
    }

    /// <summary>
    /// Implemented by widgets that drive a shared
    /// <see cref="UISelectableComponent"/> visual each input frame.
    /// </summary>
    public interface IUISelectableVisual
    {
        void RefreshSelectableVisual(float deltaTime);
    }

    /// <summary>
    /// Optional shared selectable visual layer (doc 35 sec. 3.1 style state
    /// machine): per-state sprite or tint multipliers for hover / pressed /
    /// disabled / selected, an optional smooth tint transition, and the
    /// selection flag. Attach to the same GameObject as a button, toggle,
    /// slider, dropdown, or list-box item to let one component drive all of
    /// their state visuals consistently. Unattached / unauthored, every state
    /// color is zero ("no change") and every state sprite is empty, so the
    /// visuals stay inert and existing scenes keep their legacy behavior.
    /// </summary>
    public class UISelectableComponent : GameComponent
    {
        private string? _hoverSprite = "";
        private string? _pressedSprite = "";
        private string? _disabledSprite = "";
        private string? _selectedSprite = "";

        private Vector3 _hoverColor;
        private Vector3 _pressedColor;
        private Vector3 _disabledColor;
        private Vector3 _selectedColor;

        /// <summary>Sprite shown while hovered (overrides the authored sprite).</summary>
        [Browsable(true)]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? HoverSprite
        {
            get => _hoverSprite;
            set => _hoverSprite = value ?? "";
        }

        /// <summary>Sprite shown while pressed/clicked (falls back to <see cref="HoverSprite"/>).</summary>
        [Browsable(true)]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? PressedSprite
        {
            get => _pressedSprite;
            set => _pressedSprite = value ?? "";
        }

        /// <summary>Sprite shown while disabled.</summary>
        [Browsable(true)]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? DisabledSprite
        {
            get => _disabledSprite;
            set => _disabledSprite = value ?? "";
        }

        /// <summary>Sprite shown while selected.</summary>
        [Browsable(true)]
        [TypeConverter(typeof(TexturePathConverter))]
        public string? SelectedSprite
        {
            get => _selectedSprite;
            set => _selectedSprite = value ?? "";
        }

        /// <summary>Multiplier applied to the base tint while hovered (zero = no change).</summary>
        [Browsable(true)]
        public Vector3 HoverColor
        {
            get => _hoverColor;
            set => _hoverColor = value;
        }

        /// <summary>Multiplier applied to the base tint while pressed (zero = no change).</summary>
        [Browsable(true)]
        public Vector3 PressedColor
        {
            get => _pressedColor;
            set => _pressedColor = value;
        }

        /// <summary>Multiplier applied to the base tint while disabled (zero = no change unless <see cref="DisabledTintMultiplier"/> is set).</summary>
        [Browsable(true)]
        public Vector3 DisabledColor
        {
            get => _disabledColor;
            set => _disabledColor = value;
        }

        /// <summary>Multiplier applied to the base tint while selected (zero = no change).</summary>
        [Browsable(true)]
        public Vector3 SelectedColor
        {
            get => _selectedColor;
            set => _selectedColor = value;
        }

        /// <summary>
        /// Uniform dimming multiplier used for the disabled state when no
        /// <see cref="DisabledColor"/> is authored. 0 (default) = no dimming,
        /// keeping an unauthored selectable inert.
        /// </summary>
        [Browsable(true)]
        public float DisabledTintMultiplier { get; set; }

        /// <summary>Selection state consumed by the selected visual (priority: selected &lt; hovered/pressed/disabled).</summary>
        public bool IsSelected { get; set; }

        /// <summary>Optional tint transition mode; instant by default.</summary>
        public UISelectableTransitionMode TransitionMode { get; set; } = UISelectableTransitionMode.Instant;

        /// <summary>Seconds a smooth tint transition takes to converge (used only in Smooth mode).</summary>
        public float TransitionDuration { get; set; } = 0.1f;

        /// <summary>The visual state applied by the most recent <see cref="Apply"/>.</summary>
        [Browsable(false)]
        [Ignore]
        public UISelectableVisualState CurrentVisualState { get; private set; } = UISelectableVisualState.Base;

        [Browsable(false)]
        [Ignore]
        private Texture2D? _hoverTexture;
        [Browsable(false)]
        [Ignore]
        private Texture2D? _pressedTexture;
        [Browsable(false)]
        [Ignore]
        private Texture2D? _disabledTexture;
        [Browsable(false)]
        [Ignore]
        private Texture2D? _selectedTexture;
        private string? _hoverResolvedPath;
        private string? _pressedResolvedPath;
        private string? _disabledResolvedPath;
        private string? _selectedResolvedPath;

        // Base/displayed tint tracking: external writes to sprite.Colour
        // (scripts, controllers restyling a node) become the new base and are
        // still multiplied by the active state color.
        [Browsable(false)]
        [Ignore]
        private Vector3 _baseTint;
        [Browsable(false)]
        [Ignore]
        private Vector3 _displayedTint;
        [Browsable(false)]
        [Ignore]
        private Vector3 _lastAppliedTint;
        [Browsable(false)]
        [Ignore]
        private bool _hasBaseTint;

        private bool HasAuthoredPressedVisual =>
            _pressedColor != Vector3.Zero || !string.IsNullOrWhiteSpace(_pressedSprite);

        /// <summary>True when any non-base state sprite path is authored.</summary>
        [Browsable(false)]
        [Ignore]
        public bool HasAuthoredStateSprites =>
            !string.IsNullOrWhiteSpace(_hoverSprite) ||
            !string.IsNullOrWhiteSpace(_pressedSprite) ||
            !string.IsNullOrWhiteSpace(_disabledSprite) ||
            !string.IsNullOrWhiteSpace(_selectedSprite);

        /// <summary>
        /// Resolves the serialized state sprite paths into textures through the
        /// owning canvas's ContentManager. Safe to call repeatedly (paths are
        /// cached until changed); failed loads degrade to no state texture.
        /// </summary>
        public void ResolveStateTextures(ContentManager cm)
        {
            if(cm == null)
                return;

            _hoverTexture = ResolveTexture(_hoverSprite, _hoverTexture, ref _hoverResolvedPath, cm);
            _pressedTexture = ResolveTexture(_pressedSprite, _pressedTexture, ref _pressedResolvedPath, cm);
            _disabledTexture = ResolveTexture(_disabledSprite, _disabledTexture, ref _disabledResolvedPath, cm);
            _selectedTexture = ResolveTexture(_selectedSprite, _selectedTexture, ref _selectedResolvedPath, cm);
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
                Log.Error($"[UISelectableComponent] Failed to load state sprite '{path}': {ex.Message}");
                return null; // not cached as resolved; the next load pass retries
            }
        }

        /// <summary>
        /// The state that should be presented right now: disabled first, then
        /// pressed, then selected, then hovered, then base.
        /// </summary>
        public UISelectableVisualState ComputeVisualState(bool isHovered, bool isPressed, bool isDisabled, bool isSelected)
        {
            if(isDisabled)
                return UISelectableVisualState.Disabled;
            if(isPressed)
                return UISelectableVisualState.Pressed;
            if(isSelected || IsSelected)
                return UISelectableVisualState.Selected;
            if(isHovered)
                return UISelectableVisualState.Hovered;
            return UISelectableVisualState.Base;
        }

        /// <summary>
        /// Applies the computed state to <paramref name="sprite"/>: swaps the
        /// override texture to the state's sprite (if authored) and writes the
        /// state-multiplied tint. <paramref name="deltaTime"/> only advances a
        /// Smooth tint transition; pass 0 to snap.
        /// </summary>
        public void Apply(SpriteComponent? sprite, bool isHovered, bool isPressed, bool isDisabled,
            bool isSelected, float deltaTime = 0f)
        {
            bool selected = isSelected || IsSelected;
            var state = ComputeVisualState(isHovered, isPressed, isDisabled, selected);

            // A selected element pressed without any authored pressed visual
            // keeps its selected presentation instead of falling back to a
            // plain base tint while the pointer is down.
            if(state == UISelectableVisualState.Pressed && selected && !HasAuthoredPressedVisual)
                state = UISelectableVisualState.Selected;

            CurrentVisualState = state;

            if(sprite == null)
                return;

            var current = sprite.Colour;
            if(!_hasBaseTint || current != _lastAppliedTint)
            {
                _baseTint = current;
                _displayedTint = current;
                _hasBaseTint = true;
            }

            var targetTint = _baseTint * StateColor(state);

            if(TransitionMode == UISelectableTransitionMode.Smooth && TransitionDuration > 0f && deltaTime > 0f)
            {
                float t = Math.Clamp(deltaTime / TransitionDuration, 0f, 1f);
                _displayedTint = Vector3.Lerp(_displayedTint, targetTint, t);
                if(Vector3.DistanceSquared(_displayedTint, targetTint) < 0.0001f)
                    _displayedTint = targetTint;
            }
            else
            {
                _displayedTint = targetTint;
            }

            sprite.OverrideTexture = StateTexture(state);
            sprite.Colour = _displayedTint;
            _lastAppliedTint = sprite.Colour;
        }

        private Texture2D? StateTexture(UISelectableVisualState state) => state switch
        {
            UISelectableVisualState.Disabled => _disabledTexture,
            UISelectableVisualState.Pressed => _pressedTexture ?? _hoverTexture,
            UISelectableVisualState.Hovered => _hoverTexture,
            UISelectableVisualState.Selected => _selectedTexture,
            _ => null
        };

        private Vector3 StateColor(UISelectableVisualState state)
        {
            switch(state)
            {
                case UISelectableVisualState.Disabled:
                    if(_disabledColor != Vector3.Zero)
                        return _disabledColor;
                    if(DisabledTintMultiplier > 0f)
                        return new Vector3(DisabledTintMultiplier);
                    return Vector3.One;

                case UISelectableVisualState.Pressed:
                    return EffectiveColor(_pressedColor);

                case UISelectableVisualState.Hovered:
                    return EffectiveColor(_hoverColor);

                case UISelectableVisualState.Selected:
                    return EffectiveColor(_selectedColor);

                default:
                    return Vector3.One;
            }
        }

        /// <summary>An unauthored (all-zero) state color means "no change".</summary>
        private static Vector3 EffectiveColor(Vector3 authored)
            => authored == Vector3.Zero ? Vector3.One : authored;
    }
}
