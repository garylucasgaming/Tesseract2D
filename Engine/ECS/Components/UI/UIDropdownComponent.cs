using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// SpriteFont-based dropdown built on the existing <see cref="LabelComponent"/>
    /// canvas pipeline (no rich-text spans or TextMeshPro assumptions). The
    /// element's label renders the selected option (or <see cref="Placeholder"/>
    /// while nothing is selected); the option popup rides the canvas's
    /// SpriteBatch through <see cref="UIWidgetRendering.DrawWidgetOverlays"/>.
    /// Focusable (open/close/select via Submit and directional keys) and
    /// pointer-interactive (click the header to toggle, click a row to select,
    /// click outside to close). Inert when no options are authored.
    /// </summary>
    public class UIDropdownComponent : LabelComponent, IUIFocusable, IUIFocusActivatable, IUISelectableVisual
    {
        private List<string> _options = new();
        private int _selectedIndex = -1;
        private string _placeholder = "";
        private bool _isOpen;
        private int _highlightedIndex = -1;
        private UISelectableComponent? _selectable;

        /// <summary>
        /// Optional shared selectable visual layer (attached to the same
        /// GameObject) driving the header's hover/pressed/disabled/selected
        /// visuals. Inert when unauthored.
        /// </summary>
        [Browsable(false)]
        [Ignore]
        public UISelectableComponent? Selectable
        {
            get => _selectable ?? gameObject?.GetComponent<UISelectableComponent>();
            set => _selectable = value;
        }

        public void UpdateVisualState(float deltaTime = 0f)
        {
            var selectable = Selectable;
            if(selectable == null)
                return;

            var sprite = gameObject?.GetComponent<SpriteComponent>();
            selectable.Apply(sprite, isHovered, isClicked, !isEnabled || !IsActive, _isOpen, deltaTime);
        }

        public void RefreshSelectableVisual(float deltaTime) => UpdateVisualState(deltaTime);

        public void ResolveWidgetTextures(ContentManager cm)
        {
            Selectable?.ResolveStateTextures(cm);
        }

        /// <summary>Selectable option labels (serialized).</summary>
        public List<string> Options
        {
            get => _options;
            set
            {
                _options = value ?? new List<string>();
                if(_selectedIndex >= _options.Count)
                    _selectedIndex = _options.Count > 0 ? _options.Count - 1 : -1;
                if(_highlightedIndex >= _options.Count)
                    _highlightedIndex = _options.Count > 0 ? 0 : -1;
                RefreshDisplayText();
            }
        }

        /// <summary>Index of the selected option, or -1 when nothing is selected (placeholder shown).</summary>
        public int SelectedIndex
        {
            get => _selectedIndex;
            set => SetSelectedIndex(value);
        }

        /// <summary>Current selected option text (serialized alias of <see cref="SelectedIndex"/>).</summary>
        public string Value
        {
            get => _selectedIndex >= 0 && _selectedIndex < _options.Count ? _options[_selectedIndex] ?? "" : "";
            set => SetSelectedValue(value);
        }

        /// <summary>Convenience alias for <see cref="Value"/> (not serialized separately).</summary>
        [Browsable(false)]
        [Ignore]
        public string SelectedValue
        {
            get => Value;
            set => Value = value;
        }

        /// <summary>Text shown through the label pipeline while nothing is selected.</summary>
        public string Placeholder
        {
            get => _placeholder;
            set
            {
                string next = value ?? "";
                if(_placeholder == next)
                    return;
                _placeholder = next;
                RefreshDisplayText();
            }
        }

        /// <summary>True by default; authoring false removes the dropdown from focus navigation.</summary>
        public bool IsFocusable { get; set; } = true;

        /// <summary>Height of one popup row in authored local units; 0 (default) uses the element's own height.</summary>
        public float OptionHeight { get; set; }

        /// <summary>Popup background color (0-255 RGB).</summary>
        public Vector3 BackgroundColor { get; set; } = new Vector3(40f, 40f, 46f);

        /// <summary>Highlighted option row color (0-255 RGB).</summary>
        public Vector3 HighlightColor { get; set; } = new Vector3(70f, 130f, 230f);

        /// <summary>Fired once per actual selection change.</summary>
        public GameEvent? ValueChanged { get; set; } = new GameEvent();

        /// <summary>Fired when the popup opens.</summary>
        public GameEvent? Opened { get; set; } = new GameEvent();

        /// <summary>Fired when the popup closes.</summary>
        public GameEvent? Closed { get; set; } = new GameEvent();

        /// <summary>Runtime popup open state (never serialized).</summary>
        [Browsable(false)]
        [Ignore]
        public bool IsOpen => _isOpen;

        /// <summary>Runtime highlighted popup row (keyboard/hover), -1 while closed.</summary>
        [Browsable(false)]
        [Ignore]
        public int HighlightedIndex => _highlightedIndex;

        public UIDropdownComponent()
        {
            // A dropdown is pointer-interactive (unlike its presentation-only
            // label base), so hit-testing/focus hover can land on it.
            RaycastTarget = true;
        }

        /// <summary>Opens the popup (no-op when already open or no options are authored).</summary>
        public void Open()
        {
            if(_isOpen || _options.Count == 0)
                return;

            _isOpen = true;
            _highlightedIndex = _selectedIndex >= 0 && _selectedIndex < _options.Count ? _selectedIndex : 0;
            UpdateVisualState();
            Opened?.Invoke();
        }

        /// <summary>Closes the popup without changing the selection.</summary>
        public void Close()
        {
            if(!_isOpen)
                return;

            _isOpen = false;
            _highlightedIndex = -1;
            UpdateVisualState();
            Closed?.Invoke();
        }

        /// <summary>Toggles the popup open state.</summary>
        public void ToggleOpen()
        {
            if(_isOpen)
                Close();
            else
                Open();
        }

        /// <summary>
        /// Selects <paramref name="index"/> (-1 clears the selection). Fires
        /// <see cref="ValueChanged"/> once per actual change.
        /// </summary>
        public void SetSelectedIndex(int index)
        {
            int normalized = index >= 0 && index < _options.Count ? index : -1;
            if(normalized == _selectedIndex)
            {
                RefreshDisplayText();
                return;
            }

            _selectedIndex = normalized;
            RefreshDisplayText();
            ValueChanged?.Invoke();
        }

        /// <summary>Selects the first option matching <paramref name="value"/>; unmatched clears the selection.</summary>
        public void SetSelectedValue(string? value)
        {
            int index = -1;
            if(!string.IsNullOrEmpty(value) && _options.Count > 0)
                index = _options.IndexOf(value);
            SetSelectedIndex(index);
        }

        /// <summary>
        /// Focus activation (Submit on the focused dropdown): opens when
        /// closed, commits the highlighted row and closes when open.
        /// </summary>
        public void ActivateByFocus()
        {
            if(_isOpen)
            {
                if(_highlightedIndex >= 0 && _highlightedIndex < _options.Count)
                    SetSelectedIndex(_highlightedIndex);
                Close();
            }
            else
            {
                Open();
            }
        }

        /// <summary>
        /// While focused, Up/Down move the highlighted row (open) or step
        /// the selection (closed) instead of moving focus. Left/Right are
        /// left to focus navigation. Returns true when the edge was consumed.
        /// </summary>
        public bool TryConsumeDirection(UIFocusDirection direction)
        {
            if(direction != UIFocusDirection.Up && direction != UIFocusDirection.Down)
                return false;

            int delta = direction == UIFocusDirection.Down ? 1 : -1;
            if(_options.Count == 0)
                return false;

            if(_isOpen)
            {
                int current = _highlightedIndex >= 0 && _highlightedIndex < _options.Count ? _highlightedIndex : 0;
                _highlightedIndex = WrapIndex(current + delta, _options.Count);
                return true;
            }

            int selected = _selectedIndex >= 0 && _selectedIndex < _options.Count ? _selectedIndex : -1;
            int next = selected < 0
                ? (delta > 0 ? 0 : _options.Count - 1)
                : WrapIndex(selected + delta, _options.Count);
            SetSelectedIndex(next);
            return true;
        }

        /// <summary>
        /// Closes the popup as a cancel action (Escape on the focused
        /// dropdown). Returns true when an open popup consumed the cancel.
        /// </summary>
        public bool CancelOpen()
        {
            if(!_isOpen)
                return false;

            Close();
            return true;
        }

        /// <summary>Screen-space height of one popup row for the current transform/layout.</summary>
        public float GetPopupRowHeight(TransformComponent transform, in UICanvasScreenLayout layout)
        {
            float scaleY = MathF.Abs(transform.ScaleY * layout.Scale.Y);
            float localHeight = OptionHeight > 0f ? OptionHeight : MathF.Max(1f, transform.SizeY);
            return MathF.Max(1f, localHeight * scaleY);
        }

        /// <summary>
        /// Hit-tests the open popup's option rows against a pointer in screen
        /// pixels. <paramref name="topLeft"/> / <paramref name="size"/> are the
        /// element's own header rect.
        /// </summary>
        public bool TryHitTestOption(Vector2 pointer, Vector2 topLeft, Vector2 size, float rowHeight,
            out int optionIndex)
        {
            optionIndex = -1;
            if(!_isOpen || _options.Count == 0 || rowHeight <= 0f)
                return false;

            float popupTop = topLeft.Y + size.Y;
            if(pointer.X < topLeft.X || pointer.X > topLeft.X + size.X)
                return false;

            float localY = pointer.Y - popupTop;
            if(localY < 0f || localY >= rowHeight * _options.Count)
                return false;

            optionIndex = Math.Clamp((int)(localY / rowHeight), 0, _options.Count - 1);
            return true;
        }

        /// <summary>Pointer press on the dropdown: header toggles, an option row selects and closes.</summary>
        public void HandlePointerPress(Vector2 pointer, Vector2 topLeft, Vector2 size, float rowHeight)
        {
            bool onHeader = pointer.X >= topLeft.X && pointer.X <= topLeft.X + size.X &&
                            pointer.Y >= topLeft.Y && pointer.Y <= topLeft.Y + size.Y;
            if(onHeader)
            {
                ToggleOpen();
                return;
            }

            if(TryHitTestOption(pointer, topLeft, size, rowHeight, out int optionIndex))
            {
                SetSelectedIndex(optionIndex);
                Close();
            }
        }

        /// <summary>Pointer hover over an open popup updates the highlighted row.</summary>
        public void HandlePointerHover(Vector2 pointer, Vector2 topLeft, Vector2 size, float rowHeight)
        {
            if(!_isOpen)
                return;

            if(TryHitTestOption(pointer, topLeft, size, rowHeight, out int optionIndex))
                _highlightedIndex = optionIndex;
        }

        /// <summary>
        /// Draws the option popup through the canvas's SpriteBatch after the
        /// header label drew. Text uses the label's SpriteFont and the same
        /// scale math as the label pass; missing glyphs are sanitized via
        /// <see cref="UILabelTextLayout.Sanitize"/>.
        /// </summary>
        public void DrawOverlay(SpriteBatch sb, TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, Rectangle? clip, UICanvasComponent? canvas)
        {
            if(!_isOpen)
                return;

            int count = _options.Count;
            if(count == 0)
                return;

            UICanvasLayoutMath.GetElementRect(transform, drawPosition, layout, out var topLeft, out var size);
            float rowHeight = GetPopupRowHeight(transform, layout);
            float popupTop = topLeft.Y + size.Y;
            float popupHeight = rowHeight * count;
            var pixel = UIWidgetRendering.GetWhitePixel(sb.GraphicsDevice);

            UIWidgetRendering.DrawRect(sb, pixel,
                new Vector2(topLeft.X, popupTop), new Vector2(size.X, popupHeight),
                SpriteColor.FromRgb255(BackgroundColor), clip);

            var font = Font;
            if(font == null || canvas == null)
                return;

            float textScale = UICanvasLayoutMath.ComputeTextScale(
                TextSize, canvas.TextScaleBase, canvas.TextScaleRelativeToFont, font.LineSpacing);
            Vector2 fontScale = new Vector2(textScale) * transform.Scale * layout.Scale;
            if(fontScale.X <= 0f || fontScale.Y <= 0f)
                return;

            var textColor = new Color(TextColor.X, TextColor.Y, TextColor.Z);
            var highlightColor = SpriteColor.FromRgb255(HighlightColor);
            float paddingX = 4f * MathF.Abs(transform.ScaleX * layout.Scale.X);

            for(int i = 0; i < count; i++)
            {
                float rowTop = popupTop + i * rowHeight;
                var rowRect = new Rectangle(
                    (int)MathF.Floor(topLeft.X), (int)MathF.Floor(rowTop),
                    Math.Max(0, (int)MathF.Ceiling(size.X)), Math.Max(0, (int)MathF.Ceiling(rowHeight)));
                if(clip is Rectangle clipRect && !rowRect.Intersects(clipRect))
                    continue;

                if(i == _highlightedIndex)
                {
                    UIWidgetRendering.DrawRect(sb, pixel,
                        new Vector2(topLeft.X, rowTop), new Vector2(size.X, rowHeight),
                        highlightColor, clip);
                }

                string text = _options[i] ?? "";
                if(text.Length == 0)
                    continue;

                string safeText = UILabelTextLayout.Sanitize(font, text, out _);
                if(safeText.Length == 0)
                    continue;

                float textHeight = font.LineSpacing * fontScale.Y;
                Vector2 textPosition = new Vector2(
                    topLeft.X + paddingX,
                    rowTop + MathF.Max(0f, (rowHeight - textHeight) * 0.5f));
                sb.DrawString(font, safeText, textPosition, textColor,
                    0f, Vector2.Zero, fontScale, SpriteEffects.None, 0f);
            }
        }

        private void RefreshDisplayText()
        {
            base.Text = _selectedIndex >= 0 && _selectedIndex < _options.Count
                ? _options[_selectedIndex] ?? ""
                : _placeholder;
        }

        private static int WrapIndex(int index, int count)
        {
            if(count <= 0)
                return -1;
            int wrapped = index % count;
            return wrapped < 0 ? wrapped + count : wrapped;
        }
    }
}
