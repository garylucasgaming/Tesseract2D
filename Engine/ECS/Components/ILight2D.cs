using Microsoft.Xna.Framework;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// How a light's contribution combines with the accumulated lightmap
    /// (LIGHTING_PLAN.md locked decision 6: the lightmap is multiplied over
    /// the scene and lights can additionally contribute additively).
    /// </summary>
    public enum LightBlendMode
    {
        /// <summary>Multiplies its falloff region into the lightmap (region tint/filter).</summary>
        Multiplicative = 0,

        /// <summary>Adds its falloff contribution on top of the accumulated lightmap (glow/light).</summary>
        Additive = 1
    }

    /// <summary>What the Phase 2 modulation curve drives on a light.</summary>
    public enum LightModulationMode
    {
        Intensity = 0,
        Radius = 1,
        Both = 2
    }

    /// <summary>
    /// Shared light-field surface for the Tier 1 light components
    /// (LIGHTING_PLAN.md "Components"). This is an interface only: every
    /// component declares its own flattened serialized fields — ComponentSerializer
    /// reflects concrete public properties and there is deliberately no
    /// inherited serialized base class.
    /// </summary>
    public interface ILight2D
    {
        /// <summary>Light tint (0–1 RGB; the lightmap is 8-bit so contributions clamp at white).</summary>
        Vector3 Color { get; set; }

        /// <summary>Multiplier on the light's contribution.</summary>
        float Intensity { get; set; }

        /// <summary>Falloff extent in world units. Directional/ambient fills ignore it.</summary>
        float Radius { get; set; }

        /// <summary>Curve sharpness of the falloff (1 = linear, 2 = smooth quadratic).</summary>
        float FalloffPower { get; set; }

        /// <summary>Static lights skip lightmap re-accumulation until dirtied (moved, edited or enabled-toggled); the LightingSystem snapshots authored fields to detect the change.</summary>
        bool Static { get; set; }

        /// <summary>How this light combines with the accumulated lightmap.</summary>
        LightBlendMode BlendMode { get; set; }

        /// <summary>Inert until Phase 4 (cast shadows).</summary>
        bool CastShadows { get; set; }

        /// <summary>Serialized now so the schema round-trips once; curve evaluation stays inert until Phase 2. Empty = no modulation; "builtin/*" = library; otherwise a .curve asset key.</summary>
        string ModulationCurve { get; set; }

        /// <summary>What the modulation curve drives (Phase 2).</summary>
        LightModulationMode ModulationMode { get; set; }
    }
}
