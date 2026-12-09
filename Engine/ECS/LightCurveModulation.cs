using Engine.Core.Runtime;
using System;

namespace Engine.Core.ECS
{
    /// <summary>
    /// Per-light curve-modulation cache (LIGHTING_PLAN.md Phase 2). Resolves
    /// the light's <c>ModulationCurve</c> key once (builtin library first, then
    /// a <c>.curve</c> asset) and keeps the looping playback clock plus the
    /// latest sample, so the render pass reads a precomputed factor instead of
    /// re-resolving/re-evaluating per draw.
    ///
    /// Playback loops over the curve's authored time span (the last key's time
    /// is the period); evaluation outside the keys clamps, so a 1-second curve
    /// cycles once per second forever. No curve bound means the state is
    /// inactive and every factor is 1 (no modulation).
    /// </summary>
    public sealed class LightModulationState
    {
        // The key the current Curve was resolved from; a changed key
        // (inspector edit, deserialization) triggers a re-resolve.
        private string _curveKey = string.Empty;

        public Curve? Curve { get; private set; }

        /// <summary>Looping playback clock in curve-time units (seconds).</summary>
        public float Elapsed { get; private set; }

        /// <summary>Latest curve sample; 1 (neutral) while inactive.</summary>
        public float Sample { get; private set; } = 1f;

        /// <summary>True when a resolvable curve is bound; drives per-frame re-accumulation.</summary>
        public bool IsActive => Curve is not null;

        /// <summary>
        /// Re-resolves the curve when the key changed, advances the looping
        /// clock by <paramref name="deltaTime"/> and refreshes
        /// <see cref="Sample"/>. Called from the system's update half, not per
        /// draw.
        /// </summary>
        public void Update(string curveKey, float deltaTime, IEngineContext? context = null)
        {
            curveKey ??= string.Empty;
            if(!string.Equals(curveKey, _curveKey, StringComparison.Ordinal))
            {
                _curveKey = curveKey;
                Curve = LightCurveResolver.Resolve(curveKey, context);
                Elapsed = 0f;
            }

            if(Curve is not { } curve || curve.Keyframes.Count == 0)
            {
                Sample = 1f;
                return;
            }

            // Loop over the authored span; guard the degenerate zero-length
            // period (single key) so the modulo never divides by zero.
            float period = MathF.Max(curve.Keyframes[^1].Time, 1e-4f);
            Elapsed += deltaTime;
            Elapsed %= period;
            if(Elapsed < 0f)
                Elapsed += period;

            Sample = curve.Evaluate(Elapsed);
        }

        /// <summary>
        /// Maps the latest sample onto (intensity, radius) multipliers per the
        /// light's modulation mode. Inactive or non-negative-clamped: a sample
        /// below zero can only come from a user curve; intensity/radius
        /// multipliers are clamped at 0 so a dipping curve switches the light
        /// off instead of inverting the tint or drawing inside-out.
        /// </summary>
        public static (float IntensityFactor, float RadiusFactor) Factors(
            Components.LightModulationMode mode, float sample, bool active)
        {
            if(!active)
                return (1f, 1f);

            var clamped = MathF.Max(sample, 0f);
            return mode switch
            {
                Components.LightModulationMode.Intensity => (clamped, 1f),
                Components.LightModulationMode.Radius => (1f, clamped),
                Components.LightModulationMode.Both => (clamped, clamped),
                _ => (1f, 1f)
            };
        }
    }
}
