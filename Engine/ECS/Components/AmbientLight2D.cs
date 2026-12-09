using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Tier 1 ambient light: a scene-wide tinted fill that raises the lightmap
    /// floor so unlit regions are not pure black (LIGHTING_PLAN.md
    /// "Components"). Radius is present for schema symmetry but ignored.
    /// </summary>
    public class AmbientLight2D : GameComponent, ILight2D
    {
        /// <summary>Ambient fill tint (0–1 RGB).</summary>
        [ColorPicker]
        public Vector3 Color { get; set; } = new Vector3(0.15f, 0.15f, 0.2f);

        /// <summary>Multiplier on the fill's contribution.</summary>
        [Range(0f, 8f, 0.05f)]
        public float Intensity { get; set; } = 1f;

        /// <summary>Ignored by ambient lights (scene-wide fill).</summary>
        [HelpBox("Ignored by ambient lights; kept so every light shares one field set.")]
        [Range(0f, 4096f, 1f)]
        public float Radius { get; set; } = 256f;

        /// <summary>Unused by the uniform fill; kept so every light shares one field set.</summary>
        [Range(0.05f, 8f, 0.05f)]
        public float FalloffPower { get; set; } = 2f;

        /// <summary>Static lights skip re-accumulation until dirtied (edited or enabled-toggled).</summary>
        public bool Static { get; set; }

        /// <summary>Ambient is authored as an additive floor; multiplicative tints/darkens the whole lightmap.</summary>
        [EnumButtons]
        public LightBlendMode BlendMode { get; set; } = LightBlendMode.Additive;

        /// <summary>Inert until Phase 4 (ambient fills ignore occluders).</summary>
        public bool CastShadows { get; set; }

        /// <summary>Serialized now; evaluated in Phase 2. Empty = no modulation.</summary>
        [Curve]
        public string ModulationCurve { get; set; } = string.Empty;

        [EnumButtons]
        public LightModulationMode ModulationMode { get; set; } = LightModulationMode.Intensity;
    }
}
