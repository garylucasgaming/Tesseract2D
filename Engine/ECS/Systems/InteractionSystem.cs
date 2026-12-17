using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Resolves <see cref="InteractionComponent"/> targets each frame: finds
    /// the nearest enabled <see cref="PlayerControllerComponent"/> entity
    /// (the interactor), reports <see cref="InteractionComponent.InRange"/>
    /// for prompt rendering, and on the interact action's press edge fires
    /// <see cref="InteractionComponent.OnInteract"/> (and consumes
    /// <see cref="InteractionComponent.OneShot"/> targets).
    /// <para>
    /// Per press edge, exactly ONE target fires: the in-range (and not
    /// consumed) target nearest its interactor, first candidate winning
    /// distance ties — overlapping targets never fan out the same press.
    /// The press edge is consumed from the same <see cref="InputManager"/>
    /// window <c>PlayerControllerSystem</c> reads — a player with its own
    /// <c>InteractAction</c> fires BOTH its authored
    /// <c>OnInteractPressed</c> GameEvent and the winning target's
    /// <see cref="InteractionComponent.OnInteract"/> in the same frame; wire
    /// only one in a scene. Play-mode only (<c>UsedInEditor</c> stays false,
    /// the <c>GameSystem</c> default), registered directly after
    /// <c>PlayerControllerSystem</c>.
    /// </para>
    /// </summary>
    public class InteractionSystem : GameSystem
    {
        private readonly InputManager _inputManager;

        public override IComponentQuery RequiredComponents { get; set; }

        public InteractionSystem(InputManager inputManager)
        {
            _inputManager = inputManager;
            RequiredComponents = Query.Has<InteractionComponent>().And<TransformComponent>();
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var playing = ContextScene?.Context.PlayState ?? false;
            if(!playing)
                return;

            // The interactor pool is resolved once per frame (not per target):
            // every enabled PlayerControllerComponent entity with a transform
            // is a candidate; the nearest candidate inside a target's radius
            // is that target's interactor for this frame.
            var interactors = CollectInteractors();

            // Pass 1 — proximity state for every target (prompt rendering),
            // and collect the press-edge candidates.
            InteractionComponent? winner = null;
            float winnerDistanceSq = float.MaxValue;

            foreach(var entity in gameObjects)
            {
                var interaction = entity.GetComponent<InteractionComponent>();
                if(interaction is null || !interaction.isEnabled)
                    continue;

                var transform = entity.GetComponent<TransformComponent>();
                if(transform is null)
                    continue;

                var (interactor, distanceSq) = FindNearestInteractor(interactors, transform.WorldPosition, interaction.Radius);
                interaction.SetSystemRange(interactor != null, interactor);

                if(interactor == null || interaction.IsConsumed)
                    continue;

                // Explicit per-target action first; empty falls back to the
                // interactor's own interact action.
                var actionName = !string.IsNullOrWhiteSpace(interaction.InteractAction)
                    ? interaction.InteractAction
                    : interactor.GetComponent<PlayerControllerComponent>()?.InteractAction;

                if(string.IsNullOrWhiteSpace(actionName) || !_inputManager.WasActionPressed(actionName))
                    continue;

                // Same press edge may light up several targets: only the one
                // nearest its interactor fires, first candidate wins ties.
                if(distanceSq < winnerDistanceSq)
                {
                    winnerDistanceSq = distanceSq;
                    winner = interaction;
                }
            }

            // Pass 2 — fire exactly one target per press edge (releases
            // intentionally fire nothing here).
            if(winner == null)
                return;

            winner.OnInteract?.Invoke();
            if(winner.OneShot)
                winner.MarkConsumed();
        }

        private List<(GameObject Entity, Vector2 Position, PlayerControllerComponent Controller)> CollectInteractors()
        {
            var interactors = new List<(GameObject, Vector2, PlayerControllerComponent)>();
            var scene = ContextScene;
            if(scene?.Entities == null)
                return interactors;

            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(PlayerControllerComponent)))
            {
                if(!entity.isActive)
                    continue;

                var controller = entity.GetComponent<PlayerControllerComponent>();
                if(controller is null || !controller.isEnabled)
                    continue;

                var transform = entity.GetComponent<TransformComponent>();
                if(transform is null)
                    continue;

                interactors.Add((entity, transform.WorldPosition, controller));
            }

            return interactors;
        }

        private static (GameObject? Entity, float DistanceSq) FindNearestInteractor(
            List<(GameObject Entity, Vector2 Position, PlayerControllerComponent Controller)> interactors,
            Vector2 targetPosition, float radius)
        {
            GameObject? nearest = null;
            float nearestDistanceSq = radius * radius;

            foreach(var candidate in interactors)
            {
                float distanceSq = Vector2.DistanceSquared(targetPosition, candidate.Position);
                if(distanceSq > nearestDistanceSq)
                    continue;

                nearestDistanceSq = distanceSq;
                nearest = candidate.Entity;
            }

            return (nearest, nearestDistanceSq);
        }
    }
}
