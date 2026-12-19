using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Text;

namespace Engine.Core.ECS.Components.UI
{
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
    }
}
