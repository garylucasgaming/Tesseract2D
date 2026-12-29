using Microsoft.Xna.Framework;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Shared raycast view surface for the doom-like pass. Implemented by
    /// <see cref="RaycastViewComponent"/> (legacy: standalone descriptor placed
    /// beside a <see cref="GameCameraComponent"/>) and
    /// <see cref="RaycastCameraComponent"/> (camera-integrated). Like
    /// <see cref="ILight2D"/>, this is an interface only — each component owns
    /// its flattened serialized fields (ComponentSerializer reflects concrete
    /// public properties).
    /// </summary>
    public interface IRaycastView
    {
        /// <summary>Horizontal field of view in degrees (Wolf3D uses 66).</summary>
        float FovDegrees { get; set; }

        /// <summary>Rays stop at this distance (world px). 0 disables the limit.</summary>
        float ViewDistance { get; set; }

        /// <summary>Column-count multiplier over the viewport width.</summary>
        float ResolutionScale { get; set; }

        /// <summary>Facing yaw in radians (screen-space: +yaw turns right).</summary>
        float ViewYawRadians { get; set; }

        /// <summary>
        /// Pitch in radians (doc 36 R5 stretch): positive looks up, clamped to
        /// ±60° on the components. The sector path shears the horizon by
        /// <c>focal·tan(pitch)</c>; legacy scenes ignore pitch.
        /// </summary>
        float Pitch { get; set; }

        /// <summary>0 = unshaded; 1 = linear falloff to black at <see cref="ViewDistance"/>.</summary>
        float DistanceShading { get; set; }

        /// <summary>
        /// Eye elevation above the sector floor plane in world px (doc 36 R3).
        /// Default 16 = half the standard 32 px tile height
        /// (<c>Map.DefaultCeilingHeight</c>). Only the sector path
        /// (<c>Map.IsRaycastGeometry</c> maps) projects walls/floors from it;
        /// legacy scenes keep the fixed vertical center.
        /// </summary>
        float EyeHeight { get; set; }

        /// <summary>
        /// Maximum sector floor step-up allowed in world px (doc 36 R4).
        /// Default 8 = quarter of the standard 32 px tile; consumed by the
        /// raycast collision path (<c>TileMapColliderSystem.TryMoveRaycastCircle</c>).
        /// </summary>
        float MaxStepUp { get; set; }

        /// <summary>
        /// Flat open-sky color (RGBA 0–1). Used by the sector-path sky fill
        /// where a sector has <c>HasCeiling == false</c>; default black matches
        /// the historical clear color.
        /// </summary>
        Vector4 SkyColor { get; set; }

        /// <summary>
        /// Enables the per-column raycast lighting pass: scene lights
        /// (<see cref="PointLight2D"/>/<see cref="SpotLight2D"/>/
        /// <see cref="AmbientLight2D"/>) shade wall strips and billboards in
        /// world space, occluded by the wall grid itself. False (or a scene
        /// with no lights) keeps the plain distance-shading look.
        /// </summary>
        bool EnableLighting { get; set; }
    }
}
