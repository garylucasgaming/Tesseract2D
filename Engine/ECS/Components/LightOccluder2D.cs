using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;
using System.Collections.Generic;

namespace Engine.Core.ECS.Components
{
    /// <summary>How the occluder's silhouette is authored.</summary>
    public enum OccluderShapeMode
    {
        /// <summary>A rectangle of <see cref="BoxSize"/> centered on the entity origin.</summary>
        Box = 0,

        /// <summary>A closed loop through <see cref="Vertices"/>.</summary>
        Polygon = 1
    }

    /// <summary>
    /// Phase 4 cast shadows: geometry that blocks point/spot light rays
    /// (LIGHTING_PLAN.md "Components"). The silhouette lives in local space
    /// relative to the entity transform and is transformed to world space by
    /// the LightingSystem when it rasterizes the per-light 1D shadow maps.
    /// Data only, like every other component. Directional and ambient lights
    /// ignore occluders (locked decision 5), and occluders may sit on the same
    /// entity as light components — the LightingSystem keeps separate
    /// collections for lights and occluders.
    /// </summary>
    public class LightOccluder2D : GameComponent
    {
        /// <summary>Box rectangle or authored polygon loop.</summary>
        [EnumButtons]
        public OccluderShapeMode Shape { get; set; } = OccluderShapeMode.Box;

        /// <summary>Full box extents in local units; the box is centered on the entity origin (applies to Box shape).</summary>
        [VectorLabels("W", "H")]
        [Min(0)]
        public Vector2 BoxSize { get; set; } = new(64f, 64f);

        /// <summary>Polygon loop vertices in local space, closed automatically (applies to Polygon shape).</summary>
        [Header("Polygon")]
        public List<Vector2> Vertices { get; set; } = new();

        /// <summary>How dark the shadow is (1 = fully dark; 0 = the occluder is invisible to lights). The ambient/directional floor re-lights fully dark regions.</summary>
        [Range(0f, 1f, 0.05f)]
        public float ShadowStrength { get; set; } = 1f;
    }
}
