using Engine.Core.ECS.Systems;
using Microsoft.Xna.Framework;
using System.ComponentModel;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Drives this scene's runtime <see cref="Utilities.Camera2D"/> while the
    /// simulation plays, via the built-in <see cref="CameraSystem"/>. Position comes
    /// from the entity's TransformComponent (plus <see cref="Offset"/>), optionally
    /// following another entity. Alpha excludes multi-camera compositing, render
    /// targets, blends, confiners, and shake helpers.
    /// </summary>
    public class GameCameraComponent : GameComponent
    {
        private bool _isPrimary = true;
        private float _zoom = 1f;
        private float _rotation;
        private bool _ignoreRotation;
        private GameObject? _followTarget;
        private Vector2 _followOffset;
        private float _followSmoothing;
        private bool _limitEnabled;
        private int _limitLeft;
        private int _limitTop;
        private int _limitRight;
        private int _limitBottom;
        private bool _limitSmoothed;
        private float _deadZone;
        private Vector2 _offset;
        private bool _snapToPixels;

        /// <summary>When several cameras exist, the first primary one in scene order drives the scene camera.</summary>
        public bool IsPrimary
        {
            get => _isPrimary;
            set => _isPrimary = value;
        }

        /// <summary>Multiplier, matching the editor camera (1 = 100%).</summary>
        public float Zoom
        {
            get => _zoom;
            set => _zoom = value;
        }

        /// <summary>View rotation in radians, matching Camera2D.Rotation.</summary>
        public float Rotation
        {
            get => _rotation;
            set => _rotation = value;
        }

        /// <summary>When true the output view stays axis-aligned and <see cref="Rotation"/> is not applied.</summary>
        public bool IgnoreRotation
        {
            get => _ignoreRotation;
            set => _ignoreRotation = value;
        }

        /// <summary>Optional entity to follow; its transform anchors the camera (plus FollowOffset).</summary>
        public GameObject? FollowTarget
        {
            get => _followTarget;
            set => _followTarget = value;
        }

        /// <summary>Follow anchor offset from the target's transform position.</summary>
        public Vector2 FollowOffset
        {
            get => _followOffset;
            set => _followOffset = value;
        }

        /// <summary>
        /// Exponential follow damping in per-second units: 0 snaps to the target,
        /// larger values trail further behind.
        /// </summary>
        public float FollowSmoothing
        {
            get => _followSmoothing;
            set => _followSmoothing = value;
        }

        /// <summary>Enables the four world-space pixel limits below.</summary>
        public bool LimitEnabled
        {
            get => _limitEnabled;
            set => _limitEnabled = value;
        }

        public int LimitLeft
        {
            get => _limitLeft;
            set => _limitLeft = value;
        }

        public int LimitTop
        {
            get => _limitTop;
            set => _limitTop = value;
        }

        public int LimitRight
        {
            get => _limitRight;
            set => _limitRight = value;
        }

        public int LimitBottom
        {
            get => _limitBottom;
            set => _limitBottom = value;
        }

        /// <summary>
        /// False eases the camera to a stop at the limit boundary (the target is
        /// clamped before smoothing); true hard-clamps the smoothed position.
        /// </summary>
        public bool LimitSmoothed
        {
            get => _limitSmoothed;
            set => _limitSmoothed = value;
        }

        /// <summary>Follow anchor radius in pixels inside which the camera does not move.</summary>
        public float DeadZone
        {
            get => _deadZone;
            set => _deadZone = value;
        }

        /// <summary>Extra world-space offset applied on top of the transform or follow anchor.</summary>
        public Vector2 Offset
        {
            get => _offset;
            set => _offset = value;
        }

        /// <summary>Rounds the final camera position to whole pixels.</summary>
        public bool SnapToPixels
        {
            get => _snapToPixels;
            set => _snapToPixels = value;
        }

        /// <summary>The anchor position this frame, before smoothing and limits (diagnostics only).</summary>
        [Browsable(false)]
        [IgnoreAttribute]
        public Vector2 TargetPosition { get; internal set; }

        /// <summary>The position actually written to the scene camera (diagnostics only).</summary>
        [Browsable(false)]
        [IgnoreAttribute]
        public Vector2 Position { get; internal set; }
    }
}
