using Engine.Core.ECS.Attributes;
using nkast.Aether.Physics2D.Collision.Shapes;

namespace Engine.Core.ECS.Components
{
    public class CircleColliderComponent : ColliderComponent
    {
        private float _radius = 20f;

        [Header("Shape")]
        [Min(1)]
        [Step(1)]
        [Unit("px")]
        public float Radius
        {
            get => _radius;
            set => _radius = value;
        }

        public override void CreateShape(float pixelsPerMeter)
        {
            float safePpm = pixelsPerMeter <= 0f ? 64f : pixelsPerMeter;
            float radiusInMeters = _radius / safePpm;

            // Offset is in pixels relative to the GameObject's transform origin, same
            // units as Radius; converted to body-local meters for the circle's position.
            var circle = new CircleShape(radiusInMeters, Density);
            circle.Position = Offset / safePpm;

            this.shape = circle;
        }
    }
}