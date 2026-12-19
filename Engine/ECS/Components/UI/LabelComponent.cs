using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Components.UI
{
    public class LabelComponent : UIElementComponent
    {

        private string _text = "";
        private SpriteFont? _font;
        private string _fontAssetPath = "";
        private float _size = 12;
        private bool _useKerning = false;
        private bool _isBold = false;
        private bool _isItalic = false;
        private Vector3 _textColor = new Vector3(255,255,255);

        // doc 35 sec. 3.3: font tracking/spacing applied to the loaded
        // SpriteFont once at font-load time (UICanvasComponent.LoadSprites
        // calls ApplyFontMetrics), NOT by walking the hierarchy every frame.
        // 0 (default) = leave the loaded font's own spacing untouched, so
        // existing scenes render exactly as before.
        private float _fontSpacing = 0f;

        // doc 35 sec. 3.3: wrapping. Both default inert (no wrap), so legacy
        // labels render unchanged.
        private bool _wrapText = false;
        private float _maxWidth = 0f;

        // doc 35 sec. 3.3: draw-text cache (sanitized + wrapped lines). Never
        // serialized: rebuilt by GetDrawLines whenever an input changes. The
        // key compares the text/font by reference (strings and SpriteFonts are
        // immutable/reloaded objects), so a cache hit does zero per-character
        // work per frame.
        private bool _drawCacheValid;
        private string? _drawCacheText;
        private SpriteFont? _drawCacheFont;
        private float _drawCacheSpacing;
        private float _drawCacheScale;
        private bool _drawCacheWrap;
        private float _drawCacheWidth;
        private string[]? _drawCacheLines;

        public string Text
        {
            get => _text;
            set => _text = value;
        }

        // GPU/font resource instance: never serialized; rebuilt from the
        // serialized FontAssetPath during asset loading.
        [Browsable(false)]
        [IgnoreAttribute]
        public SpriteFont? Font
        {
            get => _font;
            set => _font = value;
        }

        // doc 35 sec. 3.3: maximum line width for wrapping, in authored
        // canvas-local units (same space as the element transform). Used only
        // when WrapText is true; 0 falls back to the element transform's
        // SizeX as the wrap width.
        public float MaxWidth
        {
            get => _maxWidth;
            set => _maxWidth = value;
        }

        /// <summary>
        /// doc 35 sec. 3.3: when true, the label word-wraps to
        /// <see cref="MaxWidth"/> (or the element transform's SizeX when 0)
        /// instead of drawing a single unbounded line. Default false = the
        /// legacy single-line path, byte-for-byte unchanged.
        /// </summary>
        public bool WrapText
        {
            get => _wrapText;
            set => _wrapText = value;
        }

        /// <summary>
        /// doc 35 sec. 3.3: tracking (extra spacing, in native font pixels)
        /// applied to the loaded SpriteFont at font-load time. 0 (default)
        /// leaves the font's own spacing untouched. Applied via
        /// <see cref="ApplyFontMetrics"/> by the canvas's font load pass, and
        /// immediately here when the font is already loaded -- never per frame.
        /// Note: SpriteFont instances are shared through the ContentManager
        /// cache, so two labels on the same font asset with different values
        /// resolve to whichever was applied last at load time.
        /// </summary>
        public float FontSpacing
        {
            get => _fontSpacing;
            set
            {
                if(_fontSpacing == value)
                    return;
                _fontSpacing = value;
                // The font may already be loaded (a later SetText-style config
                // on a live label): apply immediately so the change takes
                // effect without waiting for the next font reload.
                ApplyFontMetrics();
            }
        }

        /// <summary>
        /// doc 35 sec. 3.3: applies the label's font metrics to its loaded
        /// SpriteFont. Called by the canvas's font load pass (once per actual
        /// font load) and by the FontSpacing setter. Idempotent: when the font
        /// already carries the requested spacing nothing is written, so
        /// repeated calls -- from hierarchy rebuilds, repeated config, or
        /// anything else -- never become a per-frame walk.
        /// </summary>
        public void ApplyFontMetrics()
        {
            var font = _font;
            if(font == null)
                return;

            // FontSpacing 0 = "leave the loaded font's own spacing" (legacy);
            // only an explicit non-zero tracking is written, and only when the
            // font doesn't already carry it.
            if(Math.Abs(_fontSpacing) > 0.0001f && Math.Abs(font.Spacing - _fontSpacing) > 0.0001f)
                font.Spacing = _fontSpacing;
        }

        /// <summary>
        /// doc 35 sec. 3.3: the lines to draw for the current text/font/state.
        /// Returns <c>null</c> when the authored text can be drawn as-is (the
        /// legacy single-DrawString path); otherwise an array of sanitized
        /// (missing-glyph-safe) and, when wrapping is enabled, wrapped lines.
        /// The result is cached against the exact inputs -- with unchanged
        /// inputs this does no per-character work per frame.
        /// </summary>
        public string[]? GetDrawLines(SpriteFont? font, float scale, bool wrapText, float maxWidthFontUnits)
        {
            float fontSpacing = font?.Spacing ?? 0f;
            if(_drawCacheValid &&
               ReferenceEquals(_drawCacheText, _text) &&
               ReferenceEquals(_drawCacheFont, font) &&
               _drawCacheSpacing == fontSpacing &&
               _drawCacheScale == scale &&
               _drawCacheWrap == wrapText &&
               _drawCacheWidth == maxWidthFontUnits)
                return _drawCacheLines;

            _drawCacheText = _text;
            _drawCacheFont = font;
            _drawCacheSpacing = fontSpacing;
            _drawCacheScale = scale;
            _drawCacheWrap = wrapText;
            _drawCacheWidth = maxWidthFontUnits;
            _drawCacheLines = UILabelTextLayout.PrepareDrawLines(font, _text, wrapText, maxWidthFontUnits);
            _drawCacheValid = true;
            return _drawCacheLines;
        }

        /// <summary>Drops the cached draw lines (e.g. after the font changed).</summary>
        public void InvalidateDrawCache()
        {
            _drawCacheValid = false;
        }

      public float TextSize
        {
            get => _size;
            set => _size = value;
        }

        public Vector3 TextColor
        {
            get => _textColor;
            set => _textColor = value;
        }
        public string FontAssetPath
        {
            get => _fontAssetPath;
            set
            {
                // BF29: a font asset change needs a reload pass (the SpriteFont
                // is loaded in the canvas's LoadSprites), so bump the owning
                // canvas's build version.
                if(_fontAssetPath == value)
                    return;
                _fontAssetPath = value;
                MarkOwnerCanvasDirty();

                // Load-pass gating: the canvas's font sweep in LoadSprites is
                // gated on the scene's ContentLoadVersion (same counter the
                // sprite/shader passes ride), so a font key change must bump it
                // or the gated sweep would never re-run for the new key.
                gameObject?.ContextScene?.Systems?.MarkContentLoadDirty();
            }
        }


        public void SetText(string text)
        {
            Text = text;
        }

        public void SetTextColor(Vector3 color)
        {
            TextColor = color;
        }

        public void SetTextSize(float size)
        {
            TextSize = size;
        }

    }
}
