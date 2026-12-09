namespace Editor.Backend.Tests.SceneGraphNameCollisions
{
    /// <summary>
    /// Two distinct component types that share one short type name. A live
    /// GameObject stores components keyed by <c>Type</c>
    /// (<c>Engine\ECS\GameObject.cs:46</c>), so this is the only way the
    /// hierarchy DTO can list one type name twice — exactly what the scene
    /// graph projection's <c>#n</c> duplicate-id suffix handles. Deliberately
    /// named so no saved scene references them: component names resolve by
    /// short name at load time, and a collision on a name scene data uses
    /// would make those components ambiguous on reload.
    /// </summary>
    namespace Probes
    {
        public sealed class DupeProbeComponent : Engine.Core.ECS.GameComponent
        {
        }
    }

    namespace ProbesAlt
    {
        public sealed class DupeProbeComponent : Engine.Core.ECS.GameComponent
        {
        }
    }
}
