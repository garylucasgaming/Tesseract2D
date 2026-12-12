using nkast.Aether.Physics2D.Collision;
using nkast.Aether.Physics2D.Dynamics;
using nkast.Aether.Physics2D.Dynamics.Contacts;

namespace Engine.Core.ECS
{
    /// <summary>
    /// Payload describing a collision involving a ColliderComponent's fixture.
    /// Positions are in physics meters (divide/multiply by the scene's pixels-per-meter
    /// for pixel-space values).
    /// </summary>
    public readonly struct CollisionContact
    {
        /// <summary>The other collider involved in the contact, resolved from the other fixture's Tag. Null for colliders without a ColliderComponent (e.g. tilemap fixtures).</summary>
        public readonly ColliderComponent? otherCollider;

        /// <summary>The other fixture involved in the contact.</summary>
        public readonly Fixture otherFixture;

        /// <summary>The body owning the other fixture.</summary>
        public readonly Body otherBody;

        /// <summary>The physics contact. Null on BeforeCollision, where Aether does not supply one yet.</summary>
        public readonly Contact? contact;

        /// <summary>The other body's world position, in meters.</summary>
        public Microsoft.Xna.Framework.Vector2 OtherWorldPosition => otherBody.Position;

        /// <summary>The contact manifold (local-to-fixture-A geometry). Null when <see cref="contact"/> is null.</summary>
        public Manifold? Manifold => contact?.Manifold;

        public CollisionContact(Fixture otherFixture, Contact? contact)
        {
            this.otherFixture = otherFixture;
            this.otherBody = otherFixture.Body;
            this.otherCollider = otherFixture.Tag as ColliderComponent;
            this.contact = contact;
        }
    }
}
