using Engine.Core.ECS.Attributes;
using System;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Raycast view parameters for the doom-like template (doc 29 §3): turns
    /// the owning entity's camera into a first-person column caster over the
    /// scene's square <c>Map</c>. Preferred form: use
    /// <see cref="RaycastCameraComponent"/> (camera + view in one component on
    /// the camera GameObject). This legacy descriptor stays supported — place
    /// it on the same GameObject as the primary
    /// <see cref="GameCameraComponent"/> — the eye position is
    /// <c>GameScene.ActiveCamera.Position</c> (CameraSystem-driven) while it
    /// plays, falling back to this entity's transform plus the camera's
    /// <c>Offset</c>. The facing direction is <see cref="ViewYawRadians"/>
    /// (yaw only — the doom-like has no pitch); mouse-look scripts write it.
    /// <para>
    /// Pure data: no behavior here. <c>RaycastRenderSystem</c> reads it; when
    /// an enabled instance exists while the simulation plays, that system's
    /// raycast pass replaces the standard tile/sprite 2D passes for the frame
    /// (edit mode keeps the normal 2D viewport — doc 29 §8).
    /// </para>
    /// </summary>
    public class RaycastViewComponent : GameComponent, IRaycastView
    {
        private float _fovDegrees = 66f;
        private float _resolutionScale = 1f;
        private float _viewDistance = 1024f;

        [Header("Projection")]
        /// <summary>Horizontal field of view in degrees (Wolf3D uses 66).</summary>
        [Range(1f, 179f, 1f)]
        [Unit("°")]
        public float FovDegrees
        {
            get => _fovDegrees;
            set => _fovDegrees = Math.Clamp(value, 1f, 179f);
        }

        /// <summary>Rays stop at this distance (world px); beyond it columns draw the view distance shade ceiling. 0 disables the limit — unlimited rays then stop at the map boundary's slab exit (a straight ray can never re-enter the grid), so the march stays bounded.</summary>
        [Min(0)]
        [Step(16)]
        [Unit("px")]
        public float ViewDistance
        {
            get => _viewDistance;
            set => _viewDistance = value;
        }

        /// <summary>Column-count multiplier over the viewport width: 1 = one strip per pixel, 0.5 = 2px strips (cheaper, chunkier).</summary>
        [Range(0.1f, 4f, 0.05f)]
        [Precision(2)]
        public float ResolutionScale
        {
            get => _resolutionScale;
            set => _resolutionScale = Math.Clamp(value, 0.1f, 4f);
        }

        [Header("View")]
        /// <summary>Facing yaw in radians (screen-space: +yaw turns right). Mouse-look scripts mutate this each frame.</summary>
        [Angle(radians: true)]
        public float ViewYawRadians { get; set; }

        [Header("Atmosphere")]
        /// <summary>0 = unshaded walls/sprites; 1 = linear falloff to black at <see cref="ViewDistance"/> (side-facing walls darken further for the classic doom read).</summary>
        [Range(0f, 1f, 0.05f)]
        [Precision(2)]
        public float DistanceShading { get; set; } = 0.85f;

        [Header("Lighting")]
        /// <summary>
        /// Enables the per-column raycast lighting pass: scene lights shade
        /// wall strips and billboards in world space, occluded by the wall
        /// grid. With no lights in the scene the frame renders unlit-black —
        /// add an <see cref="AmbientLight2D"/> for a floor level. False keeps
        /// the plain distance-shading look.
        /// </summary>
        public bool EnableLighting { get; set; }
    }
}
