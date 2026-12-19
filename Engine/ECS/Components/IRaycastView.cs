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

        /// <summary>0 = unshaded; 1 = linear falloff to black at <see cref="ViewDistance"/>.</summary>
        float DistanceShading { get; set; }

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
