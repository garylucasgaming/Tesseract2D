using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Jump-through (one-way) platform flag for an entity that carries
    /// <see cref="PhysicsBodyComponent"/> + a collider. <c>PhysicsSystem</c>
    /// installs a per-scene Aether <c>ContactManager.PreSolve</c> filter:
    /// a contact against this entity's fixtures only resolves when its world
    /// normal aligns with <see cref="PlatformNormal"/> (dot ≥ 0.5) — bodies
    /// landing on the marked face collide, bodies touching the underside or
    /// the sides pass straight through.
    /// <para>
    /// Y grows downward (gravity +Y), so the default normal (0, −1) marks the
    /// screen-top face: the classic platformer "solid on top, pass from
    /// below" behavior. A zeroed <see cref="PlatformNormal"/> falls back to
    /// that default solid top (the filter never treats zero as pass-through).
    /// Drop-through is done by a script toggling <c>isEnabled</c> off for a
    /// moment.
    /// </para>
    /// <para>
    /// Serialized via reflection like every component (a plain
    /// <see cref="Vector2"/> field round-trips through
    /// <c>ComponentSerializer</c>). Tilemap fixtures are NOT one-way: this
    /// component is entity-authored (Aether <c>EdgeShape</c>-capable thin
    /// boxes, verified supported in Aether.Physics2D 2.2.0).
    /// </para>
    /// </summary>
    public class OneWayPlatformComponent : GameComponent
    {
        [Header("One-Way Platform")]
        [HelpBox("Scene-space direction of the solid face. Default (0, -1) = screen-up (Y grows downward); zero falls back to the default solid top. Contacts resolve only when their normal aligns with this; underside/side contacts pass through. Drop-through: toggle isEnabled off briefly.")]
        public Vector2 PlatformNormal = new Vector2(0f, -1f);
    }
}
