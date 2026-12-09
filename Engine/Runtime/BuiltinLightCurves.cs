using System;
using System.Collections.Generic;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Code-defined modulation curves for lights (LIGHTING_PLAN.md "Built-in
    /// curve library"). No engine-shipped <c>.curve</c> asset files: the
    /// instances are built in code once and shared read-only, so user curves
    /// keep the "one curve per file" decision while zero-authoring defaults
    /// still exist. Keys are resolved by <see cref="LightCurveResolver"/>,
    /// which tries this library first and falls back to <see cref="Curve.TryLoad"/>
    /// for project <c>.curve</c> assets.
    /// </summary>
    public static class BuiltinLightCurves
    {
        /// <summary>Asset-key prefix that selects the library instead of a .curve file.</summary>
        public const string Prefix = "builtin/";

        public const string SinePulseKey = Prefix + "sine-pulse";
        public const string FlickerKey = Prefix + "flicker";
        public const string FireKey = Prefix + "fire";

        // Built lazily and cached; instances are treated as immutable (the
        // evaluation path never mutates keyframes) so sharing them across
        // lights is safe.
        private static readonly Dictionary<string, Curve> Library = new(StringComparer.Ordinal);

        /// <summary>True when the key targets this library rather than a .curve asset.</summary>
        public static bool IsBuiltinKey(string? assetKey)
        {
            return assetKey is not null &&
                   assetKey.Trim().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns the library curve for a <c>builtin/*</c> key, or null when
        /// the key is not a known builtin name (the resolver then treats the
        /// key as a .curve asset key instead).
        /// </summary>
        public static Curve? TryGetBuiltin(string assetKey)
        {
            // Library names are matched case-insensitively so a typo'd key in
            // the inspector still resolves ("builtin/SINE-PULSE" works).
            var name = assetKey.Trim()[Prefix.Length..].Trim().ToLowerInvariant();

            lock(Library)
            {
                if(Library.TryGetValue(name, out var cached))
                    return cached;
            }

            Curve? built = name switch
            {
                "sine-pulse" => BuildSinePulse(),
                "flicker" => BuildFlicker(),
                "fire" => BuildFire(),
                _ => null
            };

            if(built != null)
            {
                lock(Library)
                {
                    // Another thread may have built the same name first; the
                    // instances are interchangeable so either copy is fine.
                    Library[name] = built;
                }
            }

            return built;
        }

        /// <summary>
        /// One smooth pulse per second: 0 at t=0, peak 1 at t=0.5, back to 0 at
        /// t=1. Range [0, 1]; a pulsing light fades fully out each cycle.
        /// </summary>
        private static Curve BuildSinePulse()
        {
            return new Curve
            {
                Name = SinePulseKey,
                DefaultMode = CurveInterpolationMode.Smooth,
                Keyframes =
                {
                    new CurveKeyframe { Time = 0f, Value = 0f },
                    new CurveKeyframe { Time = 0.5f, Value = 1f },
                    new CurveKeyframe { Time = 1f, Value = 0f },
                }
            };
        }

        /// <summary>
        /// Irregular intensity dips over one second — a lamp about to give out.
        /// Range roughly [0.45, 1], so the light never dies completely.
        /// </summary>
        private static Curve BuildFlicker()
        {
            return new Curve
            {
                Name = FlickerKey,
                DefaultMode = CurveInterpolationMode.Smooth,
                Keyframes =
                {
                    new CurveKeyframe { Time = 0.00f, Value = 1.00f },
                    new CurveKeyframe { Time = 0.07f, Value = 0.60f, Interpolation = CurveInterpolationMode.Linear },
                    new CurveKeyframe { Time = 0.12f, Value = 0.95f },
                    new CurveKeyframe { Time = 0.28f, Value = 0.80f },
                    new CurveKeyframe { Time = 0.35f, Value = 1.00f },
                    new CurveKeyframe { Time = 0.52f, Value = 0.45f, Interpolation = CurveInterpolationMode.Linear },
                    new CurveKeyframe { Time = 0.60f, Value = 0.90f },
                    new CurveKeyframe { Time = 0.78f, Value = 1.00f },
                    new CurveKeyframe { Time = 0.92f, Value = 0.75f, Interpolation = CurveInterpolationMode.Linear },
                    new CurveKeyframe { Time = 1.00f, Value = 1.00f },
                }
            };
        }

        /// <summary>
        /// Fire wobble around 1.0 (roughly [0.85, 1.1]): with the Both
        /// modulation mode the same sample jitters the radius and flickers the
        /// intensity, so the lit disc breathes like flame light instead of
        /// blinking.
        /// </summary>
        private static Curve BuildFire()
        {
            return new Curve
            {
                Name = FireKey,
                DefaultMode = CurveInterpolationMode.Smooth,
                Keyframes =
                {
                    new CurveKeyframe { Time = 0.00f, Value = 1.00f },
                    new CurveKeyframe { Time = 0.15f, Value = 0.85f },
                    new CurveKeyframe { Time = 0.30f, Value = 1.05f },
                    new CurveKeyframe { Time = 0.45f, Value = 0.88f },
                    new CurveKeyframe { Time = 0.60f, Value = 1.08f },
                    new CurveKeyframe { Time = 0.75f, Value = 0.90f },
                    new CurveKeyframe { Time = 0.90f, Value = 1.02f },
                    new CurveKeyframe { Time = 1.00f, Value = 1.00f },
                }
            };
        }
    }

    /// <summary>
    /// Resolution order for a light's <c>ModulationCurve</c> field: empty → no
    /// modulation (null); <c>builtin/*</c> → the code-defined library; anything
    /// else → an existing <c>.curve</c> asset via <see cref="Curve.TryLoad"/>
    /// (null with a warning when the file is missing or broken).
    /// </summary>
    public static class LightCurveResolver
    {
        public static Curve? Resolve(string? assetKey, IEngineContext? context = null)
        {
            if(string.IsNullOrWhiteSpace(assetKey))
                return null;

            if(BuiltinLightCurves.IsBuiltinKey(assetKey))
                return BuiltinLightCurves.TryGetBuiltin(assetKey);

            return Curve.TryLoad(assetKey, context);
        }
    }
}
