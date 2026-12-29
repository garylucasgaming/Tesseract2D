using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Text;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>Horizontal placement of label text inside the element rect.</summary>
    public enum UITextHorizontalAlignment
    {
        /// <summary>Legacy default: text starts at the element's left edge.</summary>
        Left,
        Center,
        Right
    }

    /// <summary>Vertical placement of the label text block inside the element rect.</summary>
    public enum UITextVerticalAlignment
    {
        /// <summary>Legacy default: text starts at the element's top edge.</summary>
        Top,
        Middle,
        Bottom
    }

    /// <summary>How label text that exceeds the element rect is handled.</summary>
    public enum UITextOverflow
    {
        /// <summary>Legacy default: draw the full text, even past the element rect.</summary>
        Visible,
        /// <summary>Trim text to the element rect (glyph-boundary clipping).</summary>
        Clip,
        /// <summary>Truncate overflowing text and mark it with an ellipsis.</summary>
        Ellipsis
    }

    /// <summary>One prepared draw line: text plus its left offset from the element rect, in font units.</summary>
    public readonly struct UILabelRenderLine
    {
        public UILabelRenderLine(string text, float offsetXFontUnits)
        {
            Text = text ?? "";
            OffsetXFontUnits = offsetXFontUnits;
        }

        public string Text { get; }
        public float OffsetXFontUnits { get; }
    }

    /// <summary>Prepared label draw lines and their measured maximum width, in font units.</summary>
    public sealed class UILabelRenderPlan
    {
        public static readonly UILabelRenderPlan Empty = new(Array.Empty<UILabelRenderLine>(), 0f);

        public UILabelRenderPlan(UILabelRenderLine[] lines, float maxLineWidthFontUnits)
        {
            Lines = lines ?? Array.Empty<UILabelRenderLine>();
            MaxLineWidthFontUnits = maxLineWidthFontUnits;
        }

        public UILabelRenderLine[] Lines { get; }
        public float MaxLineWidthFontUnits { get; }
    }

    /// <summary>
    /// doc 35 sec. 3.3: draw-time text preparation for labels.
    ///
    /// Two jobs, both pure and cacheable (LabelComponent caches the result and
    /// only rebuilds when the text/font/scale/width inputs actually change):
    ///
    /// 1. Missing-glyph safety. A MonoGame SpriteFont without a
    ///    <see cref="SpriteFont.DefaultCharacter"/> throws ArgumentException
    ///    from MeasureString/DrawString for any character it does not contain,
    ///    which used to blank the whole label (or worse, abort the frame).
    ///    Here an unresolvable character falls back to the font's default
    ///    character when it has one, else to a space when the font has one,
    ///    else it is dropped -- the remaining text always renders.
    ///
    /// 2. Word wrapping. When wrapping is enabled, the text is broken into
    ///    lines that fit a maximum width measured in font units (the caller
    ///    converts its authored local-unit width through the active text
    ///    scale; the transform/layout scale factors cancel in that
    ///    conversion).
    ///
    /// 3. Alignment and overflow. <see cref="BuildRenderPlan"/> optionally
    ///    aligns each line in the element rect and trims (Clip) or ellipsizes
    ///    (Ellipsis) lines that exceed the rect. SpriteFont has no public
    ///    per-glyph sprite API, so clipping resolves at glyph boundaries
    ///    (whole characters only).
    /// </summary>
    public static class UILabelTextLayout
    {
        /// <summary>
        /// Prepares the strings to draw for a label. Returns <c>null</c> when
        /// the text can be drawn exactly as authored (nothing to sanitize, no
        /// wrapping engaged) -- the caller then takes the legacy single
        /// DrawString path unchanged.
        /// </summary>
        /// <param name="font">The loaded label font.</param>
        /// <param name="text">The authored label text.</param>
        /// <param name="wrapText">Whether wrapping is enabled.</param>
        /// <param name="maxWidthFontUnits">Maximum line width in font units (&lt;= 0 disables wrapping).</param>
        public static string[]? PrepareDrawLines(SpriteFont? font, string? text, bool wrapText, float maxWidthFontUnits)
        {
            if(font == null || string.IsNullOrEmpty(text))
                return null;

            var sanitized = Sanitize(font, text, out bool sanitizedChanged);
            bool wrap = wrapText && maxWidthFontUnits > 0f;

            if(!sanitizedChanged && !wrap)
                return null; // legacy path: draw the authored text as-is

            return wrap ? Wrap(font, sanitized, maxWidthFontUnits) : new[] { sanitized };
        }

        /// <summary>
        /// Replaces every character the font cannot resolve with a fallback
        /// (default character, else a space, else dropped). A font with a
        /// <see cref="SpriteFont.DefaultCharacter"/> needs no substitution:
        /// MonoGame resolves unresolvable characters to it in both measure and
        /// draw. Returns the text and whether it was modified.
        /// </summary>
        public static string Sanitize(SpriteFont font, string text, out bool changed)
        {
            changed = false;
            if(font.DefaultCharacter.HasValue)
                return text;

            var known = new HashSet<char>(font.Characters);
            bool hasSpace = known.Contains(' ');

            var sb = new StringBuilder(text.Length);
            foreach(var c in text)
            {
                // Newlines never need a glyph: MonoGame's MeasureString and
                // DrawString special-case them as line breaks.
                if(c == '\n' || c == '\r' || known.Contains(c))
                {
                    sb.Append(c);
                    continue;
                }

                changed = true;
                if(hasSpace)
                    sb.Append(' '); // keep word separation visible
                // else: drop the character; the rest still renders
            }

            return changed ? sb.ToString() : text;
        }

        /// <summary>
        /// Greedy word wrap measured with <see cref="SpriteFont.MeasureString"/>.
        /// Spaces are separators (never start a line); an explicit '\n' is a
        /// hard break; a single word wider than the maximum is broken by
        /// characters so nothing overflows forever.
        /// </summary>
        public static string[] Wrap(SpriteFont font, string text, float maxWidthFontUnits)
        {
            var lines = new List<string>();
            var current = new StringBuilder();
            int index = 0;

            while(index < text.Length)
            {
                if(text[index] == '\n')
                {
                    lines.Add(current.ToString());
                    current.Clear();
                    index++;
                    continue;
                }
                if(text[index] == ' ')
                {
                    index++; // separators never start or end a line
                    continue;
                }

                int wordStart = index;
                while(index < text.Length && text[index] != ' ' && text[index] != '\n')
                    index++;
                var word = text.Substring(wordStart, index - wordStart);

                if(current.Length == 0)
                {
                    AppendFitting(font, current, word, maxWidthFontUnits, lines);
                }
                else
                {
                    var candidate = current.ToString() + " " + word;
                    if(font.MeasureString(candidate).X <= maxWidthFontUnits)
                        current.Append(' ').Append(word);
                    else
                    {
                        lines.Add(current.ToString());
                        current.Clear();
                        AppendFitting(font, current, word, maxWidthFontUnits, lines);
                    }
                }
            }

            lines.Add(current.ToString());
            return lines.ToArray();
        }

        /// <summary>Appends a word to the line, hard-breaking by characters when it alone overflows.</summary>
        private static void AppendFitting(SpriteFont font, StringBuilder current, string word, float maxWidthFontUnits, List<string> lines)
        {
            foreach(var c in word)
            {
                if(current.Length > 0 && font.MeasureString(current.ToString() + c).X > maxWidthFontUnits)
                {
                    lines.Add(current.ToString());
                    current.Clear();
                }
                current.Append(c);
            }
        }

        /// <summary>
        /// Builds the full aligned/overflow-resolved draw plan for a label.
        /// Widths/heights are in font units (element screen size divided by
        /// the final font scale). Returns an empty plan for null font or empty
        /// text. <c>Visible</c> keeps every line (alignment offsets are still
        /// applied); <c>Clip</c> trims lines/characters to the element rect;
        /// <c>Ellipsis</c> truncates each overflowing line and marks vertical
        /// truncation on the last visible line.
        /// </summary>
        public static UILabelRenderPlan BuildRenderPlan(SpriteFont? font, string? text, bool wrapText,
            float wrapWidthFontUnits, UITextOverflow overflow, float elementWidthFontUnits,
            float elementHeightFontUnits, UITextHorizontalAlignment horizontalAlignment)
        {
            if(font == null || string.IsNullOrEmpty(text))
                return UILabelRenderPlan.Empty;

            string sanitized = Sanitize(font, text, out _);
            string[] sourceLines = wrapText && wrapWidthFontUnits > 0f
                ? Wrap(font, sanitized, wrapWidthFontUnits)
                : SplitLines(sanitized);

            if(overflow == UITextOverflow.Ellipsis)
            {
                for(int i = 0; i < sourceLines.Length; i++)
                {
                    if(elementWidthFontUnits > 0f)
                        sourceLines[i] = EllipsizeCore(font, sourceLines[i], elementWidthFontUnits, forceEllipsis: false);
                }

                int maxLines = GetMaxVisibleLines(font, sourceLines.Length, elementHeightFontUnits);
                if(maxLines < sourceLines.Length)
                {
                    if(maxLines <= 0)
                    {
                        sourceLines = Array.Empty<string>();
                    }
                    else
                    {
                        string last = sourceLines[maxLines - 1];
                        if(elementWidthFontUnits > 0f)
                            last = EllipsizeCore(font, last, elementWidthFontUnits, forceEllipsis: true);
                        else
                            last += ResolveEllipsis(font);

                        var trimmed = new string[maxLines];
                        Array.Copy(sourceLines, trimmed, maxLines - 1);
                        trimmed[maxLines - 1] = last;
                        sourceLines = trimmed;
                    }
                }

                var ellipsisLines = new UILabelRenderLine[sourceLines.Length];
                float ellipsisMax = 0f;
                for(int i = 0; i < sourceLines.Length; i++)
                {
                    float lineWidth = sourceLines[i].Length > 0 ? font.MeasureString(sourceLines[i]).X : 0f;
                    ellipsisMax = MathF.Max(ellipsisMax, lineWidth);
                    ellipsisLines[i] = new UILabelRenderLine(sourceLines[i],
                        GetAlignedStart(elementWidthFontUnits, lineWidth, horizontalAlignment));
                }
                return new UILabelRenderPlan(ellipsisLines, ellipsisMax);
            }

            int visibleLineCount = overflow == UITextOverflow.Clip
                ? Math.Min(sourceLines.Length, GetMaxVisibleLines(font, sourceLines.Length, elementHeightFontUnits))
                : sourceLines.Length;

            var renderLines = new UILabelRenderLine[visibleLineCount];
            float maxWidth = 0f;
            for(int i = 0; i < visibleLineCount; i++)
            {
                string line = sourceLines[i];
                float lineWidth = line.Length > 0 ? font.MeasureString(line).X : 0f;
                float offset = GetAlignedStart(elementWidthFontUnits, lineWidth, horizontalAlignment);

                if(overflow == UITextOverflow.Clip && elementWidthFontUnits > 0f && lineWidth > 0f)
                {
                    // The aligned line spans [offset, offset + lineWidth] in
                    // element-local font units; keep only glyphs fully inside
                    // the element window [0, elementWidth].
                    string visible = ClipLineToWindow(font, line, -offset,
                        elementWidthFontUnits - offset, out float droppedPrefix);
                    offset += droppedPrefix;
                    line = visible;
                    if(visible.Length > 0)
                        maxWidth = MathF.Max(maxWidth, font.MeasureString(visible).X);
                }
                else if(overflow != UITextOverflow.Clip)
                {
                    maxWidth = MathF.Max(maxWidth, lineWidth);
                }

                renderLines[i] = new UILabelRenderLine(line, offset);
            }

            return new UILabelRenderPlan(renderLines, maxWidth);
        }

        /// <summary>
        /// Offset from the element rect's top-left to the text block's
        /// top-left for the requested horizontal/vertical alignment. Zero
        /// sized axes stay at zero (no alignment shift without a rect).
        /// </summary>
        public static Vector2 ComputeAlignmentOffset(float elementWidth, float elementHeight,
            float textWidth, float textHeight, UITextHorizontalAlignment horizontal,
            UITextVerticalAlignment vertical)
        {
            float x = elementWidth > 0f
                ? horizontal switch
                {
                    UITextHorizontalAlignment.Center => (elementWidth - textWidth) * 0.5f,
                    UITextHorizontalAlignment.Right => elementWidth - textWidth,
                    _ => 0f
                }
                : 0f;

            float y = elementHeight > 0f
                ? vertical switch
                {
                    UITextVerticalAlignment.Middle => (elementHeight - textHeight) * 0.5f,
                    UITextVerticalAlignment.Bottom => elementHeight - textHeight,
                    _ => 0f
                }
                : 0f;

            return new Vector2(x, y);
        }

        /// <summary>True when the font can draw <paramref name="c"/> directly or via its DefaultCharacter.</summary>
        public static bool CanRender(SpriteFont font, char c)
        {
            if(font == null)
                return false;
            if(font.DefaultCharacter.HasValue)
                return true;
            foreach(var known in font.Characters)
            {
                if(known == c)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// The longest prefix of <paramref name="text"/> that fits
        /// <paramref name="maxWidthFontUnits"/> (empty when nothing fits).
        /// </summary>
        public static string TakeFittingPrefix(SpriteFont? font, string? text, float maxWidthFontUnits)
        {
            if(font == null || string.IsNullOrEmpty(text))
                return "";
            string sanitized = Sanitize(font, text, out _);
            return TakeFittingPrefixCore(font, sanitized, maxWidthFontUnits);
        }

        private static string TakeFittingPrefixCore(SpriteFont font, string text, float maxWidthFontUnits)
        {
            if(string.IsNullOrEmpty(text) || maxWidthFontUnits <= 0f)
                return "";

            int low = 0;
            int high = text.Length;
            while(low < high)
            {
                int mid = (low + high + 1) / 2;
                if(font.MeasureString(text.Substring(0, mid)).X <= maxWidthFontUnits + 0.0001f)
                    low = mid;
                else
                    high = mid - 1;
            }
            return text.Substring(0, low);
        }

        /// <summary>
        /// Truncates <paramref name="text"/> to fit <paramref name="maxWidthFontUnits"/>,
        /// appending an ellipsis (Unicode ellipsis when the font has it, else
        /// three periods, else no marker) when truncation occurs.
        /// </summary>
        public static string Ellipsize(SpriteFont? font, string? text, float maxWidthFontUnits)
        {
            if(font == null || string.IsNullOrEmpty(text))
                return text ?? "";
            string sanitized = Sanitize(font, text, out _);
            return EllipsizeCore(font, sanitized, maxWidthFontUnits, forceEllipsis: false);
        }

        private static string EllipsizeCore(SpriteFont font, string text, float maxWidthFontUnits, bool forceEllipsis)
        {
            if(string.IsNullOrEmpty(text))
                return forceEllipsis ? ResolveEllipsis(font) : "";

            if(!forceEllipsis && (maxWidthFontUnits <= 0f || font.MeasureString(text).X <= maxWidthFontUnits + 0.0001f))
                return text;

            string ellipsis = ResolveEllipsis(font);
            if(maxWidthFontUnits <= 0f)
                return forceEllipsis ? text + ellipsis : text;
            if(ellipsis.Length == 0)
                return TakeFittingPrefixCore(font, text, maxWidthFontUnits);

            float ellipsisWidth = font.MeasureString(ellipsis).X;
            if(ellipsisWidth > maxWidthFontUnits + 0.0001f)
                return "";

            for(int cut = text.Length; cut >= 0; cut--)
            {
                string candidate = (cut == text.Length ? text : text.Substring(0, cut)) + ellipsis;
                if(font.MeasureString(candidate).X <= maxWidthFontUnits + 0.0001f)
                    return candidate;
            }
            return ellipsis;
        }

        private static string ResolveEllipsis(SpriteFont font)
        {
            if(CanRender(font, '\u2026'))
                return "\u2026";
            if(CanRender(font, '.'))
                return "...";
            return "";
        }

        /// <summary>
        /// Returns the substring of <paramref name="line"/> whose glyphs lie
        /// fully inside the horizontal window [windowLeft, windowRight]
        /// relative to the line's start, plus the width of the dropped
        /// prefix (so the caller can reposition the visible slice).
        /// </summary>
        public static string ClipLineToWindow(SpriteFont font, string line,
            float windowLeftFontUnits, float windowRightFontUnits, out float droppedPrefixFontUnits)
        {
            droppedPrefixFontUnits = 0f;
            if(font == null || string.IsNullOrEmpty(line) || windowRightFontUnits < windowLeftFontUnits)
                return "";

            float fullWidth = font.MeasureString(line).X;
            if(windowLeftFontUnits <= 0f && fullWidth <= windowRightFontUnits + 0.0001f)
                return line;

            var prefix = new StringBuilder(line.Length);
            var kept = new StringBuilder(line.Length);
            float previousWidth = 0f;
            bool started = false;

            for(int i = 0; i < line.Length; i++)
            {
                prefix.Append(line[i]);
                float endWidth = font.MeasureString(prefix.ToString()).X;
                if(previousWidth >= windowLeftFontUnits - 0.0001f &&
                   endWidth <= windowRightFontUnits + 0.0001f)
                {
                    if(!started)
                    {
                        droppedPrefixFontUnits = previousWidth;
                        started = true;
                    }
                    kept.Append(line[i]);
                }
                previousWidth = endWidth;
            }

            return kept.ToString();
        }

        /// <summary>
        /// Maximum single-line width of <paramref name="text"/> (split on
        /// explicit newlines), in font units. Used by FitToWidth.
        /// </summary>
        public static float MeasureMaxLineWidthFontUnits(SpriteFont? font, string? text)
        {
            if(font == null || string.IsNullOrEmpty(text))
                return 0f;

            string sanitized = Sanitize(font, text, out _);
            float max = 0f;
            foreach(var line in SplitLines(sanitized))
            {
                if(line.Length == 0)
                    continue;
                max = MathF.Max(max, font.MeasureString(line).X);
            }
            return max;
        }

        private static string[] SplitLines(string text)
        {
            var lines = new List<string>();
            int start = 0;
            for(int i = 0; i < text.Length; i++)
            {
                if(text[i] != '\n')
                    continue;
                int end = i > start && text[i - 1] == '\r' ? i - 1 : i;
                lines.Add(text.Substring(start, end - start));
                start = i + 1;
            }
            int lastEnd = text.Length;
            if(lastEnd > start && text[lastEnd - 1] == '\r')
                lastEnd--;
            lines.Add(text.Substring(start, lastEnd - start));
            return lines.ToArray();
        }

        private static int GetMaxVisibleLines(SpriteFont font, int lineCount, float elementHeightFontUnits)
        {
            if(elementHeightFontUnits <= 0f || font.LineSpacing <= 0f)
                return lineCount;
            int fit = (int)MathF.Floor((elementHeightFontUnits + 0.0001f) / font.LineSpacing);
            return Math.Clamp(fit, 0, lineCount);
        }

        private static float GetAlignedStart(float elementWidthFontUnits, float lineWidthFontUnits,
            UITextHorizontalAlignment alignment)
        {
            if(elementWidthFontUnits <= 0f)
                return 0f;
            return alignment switch
            {
                UITextHorizontalAlignment.Center => (elementWidthFontUnits - lineWidthFontUnits) * 0.5f,
                UITextHorizontalAlignment.Right => elementWidthFontUnits - lineWidthFontUnits,
                _ => 0f
            };
        }
    }
}
