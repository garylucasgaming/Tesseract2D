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
    /// Doc 35 sec. 3.5: focus-aware toggle. Checked state + visual (an
    /// optional checked-state sprite applied through the element sprite's
    /// existing override slot), <see cref="Toggled"/> fired once per state
    /// change, and focus Submit flips it. A pointer click flips it too (the
    /// click itself still fires the base element's <c>Clicked</c> event).
    /// </summary>
    public class UIToggleComponent : UIElementComponent, IUIFocusable, IUIFocusActivatable, IUISelectableVisual
    {
        private bool _checked;
        private UIToggleGroupComponent? _group;
        private UISelectableComponent? _selectable;

        /// <summary>
        /// Optional shared selectable visual layer (attached to the same
        /// GameObject). When present, hover/pressed/disabled visuals and the
        /// checked-as-selected state are driven through it; when absent the
        /// toggle's legacy checked-sprite-only behavior is unchanged.
        /// </summary>
        [System.ComponentModel.Browsable(false)]
        [Ignore]
        public UISelectableComponent? Selectable
        {
            get => _selectable ?? gameObject?.GetComponent<UISelectableComponent>();
            set => _selectable = value;
        }

        public bool Checked
        {
            get => _checked;
            set => SetChecked(value);
        }

        /// <summary>Optional toggle group this toggle participates in (serialized component reference).</summary>
        public UIToggleGroupComponent? Group
        {
            get => _group;
            set
            {
                if(ReferenceEquals(_group, value))
                    return;

                _group?.Unregister(this);
                _group = value;
                _group?.Register(this);

                if(_checked && _group != null)
                    _group.NotifyToggleChanged(this);
            }
        }

        public GameEvent? Toggled { get; set; } = new GameEvent();

        public bool IsFocusable { get; set; } = true;

        /// <summary>Optional sprite shown while checked (via the OverrideTexture slot).</summary>
        public string? CheckedSpritePath { get; set; }

        [Ignore]
        private Texture2D? _checkedTexture;
        private string? _checkedResolvedPath;

        /// <summary>
        /// Sets the checked state; fires <see cref="Toggled"/> once, only when
        /// the state actually changed.
        /// </summary>
        public void SetChecked(bool value)
        {
            if(value == _checked)
                return;

            if(_group != null && !_group.CanSetChecked(this, value))
                return;

            _checked = value;
            UpdateVisualState();
            Toggled?.Invoke();
            _group?.NotifyToggleChanged(this);
        }

        public void UpdateVisualState(float deltaTime = 0f)
        {
            var selectable = Selectable;
            if(selectable == null)
                return;

            selectable.IsSelected = _checked;
            var sprite = gameObject?.GetComponent<SpriteComponent>();
            selectable.Apply(sprite, isHovered, isClicked, !isEnabled || !IsActive, _checked, deltaTime);
        }

        public void RefreshSelectableVisual(float deltaTime) => UpdateVisualState(deltaTime);

        public override void OnEnabled()
        {
            base.OnEnabled();
            UpdateVisualState();
        }

        /// <summary>Focus activation (Submit on the focused toggle): flip the state.</summary>
        public void ActivateByFocus() => SetChecked(!Checked);

        public void ResolveWidgetTextures(ContentManager cm)
        {
            Selectable?.ResolveStateTextures(cm);

            if(cm == null || string.IsNullOrWhiteSpace(CheckedSpritePath))
                return;

            if(_checkedTexture != null && string.Equals(CheckedSpritePath, _checkedResolvedPath, StringComparison.Ordinal))
                return;

            try
            {
                string relativePath = AssetManager.GetContentRelativePath(CheckedSpritePath, AssetType.Texture);
                _checkedTexture = cm.Load<Texture2D>(relativePath);
                _checkedResolvedPath = CheckedSpritePath;
            }
            catch(Exception ex)
            {
                Log.Error($"[UIToggleComponent] Failed to load checked sprite '{CheckedSpritePath}': {ex.Message}");
                _checkedTexture = null;
            }
        }

        public void DrawOverlay(SpriteBatch sb, TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, Rectangle? clip)
        {
            var sprite = gameObject?.GetComponent<SpriteComponent>();
            if(sprite == null)
                return;

            // With a shared selectable attached, the selectable layer owns the
            // override slot; the legacy checked sprite is only a fallback for
            // the selected state when the selectable authors no selected sprite.
            var selectable = Selectable;
            if(selectable != null)
            {
                if(selectable.CurrentVisualState == UISelectableVisualState.Selected &&
                   _checkedTexture != null && string.IsNullOrWhiteSpace(selectable.SelectedSprite))
                {
                    sprite.OverrideTexture = _checkedTexture;
                }
                return;
            }

            // The checked visual rides the sprite's existing override slot the
            // canvas render pass reads; without an authored checked sprite the
            // authored presentation is kept.
            sprite.OverrideTexture = _checked && _checkedTexture != null ? _checkedTexture : null;
        }
    }
}
