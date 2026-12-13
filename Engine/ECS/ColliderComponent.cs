using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Collision.Shapes;
using nkast.Aether.Physics2D.Dynamics;
using nkast.Aether.Physics2D.Dynamics.Contacts;
using System;

namespace Engine.Core.ECS
{
    public abstract class ColliderComponent : GameComponent
    {
        [HideInInspector]
        public Fixture collider;

        [HideInInspector]
        public Shape shape;

        [HideInInspector]
        public Body physicsBody;

        private Category _collisionCategory = Category.All;
        private Category _collisionMask = Category.All;
        private bool _isTrigger = false;
        private float _friction = 0.2f;
        private float _restitution = 0.0f;
        private float _density = 1.0f;
        private Vector2 _offset;

        [Unit("px")]
        public Vector2 Offset
        {
            get => _offset;
            set => _offset = value;
        }

        [FlagsMask]
        public Category collisionCategory
        {
            get => collider != null ? collider.CollisionCategories : _collisionCategory;
            set
            {
                _collisionCategory = value;
                if(collider != null)
                    collider.CollisionCategories = value;
            }
        }

        [FlagsMask]
        public Category collisionMask
        {
            get => collider != null ? collider.CollidesWith : _collisionMask;
            set
            {
                _collisionMask = value;
                if(collider != null)
                    collider.CollidesWith = value;
            }
        }

        public bool isTrigger
        {
            get => collider != null ? collider.IsSensor : _isTrigger;
            set
            {
                _isTrigger = value;
                if(collider != null)
                    collider.IsSensor = value;
            }
        }

        [Range(0, 1, 0.01f)]
        [Precision(2)]
        public float friction
        {
            get => collider != null ? collider.Friction : _friction;
            set
            {
                _friction = value;
                if(collider != null)
                    collider.Friction = value;
            }
        }

        [Range(0, 1, 0.01f)]
        [Precision(2)]
        public float restitution
        {
            get => collider != null ? collider.Restitution : _restitution;
            set
            {
                _restitution = value;
                if(collider != null)
                    collider.Restitution = value;
            }
        }

        [Min(0)]
        [Step(0.1)]
        [Precision(2)]
        public float Density
        {
            get => _density;
            set => _density = value;
        }

        [HideInInspector]
        public Action<GameObject>? OnCollisionEnterEvent;
        [HideInInspector]
        public Action<GameObject>? OnCollisionExitEvent;
        [HideInInspector]
        public Action<GameObject>? BeforeCollisionEvent;
        [HideInInspector]
        public Action<GameObject>? AfterCollisionEvent;

        // Contact-payload variants; the other collider is resolved via the other fixture's Tag,
        // which Initialize sets to the owning ColliderComponent.
        [HideInInspector]
        public Action<CollisionContact>? OnCollisionEnterContactEvent;
        [HideInInspector]
        public Action<CollisionContact>? OnCollisionExitContactEvent;
        [HideInInspector]
        public Action<CollisionContact>? BeforeCollisionContactEvent;
        [HideInInspector]
        public Action<CollisionContact>? AfterCollisionContactEvent;

        /// <summary>
        /// Deferred shape-creation logic implemented by box, circle, or polygon sub-types.
        /// </summary>
        public abstract void CreateShape(float pixelsPerMeter);

        public void Initialize(Body body, float pixelsPerMeter)
        {
            physicsBody = body;

            // 1. Compile the physical shape with the active scene's PPM
            CreateShape(pixelsPerMeter);

            if(shape == null)
            {
                Log.Error($"[Physics Error] Shape failed to generate for collider on '{gameObject?.Name}'");
                return;
            }

            // 2. 💡 FIXED: Assign the newly created fixture back to our tracker!
            collider = body.CreateFixture(shape);

            // Tag the fixture so CollisionContact can resolve the owning collider
            // of the other fixture in a pair.
            collider.Tag = this;

            // 3. Apply settings configured in Editor
            collider.CollisionCategories = _collisionCategory;
            collider.CollidesWith = _collisionMask;
            collider.IsSensor = _isTrigger;
            collider.Friction = _friction;
            collider.Restitution = _restitution;

            // 4. Hook up events safely now that collider is assigned
            collider.BeforeCollision += BeforeCollision;
            collider.AfterCollision += AfterCollision;
            collider.OnCollision += OnCollisionEnter;
            collider.OnSeparation += OnCollisionExit;
        }

        /// <summary>
        /// Destroy-time unhook (leak/ghost-callback fix): a destroyed collider
        /// must stop receiving fixture callbacks. The fixture itself dies with
        /// the entity's body — the physics system removes that body from the
        /// world on the next tick (outside the Step, since Destroy can run
        /// inside a collision callback where Aether forbids structural world
        /// changes). Dropping the delegates and references here is safe even
        /// mid-Step and keeps them from outliving the component.
        /// </summary>
        public override void OnDestroy()
        {
            if(collider != null)
            {
                collider.BeforeCollision -= BeforeCollision;
                collider.AfterCollision -= AfterCollision;
                collider.OnCollision -= OnCollisionEnter;
                collider.OnSeparation -= OnCollisionExit;
            }

            collider = null!;
            physicsBody = null!;
            base.OnDestroy();
        }

        // Fixture callbacks can still arrive after the component was detached
        // from its GameObject (destroy-time unhook above covers destroyed
        // colliders; a detached-but-alive one has no such hook). Bail instead
        // of dereferencing a null gameObject.
        private void OnCollisionExit(Fixture sender, Fixture other, Contact contact)
        {
            if(gameObject == null)
                return;

            OnCollisionExitEvent?.Invoke(gameObject);
            OnCollisionExitContactEvent?.Invoke(new CollisionContact(other, contact));
        }

        private bool OnCollisionEnter(Fixture sender, Fixture other, Contact contact)
        {
            if(gameObject == null)
                return true;

            // BF28: per-contact lines fire for every contact, every physics
            // step, and flooded the editor console's 500-line log buffer.
            // Silent by default; enable the verbosity gate (env
            // TESSERACT2D_VERBOSE, or Log.Verbose in code) to restore them.
            if(Log.Verbose)
                Log.Info($"[Collision Event] {gameObject.Name} collided with body at {other.Body.Position*64}");
            OnCollisionEnterEvent?.Invoke(gameObject);
            OnCollisionEnterContactEvent?.Invoke(new CollisionContact(other, contact));
            return true;
        }

        private void AfterCollision(Fixture sender, Fixture other, Contact contact, ContactVelocityConstraint impulse)
        {
            if(gameObject == null)
                return;

            AfterCollisionEvent?.Invoke(gameObject);
            AfterCollisionContactEvent?.Invoke(new CollisionContact(other, contact));
        }

        private bool BeforeCollision(Fixture sender, Fixture other)
        {
            if(gameObject == null)
                return true;

            BeforeCollisionEvent?.Invoke(gameObject);
            BeforeCollisionContactEvent?.Invoke(new CollisionContact(other, contact: null));
            return true;
        }
    }
}