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

        // Alignment/overflow/fit are opted-in. Defaults match the legacy
        // single-DrawString path exactly.
        private UITextHorizontalAlignment _horizontalAlignment = UITextHorizontalAlignment.Left;
        private UITextVerticalAlignment _verticalAlignment = UITextVerticalAlignment.Top;
        private UITextOverflow _textOverflow = UITextOverflow.Visible;
        private bool _fitToWidth = false;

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

        // Cached aligned/overflow-resolved render plan (only used when a
        // non-legacy alignment/overflow/fit option is authored).
        private bool _renderPlanCacheValid;
        private string? _renderPlanCacheText;
        private SpriteFont? _renderPlanCacheFont;
        private float _renderPlanCacheSpacing;
        private bool _renderPlanCacheWrap;
        private float _renderPlanCacheWrapWidth;
        private UITextOverflow _renderPlanCacheOverflow;
        private float _renderPlanCacheElementWidth;
        private float _renderPlanCacheElementHeight;
        private UITextHorizontalAlignment _renderPlanCacheAlignment;
        private UILabelRenderPlan? _renderPlanCache;

        // Cached FitToWidth shrink factor.
        private bool _fitCacheValid;
        private string? _fitCacheText;
        private SpriteFont? _fitCacheFont;
        private float _fitCacheSpacing;
        private float _fitCacheWidth;
        private float _fitCacheFactor = 1f;

        public LabelComponent()
        {
            // Labels are presentation-only by default: they draw but do not
            // steal pointer input from controls underneath.
            RaycastTarget = false;
        }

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
        /// Horizontal placement of the text inside the element rect.
        /// Default <see cref="UITextHorizontalAlignment.Left"/> keeps the
        /// legacy render path untouched.
        /// </summary>
        public UITextHorizontalAlignment HorizontalAlignment
        {
            get => _horizontalAlignment;
            set => _horizontalAlignment = value;
        }

        /// <summary>
        /// Vertical placement of the text block inside the element rect.
        /// Default <see cref="UITextVerticalAlignment.Top"/> keeps the legacy
        /// render path untouched.
        /// </summary>
        public UITextVerticalAlignment VerticalAlignment
        {
            get => _verticalAlignment;
            set => _verticalAlignment = value;
        }

        /// <summary>
        /// How text exceeding the element rect is treated. Default
        /// <see cref="UITextOverflow.Visible"/> keeps the legacy render path.
        /// </summary>
        public UITextOverflow TextOverflow
        {
            get => _textOverflow;
            set => _textOverflow = value;
        }

        /// <summary>
        /// When true (and wrapping is off), uniformly shrinks the text scale so
        /// the widest line fits the element rect width. Default false.
        /// </summary>
        public bool FitToWidth
        {
            get => _fitToWidth;
            set => _fitToWidth = value;
        }

        /// <summary>True when any non-legacy alignment/overflow/fit option is active.</summary>
        [Browsable(false)]
        [IgnoreAttribute]
        public bool HasCustomTextLayout =>
            _horizontalAlignment != UITextHorizontalAlignment.Left ||
            _verticalAlignment != UITextVerticalAlignment.Top ||
            _textOverflow != UITextOverflow.Visible ||
            _fitToWidth;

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

        /// <summary>Drops the cached draw lines/plans (e.g. after the font changed).</summary>
        public void InvalidateDrawCache()
        {
            _drawCacheValid = false;
            _renderPlanCacheValid = false;
            _fitCacheValid = false;
        }

        /// <summary>
        /// Cached aligned/overflow-resolved draw plan for the non-legacy
        /// alignment/overflow path. Widths/heights are in font units.
        /// </summary>
        public UILabelRenderPlan GetRenderPlan(SpriteFont? font, bool wrapText, float wrapWidthFontUnits,
            UITextOverflow overflow, float elementWidthFontUnits, float elementHeightFontUnits,
            UITextHorizontalAlignment horizontalAlignment)
        {
            float fontSpacing = font?.Spacing ?? 0f;
            if(_renderPlanCacheValid &&
               ReferenceEquals(_renderPlanCacheText, _text) &&
               ReferenceEquals(_renderPlanCacheFont, font) &&
               _renderPlanCacheSpacing == fontSpacing &&
               _renderPlanCacheWrap == wrapText &&
               _renderPlanCacheWrapWidth == wrapWidthFontUnits &&
               _renderPlanCacheOverflow == overflow &&
               _renderPlanCacheElementWidth == elementWidthFontUnits &&
               _renderPlanCacheElementHeight == elementHeightFontUnits &&
               _renderPlanCacheAlignment == horizontalAlignment)
                return _renderPlanCache!;

            _renderPlanCacheText = _text;
            _renderPlanCacheFont = font;
            _renderPlanCacheSpacing = fontSpacing;
            _renderPlanCacheWrap = wrapText;
            _renderPlanCacheWrapWidth = wrapWidthFontUnits;
            _renderPlanCacheOverflow = overflow;
            _renderPlanCacheElementWidth = elementWidthFontUnits;
            _renderPlanCacheElementHeight = elementHeightFontUnits;
            _renderPlanCacheAlignment = horizontalAlignment;
            _renderPlanCache = UILabelTextLayout.BuildRenderPlan(font, _text, wrapText, wrapWidthFontUnits,
                overflow, elementWidthFontUnits, elementHeightFontUnits, horizontalAlignment);
            _renderPlanCacheValid = true;
            return _renderPlanCache;
        }

        /// <summary>
        /// Cached uniform shrink factor for FitToWidth: 1 when the widest line
        /// already fits, else availableWidthFontUnits / measuredWidth.
        /// </summary>
        public float GetFitScaleFactor(SpriteFont? font, float availableWidthFontUnits)
        {
            if(font == null || availableWidthFontUnits <= 0f)
                return 1f;

            float fontSpacing = font.Spacing;
            if(_fitCacheValid &&
               ReferenceEquals(_fitCacheText, _text) &&
               ReferenceEquals(_fitCacheFont, font) &&
               _fitCacheSpacing == fontSpacing &&
               _fitCacheWidth == availableWidthFontUnits)
                return _fitCacheFactor;

            float measured = UILabelTextLayout.MeasureMaxLineWidthFontUnits(font, _text);
            float factor = measured > availableWidthFontUnits && measured > 0f
                ? availableWidthFontUnits / measured
                : 1f;

            _fitCacheText = _text;
            _fitCacheFont = font;
            _fitCacheSpacing = fontSpacing;
            _fitCacheWidth = availableWidthFontUnits;
            _fitCacheFactor = factor;
            _fitCacheValid = true;
            return factor;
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
