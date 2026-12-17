using Engine.Core.ECS.Attributes;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Boids-lite separation opt-in for kinematic agents. <c>AgentAvoidanceSystem</c>
    /// pushes overlapping agents apart by <see cref="Radius"/> sums after the
    /// pathfinding systems move them — cosmetic de-clumping, not routing.
    /// </summary>
    public class AgentAvoidanceComponent : GameComponent
    {
        /// <summary>Personal-space radius in pixels; two agents separate until the distance is at least the sum of both radii.</summary>
        [Min(0)]
        [Step(1)]
        [Unit("px")]
        public float Radius = 8f;

        /// <summary>Relative push weight. 0 = immovable; higher weights displace lighter neighbours less.</summary>
        [Min(0)]
        [Step(0.1f)]
        public float Weight = 1f;
    }
}
