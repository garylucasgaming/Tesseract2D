using Engine.Core.ECS.Components;
using Engine.Core.ECS.Managers;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Common;
using nkast.Aether.Physics2D.Dynamics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using YamlDotNet.Serialization.NodeDeserializers;

namespace Engine.Core.ECS.Systems
{
    public class PhysicsSystem : GameSystem
    {
        
        
        public override IComponentQuery RequiredComponents
        {
            get;
            set;
        }

        private HashSet<GameObject> cachedObjects = new HashSet<GameObject>();
        private readonly HashSet<ColliderComponent> initializedColliders = new HashSet<ColliderComponent>();

        // BF28: body/transform pairs resolved once per entity and reused by
        // every pass of the tick (three GetComponent pairs per entity per tick
        // before). Invalidation: a detached component nulls its gameObject
        // (GameObject.DetachComponent); an entity that is genuinely gone from
        // the scene registry is dropped by the tick's prune pass, so a stale
        // pair can never outlive its owner — while deactivated or temporarily
        // unmatched entities keep their initialized Aether body.
        private readonly Dictionary<GameObject, (PhysicsBodyComponent? body, TransformComponent? transform)> _pairCache = new();
        private readonly List<GameObject> _staleBuffer = new();

        /// <summary>BF28 diagnostic accessor: is this entity's body/transform pair cached?</summary>
        public bool HasCachedBodyPair(GameObject gameObject) => _pairCache.ContainsKey(gameObject);

        private World physicsSpace;
        public PhysicsSystem()
        {
         

            RequiredComponents = Query
                .Has<PhysicsBodyComponent>()
                .And<TransformComponent>()
                .And(Query
                    .Or(Query
                        .Has<BoxColliderComponent>(), Query
                        .Has<CircleColliderComponent>(), Query
                        .Has<PolygonColliderComponent>()
                        ));
                
            UpdatePolicy = SystemUpdatePolicy.TickUpdate;
            UsedInEditor = false;
            ContextScene = base.ContextScene;
        }

        public void ResetPhysicsTransforms()
        {
            if(ContextScene?.Physics == null)
                return;

            float ppm = PixelsPerMeter;
            foreach(var go in cachedObjects)
            {
                var bodyComp = go.GetComponent<PhysicsBodyComponent>();
                var transform = go.GetComponent<TransformComponent>();
                if(bodyComp?.physicsBody == null || transform == null)
                    continue;

                Log.Info("resetting physics bodies");
                var convertedPosition = transform.WorldPosition / ppm;
                bodyComp.physicsBody.SetTransform(convertedPosition, transform.Rotation);
            }

        }

        private float PixelsPerMeter =>
            ContextScene?.Physics != null && ContextScene.Physics.PixelsPerMeter > 0f
                ? ContextScene.Physics.PixelsPerMeter
                : 64f;

        /// <summary>
        /// BF28: returns the entity's cached body/transform pair, re-resolving
        /// only after a detach (component gameObject nulled). Returns false
        /// when the entity has no live pair.
        /// </summary>
        private bool TryGetCachedPair(GameObject go, out PhysicsBodyComponent? bodyComp, out TransformComponent? transform)
        {
            if(_pairCache.TryGetValue(go, out var pair)
                && pair.body != null && pair.body.gameObject != null
                && pair.transform != null && pair.transform.gameObject != null)
            {
                bodyComp = pair.body;
                transform = pair.transform;
                return true;
            }

            bodyComp = go.GetComponent<PhysicsBodyComponent>();
            transform = go.GetComponent<TransformComponent>();
            if(bodyComp == null || transform == null)
            {
                _pairCache.Remove(go);
                return false;
            }

            _pairCache[go] = (bodyComp, transform);
            return true;
        }

        /// <summary>
        /// Scene-boundary prune: removes the Aether bodies of entities that are
        /// no longer registered in the scene (bare-removed via
        /// EntityManager.RemoveEntity since the last tick) directly from the
        /// world, outside Step. Called once from the host's scene
        /// deactivate/unload teardown, so a body bare-deleted without a final
        /// tick cannot linger past a scene boundary. In-play deletes keep the
        /// accepted one-tick latency via the tick's prune pass below.
        /// </summary>
        public void PruneStalePairs()
        {
            if(ContextScene?.Physics == null)
                return;

            physicsSpace = ContextScene.Physics.PhysicsSpace;
            if(physicsSpace == null)
                return;

            // Empty live set: every cached pair falls through to the
            // registration check, so only unregistered (bare-removed) entities
            // are pruned; registered ones keep their body for reactivation.
            PruneStalePairs(new HashSet<GameObject>());
        }

        /// <summary>
        /// BF28: drops cached pairs for entities that are genuinely gone from
        /// the scene registry (destroy cascade, editor bare delete). Entities
        /// that merely left this system's warm cache — deactivated, or
        /// temporarily not matching the query — keep their pair and their
        /// initialized Aether body so a later reactivation/re-match reuses the
        /// same body instead of initializing a second one.
        /// </summary>
        private void PruneStalePairs(HashSet<GameObject> currentEntities)
        {
            if(_pairCache.Count == 0)
                return;

            _staleBuffer.Clear();
            foreach(var go in _pairCache.Keys)
            {
                if(currentEntities.Contains(go))
                    continue;

                bool registered = go.ContextScene?.Entities != null
                    && go.ContextScene.Entities.HasEntity(go.Id);

                if(!registered)
                    _staleBuffer.Add(go);
            }

            if(_staleBuffer.Count == 0)
                return;

            foreach(var go in _staleBuffer)
            {
                // Destroy-time physics teardown: the destroyed entity's body
                // leaves the Aether world, so the simulation stops advancing
                // it and its fixture callbacks stop firing into dead
                // components. Done here (outside the Step below) because
                // Destroy can run inside a collision callback, where Aether
                // forbids structural world changes; one tick of latency is
                // the accepted trade.
                if(_pairCache.Remove(go, out var stalePair)
                    && stalePair.body?.physicsBody != null)
                {
                    physicsSpace?.Remove(stalePair.body.physicsBody);
                    stalePair.body.physicsBody = null;
                }

                cachedObjects.Remove(go);
            }

            // A destroyed entity's colliders die with its body: forget them so
            // a future re-spawn initializes fresh fixtures instead of silently
            // reusing stale membership. Destroy-time unhook (ColliderComponent
            // OnDestroy) nulls the fixture, so unhooked colliders leave the
            // set here too even when their owner reference lingers.
            var destroyed = new HashSet<GameObject>(_staleBuffer);
            initializedColliders.RemoveWhere(collider =>
                collider.gameObject == null
                || collider.collider == null
                || destroyed.Contains(collider.gameObject));

            _staleBuffer.Clear();
        }

        /// <summary>
        /// Initializes an entity's body once and each collider once. Late-spawned entities and
        /// colliders attached after the first tick are picked up by a later tick.
        /// </summary>
        private void InitializeEntity(GameObject go)
        {
            if(!TryGetCachedPair(go, out var bodyComp, out var transform))
            {
                Log.Error($"[Physics Error] Cannot initialize physics for '{go.Name}': body or transform is missing.");
                return;
            }

            float ppm = PixelsPerMeter;
            physicsSpace = ContextScene.Physics.PhysicsSpace;

            if(!cachedObjects.Contains(go))
            {
                bodyComp.Initialize(physicsSpace, transform.WorldPosition / ppm, transform.Rotation);
                cachedObjects.Add(go);
            }

            if(bodyComp.physicsBody == null)
                return;

            foreach(var collider in go.Components.Values.OfType<ColliderComponent>())
            {
                if(initializedColliders.Contains(collider))
                    continue;

                collider.Initialize(bodyComp.physicsBody, ppm);
                initializedColliders.Add(collider);
            }
        }

        public void Initialize(HashSet<GameObject> gameobjects)
        {
            foreach(var go in gameobjects)
            {
                InitializeEntity(go);
            }
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if(ContextScene?.Physics == null)
                return;

            physicsSpace = ContextScene.Physics.PhysicsSpace;
            if(physicsSpace == null)
            {
                Log.Error("[Physics Error] Cannot tick PhysicsSystem: physics space is not initialized.");
                return;
            }

            float ppm = PixelsPerMeter;

            // BF28: drop pairs for entities that can no longer be reached
            // before the tick runs.
            PruneStalePairs(gameObjects);

            // Late spawns become part of the simulation on the next tick.
            foreach(var go in gameObjects)
            {
                InitializeEntity(go);
            }

            // Editor-authored transform -> Aether body. Comparing against the body's
            // current pose keeps the post-step physics -> transform sync from feeding back.
            foreach(var go in gameObjects)
            {
                if(!TryGetCachedPair(go, out var bodyComp, out var transform)
                    || bodyComp.physicsBody == null)
                    continue;

                var targetPosition = new Vector2(transform.WorldPosition.X / ppm, transform.WorldPosition.Y / ppm);
                bool moved = Vector2.DistanceSquared(targetPosition, bodyComp.physicsBody.Position) > 0.000001f;
                bool rotated = Math.Abs(transform.Rotation - bodyComp.physicsBody.Rotation) > 0.0001f;
                if(moved || rotated)
                {
                    bodyComp.physicsBody.SetTransform(targetPosition, transform.Rotation);
                }
            }

            physicsSpace.Step(deltaTime);

            // post-step sync physics -> transform
            foreach(var go in gameObjects)
            {
                if(!TryGetCachedPair(go, out var bodyComp, out var transform)
                    || bodyComp.physicsBody == null)
                    continue;

                if(bodyComp.bodyType == BodyType.Dynamic || bodyComp.bodyType == BodyType.Kinematic)
                {
                    transform.WorldPosition = bodyComp.physicsBody.Position * ppm;
                    transform.Rotation = bodyComp.physicsBody.Rotation;
                }
            }
        }
    }
}
