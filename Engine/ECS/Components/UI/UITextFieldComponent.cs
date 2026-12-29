using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Text;
using FieldContentKind = Engine.Core.ECS.Components.UI.ContentKind;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>Validation/content filter applied to <see cref="UITextFieldComponent"/> input.</summary>
    public enum ContentKind
    {
        /// <summary>No content restriction (legacy default).</summary>
        Standard,
        /// <summary>Digits with an optional leading minus sign.</summary>
        Integer,
        /// <summary>Digits with an optional leading minus and a single decimal point.</summary>
        Decimal,
        /// <summary>ASCII/Unicode letters and digits only.</summary>
        Alphanumeric,
        /// <summary>Letters, spaces, apostrophes, hyphens and periods.</summary>
        Name,
        /// <summary>Email-like characters with at most one at-sign.</summary>
        Email,
        /// <summary>Any printable character; display is masked like <see cref="UITextFieldComponent.IsPassword"/>.</summary>
        Password,
        /// <summary>Digits only.</summary>
        Pin,
    }

    /// <summary>
    /// Single-line text input built on the existing <see cref="LabelComponent"/>
    /// / <see cref="SpriteFont"/> canvas pipeline (no rich-text spans or
    /// dynamic atlas assumptions). The inherited <see cref="LabelComponent.Text"/>
    /// is the rendered display text (masked when <see cref="IsPassword"/> is
    /// set, or the placeholder while <see cref="Value"/> is empty); the authored
    /// content lives in <see cref="Value"/>.
    /// </summary>
    public class UITextFieldComponent : LabelComponent, IUIFocusable
    {
        private string _value = "";
        private int _caretIndex;
        private int _selectionAnchor;
        private int _maxLength;
        private bool _readOnly;
        private bool _isPassword;
        private char _passwordMaskCharacter = '*';
        private string _placeholder = "";
        private FieldContentKind _contentKind = FieldContentKind.Standard;
        private const float CaretThickness = 2f;
        private static readonly Color SelectionHighlightColor = new Color((byte)80, (byte)140, (byte)255, (byte)128);

        /// <summary>
        /// Visual focus state synced by the owning canvas's render pass; drives
        /// the placeholder visibility and the caret/selection overlay. Runtime
        /// state only (never serialized).
        /// </summary>
        [Ignore]
        public bool IsFocused { get; private set; }

        /// <summary>True by default; authoring false removes the field from focus navigation.</summary>
        public bool IsFocusable { get; set; } = true;

        /// <summary>Whether the field edits its value. Caret/selection still move while read-only.</summary>
        public bool ReadOnly
        {
            get => _readOnly;
            set => _readOnly = value;
        }

        /// <summary>Maximum character count; 0 (default) means unlimited.</summary>
        public int MaxLength
        {
            get => _maxLength;
            set
            {
                int next = Math.Max(0, value);
                if(next == _maxLength)
                    return;

                _maxLength = next;
                if(_maxLength > 0 && _value.Length > _maxLength)
                    Value = _value.Substring(0, _maxLength);
                else
                    ClampCaret();
            }
        }

        /// <summary>
        /// Content validation filter applied while editing. Defaults to
        /// <see cref="ContentKind"/> <c>Standard</c> so existing fields behave unchanged.
        /// </summary>
        public FieldContentKind ContentKind
        {
            get => _contentKind;
            set
            {
                if(_contentKind == value)
                    return;

                _contentKind = value;
                string cleaned = FilterWholeValue(_value, out bool rejected);
                if(cleaned != _value)
                {
                    _value = cleaned;
                    ClampCaret();
                    RefreshDisplayText();
                    ValueChanged?.Invoke();
                }
                else
                {
                    RefreshDisplayText();
                }

                if(rejected)
                    ValidationFailed?.Invoke();
            }
        }

        /// <summary>When true the display text is one mask character per value character.</summary>
        public bool IsPassword
        {
            get => _isPassword;
            set
            {
                if(_isPassword == value)
                    return;
                _isPassword = value;
                RefreshDisplayText();
            }
        }

        /// <summary>Character drawn per value character while <see cref="IsPassword"/> is true.</summary>
        public char PasswordMaskCharacter
        {
            get => _passwordMaskCharacter;
            set
            {
                char next = value == '\0' ? '*' : value;
                if(_passwordMaskCharacter == next)
                    return;
                _passwordMaskCharacter = next;
                RefreshDisplayText();
            }
        }

        /// <summary>Text shown through the label pipeline while <see cref="Value"/> is empty.</summary>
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

        /// <summary>The authored (unmasked) field content.</summary>
        public string Value
        {
            get => _value;
            set
            {
                string next = SanitizeSingleLine(value ?? "");
                next = FilterWholeValue(next, out bool rejected);
                if(_maxLength > 0 && next.Length > _maxLength)
                    next = next.Substring(0, _maxLength);

                if(next == _value)
                {
                    ClampCaret();
                    RefreshDisplayText();
                    if(rejected)
                        ValidationFailed?.Invoke();
                    return;
                }

                _value = next;
                _caretIndex = _value.Length;
                _selectionAnchor = _caretIndex;
                RefreshDisplayText();
                ValueChanged?.Invoke();
                if(rejected)
                    ValidationFailed?.Invoke();
            }
        }

        /// <summary>Caret position in the raw <see cref="Value"/> (0..Value.Length).</summary>
        public int CaretIndex
        {
            get => _caretIndex;
            set
            {
                int clamped = Math.Clamp(value, 0, _value.Length);
                _caretIndex = clamped;
                _selectionAnchor = clamped;
            }
        }

        /// <summary>Anchor of the current selection; equals the caret when nothing is selected.</summary>
        public int SelectionAnchor => _selectionAnchor;

        /// <summary>Start of the selected range (min of caret and anchor).</summary>
        public int SelectionStart => Math.Min(_caretIndex, _selectionAnchor);

        /// <summary>Length of the selected range.</summary>
        public int SelectionLength => Math.Abs(_caretIndex - _selectionAnchor);

        /// <summary>True when a non-empty range is selected.</summary>
        public bool HasSelection => _caretIndex != _selectionAnchor;

        /// <summary>The currently selected slice of <see cref="Value"/>.</summary>
        public string SelectedText => HasSelection
            ? _value.Substring(SelectionStart, SelectionLength)
            : "";

        /// <summary>Fired once per actual <see cref="Value"/> change.</summary>
        public GameEvent? ValueChanged { get; set; } = new GameEvent();

        /// <summary>Fired when Enter reaches the focused field.</summary>
        public GameEvent? Submitted { get; set; } = new GameEvent();

        /// <summary>Fired when Escape reaches the focused field.</summary>
        public GameEvent? EditingCancelled { get; set; } = new GameEvent();

        /// <summary>Fired when typed, pasted, or assigned content is rejected by <see cref="ContentKind"/>.</summary>
        public GameEvent? ValidationFailed { get; set; } = new GameEvent();

        public UITextFieldComponent()
        {
            // A text field is pointer-interactive (unlike its presentation-only
            // label base), so hit-testing/focus hover can land on it.
            RaycastTarget = true;
        }

        /// <summary>
        /// Updates the cached focus visual state (called by the canvas render
        /// pass before the label draws). Focus itself still lives on
        /// <see cref="UICanvasComponent.FocusedElement"/>.
        /// </summary>
        public void SyncFocusState(bool focused)
        {
            if(IsFocused == focused)
                return;
            IsFocused = focused;
            RefreshDisplayText();
        }

        /// <summary>
        /// Draws the selection highlight and caret through the canvas's
        /// SpriteBatch, matching the label's SpriteFont scale/layout math and
        /// clipping to the scroll-view viewport via <see cref="UIWidgetRendering.DrawRect"/>.
        /// </summary>
        public void DrawOverlay(SpriteBatch sb, TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, Rectangle? clip, UICanvasComponent canvas)
        {
            if(!IsFocused)
                return;

            var font = Font;
            if(font == null || canvas == null)
                return;

            float textScale = UICanvasLayoutMath.ComputeTextScale(
                TextSize, canvas.TextScaleBase, canvas.TextScaleRelativeToFont, font.LineSpacing);
            Vector2 fontScale = new Vector2(textScale) * transform.Scale * layout.Scale;
            if(fontScale.X <= 0f || fontScale.Y <= 0f)
                return;

            string display = ShouldMaskDisplay ? new string(_passwordMaskCharacter, _value.Length) : _value;
            Vector2 textTopLeft;
            if(!HasCustomTextLayout)
            {
                textTopLeft = drawPosition - transform.OriginVector * fontScale;
            }
            else
            {
                // Inherit the label's element-rect alignment/fit so caret and
                // selection stay over the drawn text when alignment is authored.
                float elementWidth = transform.SizeX * transform.ScaleX * layout.Scale.X;
                float elementHeight = transform.SizeY * transform.ScaleY * layout.Scale.Y;
                Vector2 elementTopLeft = drawPosition - transform.OriginVector * layout.Scale;
                if(FitToWidth && !WrapText && elementWidth > 0f)
                {
                    float fitFactor = GetFitScaleFactor(font, elementWidth / fontScale.X);
                    if(fitFactor != 1f)
                        fontScale *= fitFactor;
                }

                string sanitized = string.IsNullOrEmpty(display)
                    ? ""
                    : UILabelTextLayout.Sanitize(font, display, out _);
                float displayWidth = sanitized.Length > 0
                    ? font.MeasureString(sanitized).X * fontScale.X
                    : 0f;
                Vector2 alignOffset = UILabelTextLayout.ComputeAlignmentOffset(
                    elementWidth, elementHeight, displayWidth, font.LineSpacing * fontScale.Y,
                    HorizontalAlignment, VerticalAlignment);
                textTopLeft = elementTopLeft + alignOffset;
            }

            float textHeight = font.LineSpacing * fontScale.Y;
            var pixel = UIWidgetRendering.GetWhitePixel(sb.GraphicsDevice);

            if(HasSelection)
            {
                int start = SelectionStart;
                int length = SelectionLength;
                float startX = MeasurePrefix(font, display, start) * fontScale.X;
                float endX = MeasurePrefix(font, display, start + length) * fontScale.X;
                UIWidgetRendering.DrawRect(sb, pixel,
                    new Vector2(textTopLeft.X + startX, textTopLeft.Y),
                    new Vector2(endX - startX, textHeight),
                    SelectionHighlightColor, clip);
            }

            float caretX = textTopLeft.X + MeasurePrefix(font, display, _caretIndex) * fontScale.X;
            float caretWidth = MathF.Max(1f, CaretThickness * layout.Scale.X);
            UIWidgetRendering.DrawRect(sb, pixel,
                new Vector2(caretX, textTopLeft.Y),
                new Vector2(caretWidth, textHeight),
                new Color(TextColor.X, TextColor.Y, TextColor.Z), clip);
        }

        private static float MeasurePrefix(SpriteFont font, string display, int count)
        {
            int clamped = Math.Clamp(count, 0, display.Length);
            if(clamped == 0)
                return 0f;

            string prefix = UILabelTextLayout.Sanitize(font, display.Substring(0, clamped), out _);
            return prefix.Length == 0 ? 0f : font.MeasureString(prefix).X;
        }

        /// <summary>Sets the content through the same path as the <see cref="Value"/> setter.</summary>
        public void SetValue(string text) => Value = text ?? "";

        /// <summary>Clears the value and puts the caret at the start.</summary>
        public void Clear() => Value = "";

        /// <summary>Replaces the current selection (or inserts at the caret), respecting ReadOnly/MaxLength.</summary>
        public void InsertText(string? text)
        {
            if(_readOnly || string.IsNullOrEmpty(text))
                return;

            string filtered = SanitizeTypedText(text);
            if(filtered.Length == 0)
                return;

            int insertIndex = _caretIndex;
            string baseValue = _value;
            if(HasSelection)
            {
                int start = SelectionStart;
                int length = SelectionLength;
                baseValue = _value.Remove(start, length);
                insertIndex = start;
            }

            filtered = FilterInsertedText(baseValue, insertIndex, filtered, out bool rejected);
            if(filtered.Length == 0)
            {
                if(rejected)
                    ValidationFailed?.Invoke();
                return;
            }

            if(HasSelection)
            {
                _value = baseValue;
                _caretIndex = insertIndex;
                _selectionAnchor = insertIndex;
            }

            if(_maxLength > 0)
            {
                int remaining = _maxLength - _value.Length;
                if(remaining <= 0)
                {
                    ClampCaret();
                    RefreshDisplayText();
                    return;
                }

                if(filtered.Length > remaining)
                    filtered = filtered.Substring(0, remaining);
            }

            _value = _value.Insert(_caretIndex, filtered);
            _caretIndex += filtered.Length;
            _selectionAnchor = _caretIndex;
            RefreshDisplayText();
            ValueChanged?.Invoke();
            if(rejected)
                ValidationFailed?.Invoke();
        }

        /// <summary>Deletes the selection, or the character before the caret.</summary>
        public void Backspace()
        {
            if(_readOnly)
                return;

            if(HasSelection)
            {
                DeleteSelectionAndFire();
                return;
            }

            if(_caretIndex <= 0)
                return;

            int removeIndex = _caretIndex - 1;
            _value = _value.Remove(removeIndex, 1);
            _caretIndex = removeIndex;
            _selectionAnchor = removeIndex;
            RefreshDisplayText();
            ValueChanged?.Invoke();
        }

        /// <summary>Deletes the selection, or the character at the caret.</summary>
        public void DeleteForward()
        {
            if(_readOnly)
                return;

            if(HasSelection)
            {
                DeleteSelectionAndFire();
                return;
            }

            if(_caretIndex >= _value.Length)
                return;

            _value = _value.Remove(_caretIndex, 1);
            RefreshDisplayText();
            ValueChanged?.Invoke();
        }

        /// <summary>
        /// Moves the caret left. With <paramref name="extendSelection"/> the
        /// old caret becomes the selection anchor; without it a live selection
        /// collapses to its start. <paramref name="byWord"/> jumps by word.
        /// </summary>
        public void MoveCaretLeft(bool extendSelection = false, bool byWord = false)
        {
            if(!extendSelection && HasSelection)
            {
                SetCaret(SelectionStart, extendSelection: false);
                return;
            }

            int next = byWord
                ? FindPreviousWordBoundary(_value, _caretIndex)
                : Math.Max(0, _caretIndex - 1);
            SetCaret(next, extendSelection);
        }

        /// <summary>Moves the caret right (see <see cref="MoveCaretLeft"/> for selection semantics).</summary>
        public void MoveCaretRight(bool extendSelection = false, bool byWord = false)
        {
            if(!extendSelection && HasSelection)
            {
                SetCaret(SelectionStart + SelectionLength, extendSelection: false);
                return;
            }

            int next = byWord
                ? FindNextWordBoundary(_value, _caretIndex)
                : Math.Min(_value.Length, _caretIndex + 1);
            SetCaret(next, extendSelection);
        }

        public void MoveCaretToStart(bool extendSelection = false) => SetCaret(0, extendSelection);

        public void MoveCaretToEnd(bool extendSelection = false) => SetCaret(_value.Length, extendSelection);

        public void SelectAll()
        {
            _selectionAnchor = 0;
            _caretIndex = _value.Length;
        }

        public void ClearSelection() => _selectionAnchor = _caretIndex;

        public void SelectRange(int start, int length)
        {
            int clampedStart = Math.Clamp(start, 0, _value.Length);
            int clampedEnd = Math.Clamp(clampedStart + Math.Max(0, length), clampedStart, _value.Length);
            _selectionAnchor = clampedStart;
            _caretIndex = clampedEnd;
        }

        /// <summary>Raises <see cref="Submitted"/> (Enter handling for the focused field).</summary>
        public void Submit() => Submitted?.Invoke();

        /// <summary>Collapses any selection and raises <see cref="EditingCancelled"/> (Escape handling).</summary>
        public void CancelEditing()
        {
            ClearSelection();
            EditingCancelled?.Invoke();
        }

        private void SetCaret(int index, bool extendSelection)
        {
            int clamped = Math.Clamp(index, 0, _value.Length);
            if(!extendSelection)
                _selectionAnchor = clamped;
            _caretIndex = clamped;
        }

        private void ClampCaret()
        {
            _caretIndex = Math.Clamp(_caretIndex, 0, _value.Length);
            _selectionAnchor = Math.Clamp(_selectionAnchor, 0, _value.Length);
        }

        private void DeleteSelectionAndFire()
        {
            int start = SelectionStart;
            int length = SelectionLength;
            _value = _value.Remove(start, length);
            _caretIndex = start;
            _selectionAnchor = start;
            RefreshDisplayText();
            ValueChanged?.Invoke();
        }

        private void RefreshDisplayText()
        {
            string display;
            if(_value.Length == 0)
                display = IsFocused ? "" : _placeholder;
            else if(ShouldMaskDisplay)
                display = new string(_passwordMaskCharacter, _value.Length);
            else
                display = _value;

            base.Text = display;
        }

        private bool ShouldMaskDisplay => _isPassword || _contentKind == FieldContentKind.Password;

        private string FilterWholeValue(string text, out bool rejected)
        {
            rejected = false;
            if(string.IsNullOrEmpty(text) || _contentKind == FieldContentKind.Standard)
                return text ?? "";

            var sb = new StringBuilder(text.Length);
            foreach(char c in text)
            {
                if(IsCharAllowedAt(_contentKind, c, sb, sb.Length))
                    sb.Append(c);
                else
                    rejected = true;
            }
            return sb.ToString();
        }

        private string FilterInsertedText(string baseValue, int insertIndex, string text, out bool rejected)
        {
            rejected = false;
            if(string.IsNullOrEmpty(text) || _contentKind == FieldContentKind.Standard)
                return text ?? "";

            // Return the accepted slice only; existing characters stay untouched.
            var inserted = new StringBuilder();
            var context = new StringBuilder(baseValue.Length + text.Length);
            context.Append(baseValue, 0, insertIndex);
            foreach(char c in text)
            {
                if(IsCharAllowedAt(_contentKind, c, context, context.Length))
                {
                    context.Append(c);
                    inserted.Append(c);
                }
                else
                {
                    rejected = true;
                }
            }
            return inserted.ToString();
        }

        private static bool ContainsChar(StringBuilder sb, char value)
        {
            for(int i = 0; i < sb.Length; i++)
            {
                if(sb[i] == value)
                    return true;
            }
            return false;
        }

        private static bool IsCharAllowedAt(FieldContentKind kind, char c, StringBuilder current, int position)
        {
            switch(kind)
            {
                case FieldContentKind.Standard:
                    return true;
                case FieldContentKind.Integer:
                    if(char.IsDigit(c))
                        return true;
                    return c == '-' && position == 0 && !ContainsChar(current, '-');
                case FieldContentKind.Decimal:
                    if(char.IsDigit(c))
                        return true;
                    if(c == '-')
                        return position == 0 && !ContainsChar(current, '-');
                    return c == '.' && !ContainsChar(current, '.');
                case FieldContentKind.Alphanumeric:
                    return char.IsLetterOrDigit(c);
                case FieldContentKind.Name:
                    return char.IsLetter(c) || c == ' ' || c == '\'' || c == '-' || c == '.';
                case FieldContentKind.Email:
                    if(char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '%' || c == '+' || c == '-')
                        return true;
                    return c == '@' && !ContainsChar(current, '@');
                case FieldContentKind.Password:
                    return c >= ' ' && c != '\u007f';
                case FieldContentKind.Pin:
                    return char.IsDigit(c);
                default:
                    return true;
            }
        }

        private static string SanitizeSingleLine(string text)
        {
            if(string.IsNullOrEmpty(text))
                return "";

            var sb = new StringBuilder(text.Length);
            foreach(char c in text)
            {
                if(c == '\r' || c == '\n' || c == '\t' || c == '\0')
                    continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string SanitizeTypedText(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach(char c in text)
            {
                if(c < ' ' || c == '\u007f')
                    continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static int FindPreviousWordBoundary(string text, int index)
        {
            int i = Math.Clamp(index, 0, text.Length);
            while(i > 0 && char.IsWhiteSpace(text[i - 1]))
                i--;
            while(i > 0 && !char.IsWhiteSpace(text[i - 1]))
                i--;
            return i;
        }

        private static int FindNextWordBoundary(string text, int index)
        {
            int i = Math.Clamp(index, 0, text.Length);
            while(i < text.Length && char.IsWhiteSpace(text[i]))
                i++;
            while(i < text.Length && !char.IsWhiteSpace(text[i]))
                i++;
            return i;
        }
    }
}
