using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;
using System;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Camera-integrated raycast view: a <see cref="GameCameraComponent"/> and
    /// the doom-like raycast view parameters in one component, placed on the
    /// camera GameObject (the preferred authoring form over the legacy
    /// <see cref="RaycastViewComponent"/> beside a separate camera). The
    /// raycast eye is this entity's transform plus <see cref="GameCameraComponent.Offset"/>
    /// (pre-smoothing — <c>RaycastRenderSystem.ResolveEye</c> resolves it via
    /// the polymorphic <c>GetComponent&lt;GameCameraComponent&gt;</c> path, so
    /// this camera does not need to be the <c>CameraSystem</c>-selected
    /// <c>ActiveCamera</c>; note CameraSystem's exact-type bucket scan will not
    /// select it). The facing direction is <see cref="ViewYawRadians"/> (yaw
    /// only — the doom-like has no pitch); mouse-look scripts write it.
    /// <para>
    /// When an enabled instance exists while the simulation plays,
    /// <c>RaycastRenderSystem</c>'s raycast pass replaces the standard
    /// tile/sprite 2D passes for the frame (edit mode keeps the normal 2D
    /// viewport — doc 29 §8).
    /// </para>
    /// <para>
    /// Serialized fields are flattened per ComponentSerializer conventions —
    /// base-class properties (Offset, Zoom, …) serialize through the inherited
    /// public-property pass, and this component's own fields mirror
    /// <see cref="RaycastViewComponent"/> so both view types stay
    /// interchangeable (<see cref="IRaycastView"/>).
    /// </para>
    /// </summary>
    public class RaycastCameraComponent : GameCameraComponent, IRaycastView
    {
        /// <summary>Default eye height: half the standard 32 px tile (doc 36 R3).</summary>
        public const float DefaultEyeHeight = 16f;

        /// <summary>Default max step-up height: quarter of the standard 32 px tile (doc 36 R4).</summary>
        public const float DefaultMaxStepUp = 8f;

        /// <summary>Pitch clamp: ±60° in radians (doc 36 R5 stretch).</summary>
        public const float MaxPitchRadians = MathF.PI / 3f;

        private float _fovDegrees = 66f;
        private float _resolutionScale = 1f;
        private float _viewDistance = 1024f;
        private float _eyeHeight = DefaultEyeHeight;
        private float _maxStepUp = DefaultMaxStepUp;
        private Vector4 _skyColor = new Vector4(0f, 0f, 0f, 1f);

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

        /// <summary>Pitch in radians (positive = up), clamped to ±60° (doc 36 R5 stretch). Sector path shears the horizon; legacy scenes ignore it.</summary>
        [Angle(radians: true)]
        public float Pitch
        {
            get => _pitch;
            set => _pitch = Math.Clamp(value, -MaxPitchRadians, MaxPitchRadians);
        }
        private float _pitch;

        [Header("Atmosphere")]
        /// <summary>0 = unshaded walls/sprites; 1 = linear falloff to black at <see cref="ViewDistance"/> (side-facing walls darken further for the classic doom read).</summary>
        [Range(0f, 1f, 0.05f)]
        [Precision(2)]
        public float DistanceShading { get; set; } = 0.85f;

        /// <summary>Eye elevation above the sector floor plane in world px (doc 36 R3). Default half the standard 32 px tile (16); sector path only.</summary>
        [Min(0)]
        [Step(8)]
        [Unit("px")]
        public float EyeHeight
        {
            get => _eyeHeight;
            set => _eyeHeight = value;
        }

        /// <summary>Maximum sector floor step-up allowed in world px (doc 36 R4). Default 8 = quarter of the standard 32 px tile; raycast collision only.</summary>
        [Min(0)]
        [Step(1)]
        [Unit("px")]
        public float MaxStepUp
        {
            get => _maxStepUp;
            set => _maxStepUp = value;
        }

        /// <summary>Flat open-sky color (RGBA 0–1) drawn where a sector has no ceiling; default black matches the historical clear color.</summary>
        public Vector4 SkyColor
        {
            get => _skyColor;
            set => _skyColor = value;
        }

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
