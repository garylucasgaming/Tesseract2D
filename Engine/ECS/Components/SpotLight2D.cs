using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Tier 1 spot light: a cone gradient whose axis follows the entity
    /// transform rotation (LIGHTING_PLAN.md "Components"). Shares the
    /// flattened light fields and adds the cone shape parameters.
    /// </summary>
    public class SpotLight2D : GameComponent, ILight2D
    {
        /// <summary>Light tint (0–1 RGB).</summary>
        [ColorPicker]
        public Vector3 Color { get; set; } = Vector3.One;

        /// <summary>Multiplier on the light's contribution.</summary>
        [Range(0f, 8f, 0.05f)]
        public float Intensity { get; set; } = 1f;

        /// <summary>Falloff extent in world units (the gradient is drawn across twice this).</summary>
        [Range(0f, 4096f, 1f)]
        public float Radius { get; set; } = 256f;

        /// <summary>Curve sharpness of the radial falloff (1 = linear, 2 = smooth quadratic).</summary>
        [Range(0.05f, 8f, 0.05f)]
        public float FalloffPower { get; set; } = 2f;

        /// <summary>Full cone opening angle in degrees; the cone axis follows the entity transform rotation.</summary>
        [Range(1f, 360f, 1f)]
        public float ConeAngle { get; set; } = 45f;

        /// <summary>Curve sharpness of the angular cone edge (1 = linear, higher = harder edge).</summary>
        [Range(0.05f, 8f, 0.05f)]
        public float ConeFalloff { get; set; } = 1f;

        /// <summary>Static lights skip re-accumulation until dirtied (moved, edited or enabled-toggled).</summary>
        public bool Static { get; set; }

        /// <summary>Additive lights glow on top of the lightmap; multiplicative lights multiply their region into it.</summary>
        [EnumButtons]
        public LightBlendMode BlendMode { get; set; } = LightBlendMode.Additive;

        /// <summary>Inert until Phase 4 (cast shadows).</summary>
        public bool CastShadows { get; set; }

        /// <summary>Serialized now; evaluated in Phase 2. Empty = no modulation.</summary>
        [Curve]
        public string ModulationCurve { get; set; } = string.Empty;

        [EnumButtons]
        public LightModulationMode ModulationMode { get; set; } = LightModulationMode.Intensity;
    }
}
