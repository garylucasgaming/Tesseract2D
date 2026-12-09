using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Tier 1 directional light: a uniform tinted fill over the whole lightmap
    /// (LIGHTING_PLAN.md "Components" — without normal maps it is
    /// indistinguishable from ambient fill; Tier 2 adds true N·L from the
    /// light direction). Radius is present for schema symmetry but ignored.
    /// </summary>
    public class DirectionalLight2D : GameComponent, ILight2D
    {
        /// <summary>Light tint (0–1 RGB).</summary>
        [ColorPicker]
        public Vector3 Color { get; set; } = Vector3.One;

        /// <summary>Multiplier on the fill's contribution.</summary>
        [Range(0f, 8f, 0.05f)]
        public float Intensity { get; set; } = 1f;

        /// <summary>Ignored by directional lights in Tier 1 (uniform fill).</summary>
        [HelpBox("Ignored by directional lights in Tier 1; kept so every light shares one field set.")]
        [Range(0f, 4096f, 1f)]
        public float Radius { get; set; } = 256f;

        /// <summary>Unused by the uniform fill; kept so every light shares one field set (used by Tier 2 falloff).</summary>
        [Range(0.05f, 8f, 0.05f)]
        public float FalloffPower { get; set; } = 2f;

        /// <summary>Static lights skip re-accumulation until dirtied (edited or enabled-toggled).</summary>
        public bool Static { get; set; }

        /// <summary>Additive fills raise the floor; multiplicative fills tint/darken the whole lightmap.</summary>
        [EnumButtons]
        public LightBlendMode BlendMode { get; set; } = LightBlendMode.Additive;

        /// <summary>Inert until Phase 4 (directional lights ignore occluders).</summary>
        public bool CastShadows { get; set; }

        /// <summary>Serialized now; evaluated in Phase 2. Empty = no modulation.</summary>
        [Curve]
        public string ModulationCurve { get; set; } = string.Empty;

        [EnumButtons]
        public LightModulationMode ModulationMode { get; set; } = LightModulationMode.Intensity;
    }
}
