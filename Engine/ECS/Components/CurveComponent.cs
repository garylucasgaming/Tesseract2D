using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Binds one <c>.curve</c> asset key to the entity so any consumer (gameplay
    /// script, another system, debug code) can sample it as data — e.g. a damage
    /// falloff or an ease ramp. No system acts on this component: it is pure
    /// data plus an evaluation helper. Frequent callers should resolve the
    /// curve once (via <see cref="TryGetCurve"/>) and cache the instance; the
    /// helper reloads the YAML file per call so edits show up live.
    /// </summary>
    public class CurveComponent : GameComponent
    {
        private string _curvePath = string.Empty;

        /// <summary>Asset key of the .curve (relative to the project's Curves folder).</summary>
        [Curve]
        [HelpBox(".curve asset key relative to the project's Curves folder, e.g. \"combat/damage-falloff\".")]
        public string CurvePath
        {
            get => _curvePath;
            set => _curvePath = value ?? string.Empty;
        }

        /// <summary>
        /// Loads the bound curve. Returns false when the path is empty or the
        /// file is missing/broken; use <see cref="Evaluate"/> for the forgiving
        /// fallback form.
        /// </summary>
        public bool TryGetCurve(out Curve? curve, IEngineContext? context = null)
        {
            curve = string.IsNullOrWhiteSpace(_curvePath) ? null : Curve.TryLoad(_curvePath, context);
            return curve is not null;
        }

        /// <summary>
        /// Samples the bound curve at <paramref name="time"/>, returning
        /// <paramref name="fallback"/> when no curve is bound or loadable.
        /// </summary>
        public float Evaluate(float time, float fallback = 0f, IEngineContext? context = null)
        {
            return TryGetCurve(out var curve, context) ? curve!.Evaluate(time) : fallback;
        }
    }
}
