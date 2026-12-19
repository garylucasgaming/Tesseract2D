using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Resolves <see cref="TriggerVolumeComponent"/> volumes each frame (doc 35
    /// §4.4): computes each enabled volume's AABB around its
    /// <see cref="TransformComponent.WorldPosition"/>, tests every scene
    /// transform entity against it, and diffs the inside-set against the
    /// previous frame to fire filtered enter/stay/exit notifications.
    ///
    /// Deferred semantics (reentrancy safety): the per-volume overlap scan
    /// runs FIRST and only records fire lists; the events (and one-shot
    /// disables) are applied after the scan, from copies. A handler may
    /// therefore destroy entities, other volumes or the firing volume itself
    /// without corrupting the pass. One-shot disable is deferred to the very
    /// end of the update, after every volume's events have fired.
    ///
    /// The volume's own entity never triggers it. Candidates must be active
    /// entities with a transform; <c>FilterComponentType</c> narrows them
    /// further (see <see cref="TriggerVolumeComponent.PassesFilter"/>).
    ///
    /// Play-mode only (<c>UsedInEditor</c> stays false, the <c>GameSystem</c>
    /// default). Registered in the gameplay band before the UI/script bands,
    /// so enter/stay/exit land in the same frame scripts read them.
    /// </summary>
    public class TriggerVolumeSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents { get; set; }

        private readonly List<(GameObject Entity, Vector2 Position)> _candidates = new();
        private readonly List<GameObject> _entered = new();
        private readonly List<GameObject> _stayed = new();
        private readonly List<GameObject> _exited = new();
        private readonly List<TriggerVolumeComponent> _disableQueue = new();

        public TriggerVolumeSystem()
        {
            RequiredComponents = Query.Has<TriggerVolumeComponent>().And<TransformComponent>();
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var scene = ContextScene;
            var playing = scene?.Context.PlayState ?? false;
            if(scene == null || !playing)
                return;

            CollectCandidates(scene);

            foreach(var entity in gameObjects)
            {
                var volume = entity.GetComponent<TriggerVolumeComponent>();
                var transform = entity.GetComponent<TransformComponent>();
                if(volume is null || transform is null || !volume.isEnabled)
                    continue;

                ResolveVolume(volume, transform.WorldPosition, entity);
            }

            // Deferred one-shot disable: after every volume's events fired, so
            // a handler disabling the volume cannot skip another volume's
            // notifications this frame.
            foreach(var volume in _disableQueue)
            {
                if(volume.gameObject != null)
                    volume.isEnabled = false;
            }
            _disableQueue.Clear();
        }

        private void CollectCandidates(GameScene scene)
        {
            _candidates.Clear();
            var entities = scene.Entities?.GetEntitiesWithComponent(typeof(TransformComponent));
            if(entities == null)
                return;

            foreach(var entity in entities)
            {
                if(!entity.isActive)
                    continue;

                var transform = entity.GetComponent<TransformComponent>();
                if(transform is null || !transform.isEnabled)
                    continue;

                _candidates.Add((entity, transform.WorldPosition));
            }
        }

        private void ResolveVolume(TriggerVolumeComponent volume, Vector2 center, GameObject volumeEntity)
        {
            _entered.Clear();
            _stayed.Clear();
            _exited.Clear();

            // Occupants destroyed since the previous frame (e.g. by a handler
            // or a gameplay kill) leave the inside-set silently: they are no
            // longer valid event subjects, so no Exited fires for them.
            foreach(var occupant in volume.Occupants)
            {
                if(occupant._isDestroyed || occupant.ContextScene == null)
                    volume.RemoveOccupant(occupant);
            }

            var halfWidth = volume.Width * 0.5f;
            var halfHeight = volume.Height * 0.5f;

            // Pass 1 — inside-set for this frame (no events yet).
            foreach(var (candidateEntity, position) in _candidates)
            {
                if(ReferenceEquals(candidateEntity, volumeEntity))
                    continue;

                var inside =
                    position.X >= center.X - halfWidth && position.X <= center.X + halfWidth &&
                    position.Y >= center.Y - halfHeight && position.Y <= center.Y + halfHeight;

                if(!inside)
                {
                    if(volume.HasOccupant(candidateEntity))
                    {
                        volume.RemoveOccupant(candidateEntity);
                        _exited.Add(candidateEntity);
                    }
                    continue;
                }

                if(!volume.PassesFilter(candidateEntity))
                    continue;

                if(volume.HasOccupant(candidateEntity))
                {
                    _stayed.Add(candidateEntity);
                }
                else
                {
                    volume.AddOccupant(candidateEntity);
                    _entered.Add(candidateEntity);
                }
            }

            // Pass 2 — fire from the recorded lists (snapshot copies; handlers
            // may destroy anything without re-entering the scan).
            foreach(var entered in _entered)
                volume.RaiseEntered(entered);
            foreach(var stayed in _stayed)
                volume.RaiseStay(stayed);
            foreach(var exited in _exited)
                volume.RaiseExited(exited);

            if(volume.OneShot && _entered.Count > 0 && !volume.IsConsumed)
            {
                volume.MarkConsumed();
                _disableQueue.Add(volume);
            }
        }
    }
}
