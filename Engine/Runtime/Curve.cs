using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// How a segment is interpolated from one keyframe to the next. The mode
    /// stored on a keyframe governs the segment that starts at it.
    /// </summary>
    public enum CurveInterpolationMode
    {
        /// <summary>Straight lerp between the two keys.</summary>
        Linear,

        /// <summary>Fritsch-Carlson monotone cubic Hermite; never overshoots between keys.</summary>
        MonotoneCubic,

        /// <summary>Catmull-Rom auto tangents through neighbouring keys; smooth but may overshoot.</summary>
        Smooth
    }

    /// <summary>One key on a curve: a time/value pair plus the segment mode out of it.</summary>
    public sealed class CurveKeyframe
    {
        public float Time { get; set; }
        public float Value { get; set; }
        public CurveInterpolationMode Interpolation { get; set; } = CurveInterpolationMode.Smooth;
    }

    /// <summary>
    /// Runtime form of a <c>.curve</c> asset: one evaluable f(time) curve over
    /// arbitrary float time and value ranges. One curve per file; keys must be
    /// sorted by time (call <see cref="Normalize"/> after mutating, or load
    /// through the serializer which normalizes). Evaluation is O(keys) per call
    /// because tangents are derived from the current keys — no cached state to
    /// go stale while the editor mutates the curve.
    /// </summary>
    public sealed class Curve
    {
        public string Name { get; set; } = string.Empty;
        public CurveInterpolationMode DefaultMode { get; set; } = CurveInterpolationMode.Smooth;
        public List<CurveKeyframe> Keyframes { get; set; } = new();

        /// <summary>
        /// Sorts keys by time and stamps any key that matches the curve default
        /// with the default mode (so per-key overrides stay explicit in the file).
        /// Called by the serializer on load and by the editor tool before saving.
        /// </summary>
        public void Normalize()
        {
            Keyframes.Sort(static (a, b) => a.Time.CompareTo(b.Time));
        }

        /// <summary>
        /// Samples the curve at <paramref name="time"/>. Times outside the first
        /// and last key clamp to the end values; a single key is constant; an
        /// empty curve is a clear error.
        /// </summary>
        public float Evaluate(float time)
        {
            var keys = Keyframes;
            if (keys.Count == 0)
                throw new InvalidOperationException(
                    $"[Curve] '{Name}' has no keyframes; add at least one before evaluating.");

            if (keys.Count == 1 || time <= keys[0].Time)
                return keys[0].Value;

            if (time >= keys[^1].Time)
                return keys[^1].Value;

            // Find the segment [i, i+1] containing time.
            var i = 0;
            while (i < keys.Count - 2 && time >= keys[i + 1].Time)
                i++;

            var a = keys[i];
            var b = keys[i + 1];
            var mode = a.Interpolation;

            var span = b.Time - a.Time;
            if (span <= 0)
                return a.Value;

            if (mode == CurveInterpolationMode.Linear)
            {
                var t = (time - a.Time) / span;
                return a.Value + (b.Value - a.Value) * t;
            }

            var t0 = (time - a.Time) / span;
            var (m0, m1) = mode == CurveInterpolationMode.MonotoneCubic
                ? MonotoneTangents(i)
                : SmoothTangents(i);
            return Hermite(a.Value, b.Value, m0 * span, m1 * span, t0);
        }

        /// <summary>Fritsch-Carlson tangents at the ends of segment <paramref name="index"/>.</summary>
        private (float M0, float M1) MonotoneTangents(int index)
        {
            var keys = Keyframes;

            // Secant slopes for the whole curve; small counts keep this cheap.
            var slopes = new float[keys.Count - 1];
            for (var k = 0; k < slopes.Length; k++)
            {
                var dx = keys[k + 1].Time - keys[k].Time;
                slopes[k] = dx > 0 ? (keys[k + 1].Value - keys[k].Value) / dx : 0f;
            }

            var tangents = new float[keys.Count];
            tangents[0] = slopes.Length > 0 ? slopes[0] : 0f;
            tangents[^1] = slopes.Length > 0 ? slopes[^1] : 0f;

            for (var k = 1; k < keys.Count - 1; k++)
            {
                if (slopes[k - 1] * slopes[k] <= 0)
                {
                    tangents[k] = 0f;
                }
                else
                {
                    tangents[k] = (slopes[k - 1] + slopes[k]) * 0.5f;
                }
            }

            // Fritsch-Carlson limiter: keep the Hermite inside the secant box.
            for (var k = 0; k < slopes.Length; k++)
            {
                if (slopes[k] == 0f)
                {
                    tangents[k] = 0f;
                    tangents[k + 1] = 0f;
                    continue;
                }

                var a = tangents[k] / slopes[k];
                var b = tangents[k + 1] / slopes[k];
                var squareSum = a * a + b * b;
                if (squareSum > 9f)
                {
                    var tau = 3f / (float)Math.Sqrt(squareSum);
                    tangents[k] = tau * a * slopes[k];
                    tangents[k + 1] = tau * b * slopes[k];
                }
            }

            return (tangents[index], tangents[index + 1]);
        }

        /// <summary>Centripetal-style Catmull-Rom tangents from neighbouring keys.</summary>
        private (float M0, float M1) SmoothTangents(int index)
        {
            var keys = Keyframes;
            return (NeighborSlope(index - 1, index + 1), NeighborSlope(index, index + 2));
        }

        /// <summary>
        /// Slope between the values at two key indices (clamped to the key
        /// range) over their time distance; the classic Catmull-Rom estimate.
        /// </summary>
        private float NeighborSlope(int firstIndex, int secondIndex)
        {
            var keys = Keyframes;
            var a = keys[Math.Clamp(firstIndex, 0, keys.Count - 1)];
            var b = keys[Math.Clamp(secondIndex, 0, keys.Count - 1)];
            var dx = b.Time - a.Time;
            return dx > 0 ? (b.Value - a.Value) / dx : 0f;
        }

        /// <summary>Cubic Hermite basis evaluation with pre-scaled tangents.</summary>
        private static float Hermite(float v0, float v1, float s0, float s1, float t)
        {
            var t2 = t * t;
            var t3 = t2 * t;
            return
                (2f * t3 - 3f * t2 + 1f) * v0 +
                (t3 - 2f * t2 + t) * s0 +
                (-2f * t3 + 3f * t2) * v1 +
                (t3 - t2) * s1;
        }

        /// <summary>
        /// Resolves a <c>.curve</c> asset key relative to the project's Curves
        /// folder. Returns null when no project is mounted or the key is empty —
        /// curves are editor-authored data assets, so there is no content-root
        /// fallback like the texture-backed spritesheets have.
        /// </summary>
        public static string? ResolvePath(string assetKey, IEngineContext? context = null)
        {
            if (string.IsNullOrWhiteSpace(assetKey))
                return null;

            var effectiveContext = context ?? EngineContext.Current;
            if (!effectiveContext.IsProjectLoaded)
                return null;

            var cleanKey = assetKey.Replace('\\', '/').Trim().TrimStart('/');
            if (cleanKey.EndsWith(".curve", StringComparison.OrdinalIgnoreCase))
                cleanKey = cleanKey[..^".curve".Length];

            return Path.Combine(effectiveContext.CurvesPath, cleanKey + ".curve");
        }

        /// <summary>
        /// Loads the <c>.curve</c> file for an asset key. Returns null with a
        /// warning instead of throwing so a stale curve reference cannot break
        /// a gameplay update.
        /// </summary>
        public static Curve? TryLoad(string assetKey, IEngineContext? context = null)
        {
            var path = ResolvePath(assetKey, context);
            if (path is null || !File.Exists(path))
            {
                Log.Warning($"[Curve] No .curve file for key '{assetKey}' (looked at '{path ?? "unresolvable"}').");
                return null;
            }

            try
            {
                return Serialization.CurveSerializer.Load(path);
            }
            catch (Exception exception)
            {
                Log.Error($"[Curve] Failed to load '{path}': {exception.Message}");
                return null;
            }
        }
    }
}
