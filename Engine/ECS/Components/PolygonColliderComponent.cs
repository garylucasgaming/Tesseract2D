using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Collision.Shapes;
using nkast.Aether.Physics2D.Common;
using System.Collections.Generic;

namespace Engine.Core.ECS.Components
{
    public class PolygonColliderComponent : ColliderComponent
    {
        private List<Vector2> _vertices = new List<Vector2>();

        [Header("Shape")]
        public List<Vector2> Vertices
        {
            get => _vertices;
            set => _vertices = value;
        }

        public override void CreateShape(float pixelsPerMeter)
        {
            if(_vertices == null || _vertices.Count == 0)
                return;

            float safePpm = pixelsPerMeter <= 0f ? 64f : pixelsPerMeter;

            // Offset is in pixels relative to the GameObject's transform origin, in the
            // same units as the raw vertex data; converted to body-local meters.
            var offsetInMeters = Offset / safePpm;

            var scaledVertices = new Vertices(_vertices.Count);
            foreach(var vertex in _vertices)
            {
                scaledVertices.Add(vertex / safePpm + offsetInMeters);
            }

            this.shape = new PolygonShape(scaledVertices, Density);
        }
    }
}