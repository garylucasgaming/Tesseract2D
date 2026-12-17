using Engine.Core.Runtime;
using System.ComponentModel;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Marks a canvas child element as a drop target for
    /// <see cref="UIDragDropComponent"/> drags: when a drag ends over this
    /// element's rect (same origin/scale hit test as hover/click), the system
    /// fires <see cref="ReceivedDrop"/> on the target and
    /// <see cref="UIDragDropComponent.Dropped"/> on the drag source.
    /// <para>
    /// <see cref="LastDraggedElement"/> is system-owned readback for scripts
    /// resolving what was dropped here this run; getter-only state is
    /// auto-skipped by the reflection serializer.
    /// </para>
    /// </summary>
    public class UIDropTargetComponent : GameComponent
    {
        private GameObject? _lastDraggedElement;

        /// <summary>The drag source of the latest drop received (null until the first one).</summary>
        [Browsable(false)]
        public GameObject? LastDraggedElement => _lastDraggedElement;

        // Engine.Core-internal mutation surface for UIInputSystem (same assembly).
        internal void SetDraggedElement(GameObject? source) => _lastDraggedElement = source;

        public GameEvent? ReceivedDrop { get; set; } = new GameEvent();
    }
}
