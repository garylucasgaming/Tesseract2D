using System;
using Engine.Core.ECS.Attributes;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Kinematic 2D mover: owns a velocity that <c>CharacterControllerSystem</c>
    /// integrates onto the entity's <see cref="TransformComponent"/> every frame,
    /// with optional gravity (Y grows downward, matching the transform space).
    /// <para>
    /// Alpha ships transform-based movement only. This component is deliberately
    /// NOT wired into Aether physics bodies (<c>PhysicsSystem</c>/<c>PhysicsManager</c>
    /// keep their own world positions); it performs no collision detection and no
    /// collision response. Scripts emulate floors by zeroing <c>VelocityY</c> (e.g.
    /// from a script callback) until a proper collision layer exists.
    /// </para>
    /// </summary>
    public class CharacterControllerComponent : GameComponent
    {
        [Header("Motion")]
        public float VelocityX { get; set; }

        public float VelocityY { get; set; }

        [Header("Gravity")]
        public bool UseGravity { get; set; } = true;

        /// <summary>Downward acceleration in units/second² applied to <c>VelocityY</c>.</summary>
        public float Gravity { get; set; } = 980f;

        /// <summary>
        /// Terminal downward speed in units/second; <c>VelocityY</c> is clamped to
        /// this while falling so long airtime cannot accelerate without bound.
        /// </summary>
        public float MaxFallSpeed { get; set; } = 1000f;

        /// <summary>
        /// Moves the entity's transform by <paramref name="delta"/> immediately,
        /// bypassing the velocity integration. Script entry point for direct,
        /// one-off displacement (Unity-flavored <c>CharacterController.Move</c>).
        /// </summary>
        public void Move(Vector2 delta)
        {
            var transform = gameObject?.GetComponent<TransformComponent>();
            if(transform is null)
                return;

            transform.X += delta.X;
            transform.Y += delta.Y;
        }
    }
}
