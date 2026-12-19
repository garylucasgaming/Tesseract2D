using Engine.Core.ECS.Components;
using Engine.Core.ECS.Managers;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Common;
using nkast.Aether.Physics2D.Dynamics;
using nkast.Aether.Physics2D.Dynamics.Contacts;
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

        // Horizontal rider carry: kinematic bodies whose authored transform moved
        // get a one-tick carry velocity (see the pre-step sync). The set tracks
        // exactly which bodies that velocity was set on so it is cleared right
        // after the step — a dwelling mover must not coast, and kinematic bodies
        // whose velocity is driven elsewhere (PhysicsPathfindingSystem steering,
        // CharacterControllerSystem) are never stomped by the carry pass.
        private readonly HashSet<Body> _kinematicCarryBodies = new();

        /// <summary>
        /// A kinematic transform delta implying more than this speed (m/s) is
        /// treated as a teleport (scene respawn, scripted repositioning) and
        /// falls back to SetTransform — applying it as velocity would fling
        /// standing riders across the map.
        /// </summary>
        private const float MaxKinematicCarrySpeed = 100f;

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

        // ------------------------------------------------------------------
        // One-way (jump-through) platform filtering
        // ------------------------------------------------------------------

        /// <summary>
        /// The world instance the one-way PreSolve filter is currently hooked
        /// into. A scene recreating its <see cref="PhysicsManager"/> gets a new
        /// Aether World; the hook re-points on the first tick that sees the
        /// change (the old World dies with its manager — leaving the delegate
        /// subscribed there is harmless).
        /// </summary>
        private World? _oneWayHookedWorld;

        /// <summary>
        /// One-way platform alignment threshold (cosine): a contact resolves
        /// only when its world normal is within 60° of the platform's
        /// <see cref="OneWayPlatformComponent.PlatformNormal"/>. Below it,
        /// underside and side contacts pass through.
        /// </summary>
        private const float OneWayAlignmentThreshold = 0.5f;

        /// <summary>
        /// Resolves the one-way flag for a fixture: fixture <c>Tag</c> holds
        /// the owning <see cref="ColliderComponent"/> (set by
        /// <c>ColliderComponent.Initialize</c>), whose GameObject may carry
        /// <see cref="OneWayPlatformComponent"/>. Tilemap fixtures have no Tag
        /// and never resolve one-way here.
        /// </summary>
        private static OneWayPlatformComponent? ResolveOneWayPlatform(Fixture? fixture)
        {
            if (fixture?.Tag is not ColliderComponent collider)
                return null;

            var owner = collider.gameObject;
            if (owner == null)
                return null;

            return owner.GetComponent<OneWayPlatformComponent>();
        }

        /// <summary>
        /// Per-contact pre-solve filter (called by Aether after the manifold is
        /// updated for this step, before the solver runs): contacts against a
        /// <see cref="OneWayPlatformComponent"/> entity resolve only when the
        /// world normal — oriented platform → mover — aligns with the
        /// platform's solid face. Runs every step, so a mover that passes
        /// through and then falls back onto the marked face lands normally;
        /// the disabled state does not stick.
        /// </summary>
        private void FilterOneWayContacts(Contact contact, ref nkast.Aether.Physics2D.Collision.Manifold oldManifold)
        {
            var platformA = ResolveOneWayPlatform(contact.FixtureA);
            var platformB = ResolveOneWayPlatform(contact.FixtureB);
            if (platformA == null && platformB == null)
                return;

            var platform = platformA ?? platformB!;
            if (!platform.isEnabled)
                return;

            // Sensors never resolve anyway; disabling them would also suppress
            // their trigger callbacks, so leave sensor contacts untouched.
            if (contact.FixtureA.IsSensor || contact.FixtureB.IsSensor)
                return;

            var manifold = contact.Manifold;
            if (!contact.IsTouching || manifold.PointCount == 0)
                return;

            // LocalNormal lives in fixtureA's body frame; rotate into world
            // space (fixtures share their body's frame in this engine).
            var bodyA = contact.FixtureA.Body;
            float cos = MathF.Cos(bodyA.Rotation), sin = MathF.Sin(bodyA.Rotation);
            var normal = new Vector2(
                manifold.LocalNormal.X * cos - manifold.LocalNormal.Y * sin,
                manifold.LocalNormal.X * sin + manifold.LocalNormal.Y * cos);

            // The manifold normal points from fixtureA toward fixtureB. Orient
            // it platform → mover so the alignment test is direction-stable.
            if (platformA == null)
                normal = -normal;

            var solid = platform.PlatformNormal;
            float lengthSq = solid.LengthSquared();
            // A zeroed normal falls back to the default solid top (0, -1) —
            // zero never means pass-through; drop-through is isEnabled.
            solid = lengthSq < 1e-12f ? new Vector2(0f, -1f) : solid / MathF.Sqrt(lengthSq);

            // Underside/side contacts don't align with the solid face.
            if (Vector2.Dot(normal, solid) < OneWayAlignmentThreshold)
                contact.Enabled = false;
        }

        /// <summary>
        /// Hooks the one-way platform filter into the active Aether world
        /// (once per world instance — see <see cref="_oneWayHookedWorld"/>).
        /// </summary>
        private void HookOneWayFilter(World world)
        {
            if (ReferenceEquals(_oneWayHookedWorld, world))
                return;

            if (_oneWayHookedWorld != null)
                _oneWayHookedWorld.ContactManager.PreSolve -= FilterOneWayContacts;

            world.ContactManager.PreSolve += FilterOneWayContacts;
            _oneWayHookedWorld = world;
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

            // One-way platform filtering lives inside the Aether world's
            // PreSolve pass (runs after the manifold update, before solving —
            // verified against Aether.Physics2D.MG 2.2.0: Contact.Enabled
            // suppresses the step's solver pass and resets on the next
            // touch transition, so the filter must re-evaluate every step).
            HookOneWayFilter(physicsSpace);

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

                // Kinematic movers (PathFollower platforms) sync through velocity,
                // not SetTransform: a teleported kinematic body has zero linear
                // velocity, so the solver's friction at the platform/rider contact
                // can never impart the platform's motion to a dynamic body standing
                // on it — the horizontal moving-platform rider carry gap. The
                // remaining transform delta becomes a one-tick linear velocity, so
                // the body still lands on its authored pose (velocity * dt == delta)
                // while the solver can push riders with it.
                if(bodyComp.bodyType == BodyType.Kinematic)
                {
                    if(rotated)
                    {
                        bodyComp.physicsBody.SetTransform(targetPosition, transform.Rotation);
                    }
                    else if(moved && deltaTime > 0f)
                    {
                        var remaining = targetPosition - bodyComp.physicsBody.Position;
                        float carrySpeed = remaining.Length() / deltaTime;
                        if(carrySpeed <= MaxKinematicCarrySpeed)
                        {
                            bodyComp.physicsBody.LinearVelocity = remaining / deltaTime;
                            _kinematicCarryBodies.Add(bodyComp.physicsBody);
                        }
                        else
                        {
                            // Transform jump far beyond any mover speed: teleport.
                            bodyComp.physicsBody.SetTransform(targetPosition, transform.Rotation);
                        }
                    }

                    continue;
                }

                if(moved || rotated)
                {
                    bodyComp.physicsBody.SetTransform(targetPosition, transform.Rotation);
                }
            }

            physicsSpace.Step(deltaTime);

            // The step consumed the one-tick kinematic carry velocities: clear
            // them so a dwelling mover doesn't coast on the previous tick's
            // velocity and so velocity-driven kinematic consumers (pathfinding
            // steering, character controllers) are never affected.
            if(_kinematicCarryBodies.Count > 0)
            {
                foreach(var carriedBody in _kinematicCarryBodies)
                    carriedBody.LinearVelocity = Vector2.Zero;
                _kinematicCarryBodies.Clear();
            }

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
