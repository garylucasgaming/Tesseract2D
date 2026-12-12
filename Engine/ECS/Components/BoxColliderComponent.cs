using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Collision.Shapes;
using nkast.Aether.Physics2D.Common;
using Engine.Core.ECS.Attributes;

namespace Engine.Core.ECS.Components
{
    public class BoxColliderComponent : ColliderComponent
    {
        private Vector2 _size = new Vector2(20, 20);

        [Header("Shape")]
        [VectorLabels("W", "H")]
        [Min(1)]
        [Unit("px")]
        public Vector2 Size
        {
            get => _size;
            set => _size = value; // Simple assignment; no math during loading!
        }

        public override void CreateShape(float pixelsPerMeter)
        {
            float safePpm = pixelsPerMeter <= 0f ? 64f : pixelsPerMeter;

            // Half-width and half-height in meters
            float hx = (_size.X / safePpm) / 2f;
            float hy = (_size.Y / safePpm) / 2f;

            // Offset is in pixels relative to the GameObject's transform origin, same
            // units as Size; converted to body-local meters so the box is centered on it.
            var vertices = PolygonTools.CreateRectangle(hx, hy);
            var offsetInMeters = Offset / safePpm;
            for(int i = 0; i < vertices.Count; i++)
                vertices[i] += offsetInMeters;

            this.shape = new PolygonShape(vertices, Density);
        }
    }
}