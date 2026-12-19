using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using System;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>Direction a progress bar's fill grows in (doc 35 sec. 3.5).</summary>
    public enum UIFillDirection
    {
        LeftToRight,
        RightToLeft,
        TopToBottom,
        BottomToTop
    }

    /// <summary>
    /// Pure fill math (doc 35 sec. 3.5), shared by the progress bar and the
    /// slider: the authored rect, a 0..1 fraction and a fill direction yield
    /// the fill's top-left and size. Testable headless.
    /// </summary>
    public static class UIProgressBarMath
    {
        public static float FractionOf(float min, float max, float value)
        {
            float range = max - min;
            if(range <= 0f)
                return 0f;

            return Math.Clamp((value - min) / range, 0f, 1f);
        }

        public static void ComputeFillRect(Vector2 topLeft, Vector2 size, float fraction,
            UIFillDirection direction, out Vector2 fillTopLeft, out Vector2 fillSize)
        {
            fraction = Math.Clamp(fraction, 0f, 1f);

            switch(direction)
            {
                case UIFillDirection.RightToLeft:
                    fillTopLeft = topLeft + new Vector2(size.X * (1f - fraction), 0f);
                    fillSize = new Vector2(size.X * fraction, size.Y);
                    break;

                case UIFillDirection.TopToBottom:
                    fillTopLeft = topLeft;
                    fillSize = new Vector2(size.X, size.Y * fraction);
                    break;

                case UIFillDirection.BottomToTop:
                    fillTopLeft = topLeft + new Vector2(0f, size.Y * (1f - fraction));
                    fillSize = new Vector2(size.X, size.Y * fraction);
                    break;

                default: // LeftToRight
                    fillTopLeft = topLeft;
                    fillSize = new Vector2(size.X * fraction, size.Y);
                    break;
            }
        }
    }

    /// <summary>
    /// Doc 35 sec. 3.5: presentation-only progress bar. Owns only its visual
    /// state (Value/Min/Max, fill direction, optional fill sprite + tint);
    /// gameplay systems write <see cref="Value"/> and stay decoupled. The
    /// element's own sprite (if any) is the track, drawn by the canvas's
    /// normal sprite pass; the fill rides the same SpriteBatch through
    /// <see cref="UIWidgetRendering"/> after it.
    /// </summary>
    public class UIProgressBarComponent : UIElementComponent
    {
        private float _value;

        public float Min { get; set; }

        public float Max { get; set; } = 100f;

        /// <summary>Raw progress value; clamped into [Min, Max] by the setter.</summary>
        public float Value
        {
            get => _value;
            set => _value = Math.Clamp(value, MathF.Min(Min, Max), MathF.Max(Min, Max));
        }

        /// <summary>The clamped 0..1 fill fraction.</summary>
        public float Fraction => UIProgressBarMath.FractionOf(Min, Max, _value);

        public UIFillDirection FillDirection { get; set; } = UIFillDirection.LeftToRight;

        /// <summary>Optional fill texture; without one the fill is a tinted white-pixel rect.</summary>
        public string? FillSpritePath { get; set; }

        /// <summary>Fill tint (serialized 0-255 RGB contract).</summary>
        public Vector3 FillColor { get; set; } = new Vector3(255f, 255f, 255f);

        [Ignore]
        private Texture2D? _fillTexture;
        private string? _fillResolvedPath;

        /// <summary>Resolves <see cref="FillSpritePath"/> through the canvas's ContentManager (load pass).</summary>
        public void ResolveWidgetTextures(ContentManager cm)
        {
            if(cm == null)
                return;

            if(string.IsNullOrWhiteSpace(FillSpritePath))
                return;

            if(_fillTexture != null && string.Equals(FillSpritePath, _fillResolvedPath, StringComparison.Ordinal))
                return;

            try
            {
                string relativePath = AssetManager.GetContentRelativePath(FillSpritePath, AssetType.Texture);
                _fillTexture = cm.Load<Texture2D>(relativePath);
                _fillResolvedPath = FillSpritePath;
            }
            catch(Exception ex)
            {
                Log.Error($"[UIProgressBarComponent] Failed to load fill sprite '{FillSpritePath}': {ex.Message}");
                _fillTexture = null; // not cached as resolved; the next load pass retries
            }
        }

        /// <summary>Called by the canvas render pass after the element's own sprite/label drew.</summary>
        public void DrawOverlay(SpriteBatch sb, TransformComponent transform, Vector2 drawPosition,
            in UICanvasScreenLayout layout, Rectangle? clip)
        {
            UICanvasLayoutMath.GetElementRect(transform, drawPosition, layout, out var topLeft, out var size);
            UIProgressBarMath.ComputeFillRect(topLeft, size, Fraction, FillDirection, out var fillTopLeft, out var fillSize);

            var texture = _fillTexture ?? UIWidgetRendering.GetWhitePixel(sb.GraphicsDevice);
            var color = SpriteColor.FromRgb255(FillColor);
            UIWidgetRendering.DrawRect(sb, texture, fillTopLeft, fillSize, color, clip);
        }
    }
}
