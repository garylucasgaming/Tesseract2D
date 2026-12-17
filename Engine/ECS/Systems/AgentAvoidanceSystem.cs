using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Kinematic separation pass for agents with <see cref="AgentAvoidanceComponent"/>.
    /// Runs after the pathfinding systems (and before <c>ScriptComponentSystem</c>)
    /// so transform writes land in the same frame. O(n²) over active agents with
    /// an early distance reject — fine at template scale (spatial hash is future work).
    /// Pure kinematic: no physics dependency; Static/Kinematic Aether bodies get
    /// the push-up pose through PhysicsSystem's pre-step sync.
    /// </summary>
    public class AgentAvoidanceSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; } = null!;

        private readonly List<(GameObject Entity, AgentAvoidanceComponent Agent, TransformComponent Transform, Vector2 Move)> _agents = new();
        private readonly Dictionary<GameObject, Vector2> _lastPositions = new();

        public AgentAvoidanceSystem()
        {
            RequiredComponents = Query.Has<AgentAvoidanceComponent>().And<TransformComponent>();
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
            UsedInEditor = false;
        }

        /// <summary>Number of active agents considered in the last update (diagnostics/tests).</summary>
        public int ActiveAgentCount => _agents.Count;

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            _agents.Clear();
            foreach(var go in gameObjects)
            {
                var agent = go.GetComponent<AgentAvoidanceComponent>();
                if(agent == null || !agent.isEnabled || agent.Radius <= 0f)
                    continue;
                var transform = go.GetComponent<TransformComponent>();
                if(transform == null)
                    continue;
                // Path movement applied earlier this frame (relative to the
                // post-avoidance position we stored last frame). Used to add a
                // sideways slide when two moving agents close on each other so
                // head-on/crossing paths pass instead of freezing on the normal.
                var move = _lastPositions.TryGetValue(go, out var last)
                    ? transform.WorldPosition - last
                    : Vector2.Zero;
                _agents.Add((go, agent, transform, move));
            }

            var count = _agents.Count;
            if(count < 2)
                return;

            for(var i = 0; i < count; i++)
            {
                var (_, agentA, transformA, moveA) = _agents[i];
                for(var j = i + 1; j < count; j++)
                {
                    var (_, agentB, transformB, moveB) = _agents[j];
                    var minDistance = agentA.Radius + agentB.Radius;
                    if(minDistance <= 0f)
                        continue;

                    var posA = transformA.WorldPosition;
                    var posB = transformB.WorldPosition;
                    var delta = posB - posA;
                    var distSq = delta.LengthSquared();
                    if(distSq >= minDistance * minDistance)
                        continue; // early reject

                    var distance = MathF.Sqrt(distSq);
                    Vector2 normal;
                    float overlap;
                    if(distance < 0.0001f)
                    {
                        // Deterministic fallback for perfectly stacked agents.
                        var angle = (i * 31 + j * 17) * 0.707f;
                        normal = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                        overlap = minDistance;
                    }
                    else
                    {
                        normal = delta / distance;
                        overlap = minDistance - distance;
                    }

                    var totalWeight = agentA.Weight + agentB.Weight;
                    if(totalWeight <= 0.0001f)
                        continue;

                    // Lower weight = smaller share of the push (0 is immovable).
                    var shareA = agentA.Weight / totalWeight;
                    var shareB = agentB.Weight / totalWeight;

                    // Clamp the radial component to the exact overlap so the pair
                    // always ends at least minDistance apart; when both are moving
                    // toward each other, add a deterministic tangent slide so they
                    // sidestep around each other instead of stalling head-on.
                    var push = normal;
                    var closing = Vector2.Dot(moveB - moveA, normal) < -0.05f;
                    if(closing)
                    {
                        var tangent = new Vector2(-normal.Y, normal.X);
                        push += tangent * 0.6f;
                    }

                    transformA.WorldPosition = posA - push * (overlap * shareA);
                    transformB.WorldPosition = posB + push * (overlap * shareB);
                }
            }

            for(var i = 0; i < count; i++)
                _lastPositions[_agents[i].Entity] = _agents[i].Transform.WorldPosition;
        }
    }
}
