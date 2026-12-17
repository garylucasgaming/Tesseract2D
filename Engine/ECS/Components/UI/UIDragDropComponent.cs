using Engine.Core.Runtime;
using System;
using System.ComponentModel;

namespace Engine.Core.ECS.Components.UI
{
    /// <summary>
    /// Makes a canvas child element draggable: press inside the element's
    /// rect and <c>UIInputSystem</c> moves the element's transform with the
    /// mouse until release (cards in a hand, inventory slots, editor-ish
    /// rearranging). Drop targets are sibling elements carrying
    /// <see cref="UIDropTargetComponent"/>; the hit test uses the same
    /// origin/scale rect math as the hover/click path, in the same canvas
    /// space the drag started in.
    /// <para>
    /// Events follow the <see cref="UIElementComponent"/> pattern
    /// (<see cref="GameEvent"/>? authored in the Inspector, invoked by the
    /// system). System-owned readback: <see cref="IsDragging"/> while the
    /// drag is live, <see cref="LastDropTarget"/> set on drop (null when
    /// released over no target). Getter-only state is auto-skipped by the
    /// reflection serializer; the GameEvent? members serialize like every
    /// component.
    /// </para>
    /// </summary>
    public class UIDragDropComponent : GameComponent
    {
        private bool _isDragging;
        private GameObject? _lastDropTarget;

        [Browsable(false)]
        public bool IsDragging => _isDragging;

        /// <summary>Drop target under the release point of the latest drag (null when none; stays set after the drag ends).</summary>
        [Browsable(false)]
        public GameObject? LastDropTarget => _lastDropTarget;

        // Engine.Core-internal mutation surface for UIInputSystem (same assembly).
        internal void SetDragging(bool dragging) => _isDragging = dragging;
        internal void SetDropTarget(GameObject? target) => _lastDropTarget = target;

        public GameEvent? DragStarted { get; set; } = new GameEvent();
        public GameEvent? Dropped { get; set; } = new GameEvent();
    }
}
