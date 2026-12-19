using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Rectangular trigger volume (doc 35 §4.4): fires filtered
    /// enter/stay/exit notifications for entities whose transform point falls
    /// inside the axis-aligned box centered on the owning entity's
    /// <see cref="TransformComponent.WorldPosition"/> with the authored
    /// <see cref="Width"/>×<see cref="Height"/> extents. Reusable for pickups,
    /// goals, interaction zones and similar one-shot/filtered events across
    /// templates; geometry and filtering stay engine-neutral (no physics
    /// dependency — a point-vs-AABB test against transform positions).
    ///
    /// Filtering: <see cref="FilterComponentType"/> names a component type
    /// (short or full name, case-insensitive) the entering entity must carry;
    /// empty accepts every entity with a transform. One-shot semantics:
    /// <see cref="OneShot"/> disables the volume (deferred to the end of the
    /// <see cref="Systems.TriggerVolumeSystem"/> update, so handlers cannot
    /// re-enter) after the first <see cref="Entered"/> fire; re-enabling
    /// resets all runtime state.
    ///
    /// Events are plain delegates carrying the subject entity (a parameterless
    /// <see cref="GameEvent"/> cannot carry the enterer). Handlers may
    /// safely destroy entities or the volume itself: the system fires from
    /// per-frame snapshots and applies one-shot disables after the full pass.
    /// </summary>
    public class TriggerVolumeComponent : GameComponent
    {
        [Header("Volume")]
        [Min(0)]
        [Step(1f)]
        [Unit("px")]
        public float Width = 64f;

        [Min(0)]
        [Step(1f)]
        [Unit("px")]
        public float Height = 64f;

        /// <summary>Component type name an entering entity must carry (short or full, case-insensitive); empty = any transform entity.</summary>
        public string FilterComponentType = string.Empty;

        /// <summary>Fire <see cref="Entered"/> exactly once, then disable the volume (deferred to the end of the system update).</summary>
        public bool OneShot = false;

        // ------------------------------------------------------------------
        // Occupant state (system-owned, getter-only public; internal mutation
        // surface for TriggerVolumeSystem, same assembly).
        // ------------------------------------------------------------------

        private readonly HashSet<GameObject> _occupants = new();
        private bool _consumed;

        /// <summary>Entities currently inside the volume (latest frame).</summary>
        [Browsable(false)]
        public IReadOnlyCollection<GameObject> Occupants => _occupants;

        [Browsable(false)]
        public int OccupantCount => _occupants.Count;

        [Browsable(false)]
        public bool HasOccupants => _occupants.Count > 0;

        internal bool IsConsumed => _consumed;

        /// <summary>Fired for each entity that enters the volume this frame.</summary>
        public event Action<GameObject>? Entered;

        /// <summary>Fired each frame for every entity that was and remains inside.</summary>
        public event Action<GameObject>? Stay;

        /// <summary>Fired for each entity that left since the previous frame.</summary>
        public event Action<GameObject>? Exited;

        public override void OnEnabled()
        {
            // Re-enabling a (one-shot or manually disabled) volume restarts it
            // clean: no stale occupants, no consumed state.
            _occupants.Clear();
            _consumed = false;
            base.OnEnabled();
        }

        internal bool PassesFilter(GameObject candidate)
        {
            if(string.IsNullOrWhiteSpace(FilterComponentType))
                return true;

            foreach(var component in candidate.Components.Values)
            {
                var type = component.GetType();
                if(string.Equals(type.Name, FilterComponentType, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(type.FullName, FilterComponentType, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        // Engine.Core-internal mutation surface for TriggerVolumeSystem.

        internal void AddOccupant(GameObject entity) => _occupants.Add(entity);
        internal void RemoveOccupant(GameObject entity) => _occupants.Remove(entity);
        internal bool HasOccupant(GameObject entity) => _occupants.Contains(entity);
        internal void MarkConsumed() => _consumed = true;
        internal void RaiseEntered(GameObject entity) => Entered?.Invoke(entity);
        internal void RaiseStay(GameObject entity) => Stay?.Invoke(entity);
        internal void RaiseExited(GameObject entity) => Exited?.Invoke(entity);
    }
}
