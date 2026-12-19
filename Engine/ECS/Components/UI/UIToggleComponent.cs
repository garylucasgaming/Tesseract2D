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
    public class UIToggleComponent : UIElementComponent, IUIFocusable, IUIFocusActivatable
    {
        private bool _checked;

        public bool Checked
        {
            get => _checked;
            set => SetChecked(value);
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

            _checked = value;
            Toggled?.Invoke();
        }

        /// <summary>Focus activation (Submit on the focused toggle): flip the state.</summary>
        public void ActivateByFocus() => SetChecked(!Checked);

        public void ResolveWidgetTextures(ContentManager cm)
        {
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

            // The checked visual rides the sprite's existing override slot the
            // canvas render pass reads; without an authored checked sprite the
            // authored presentation is kept.
            sprite.OverrideTexture = _checked && _checkedTexture != null ? _checkedTexture : null;
        }
    }
}
