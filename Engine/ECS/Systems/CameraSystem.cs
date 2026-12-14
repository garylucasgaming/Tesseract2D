using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Writes the authored runtime camera into this scene's own
    /// <see cref="GameScene.ActiveCamera"/> while the simulation plays. It never
    /// touches <see cref="SessionGlobals.EditorCamera"/>. When the scene has no
    /// usable camera component, <see cref="GameScene.HasActiveCamera"/> stays false
    /// and renderers keep the editor camera. Each scene owns its camera output, so
    /// multi-scene frames need no extra machinery.
    /// </summary>
    public class CameraSystem : GameSystem
    {
        private sealed class CameraState
        {
            public Vector2 Position;
        }

        private readonly Dictionary<GameCameraComponent, CameraState> _states = new();
        private bool _needsReset = true;

        public override IComponentQuery RequiredComponents { get; set; }

        public CameraSystem()
        {
            RequiredComponents = Query.Has<GameCameraComponent>().And<TransformComponent>();
            UsedInEditor = false;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if (ContextScene?.Context.PlayState != true)
                return;

            if (_needsReset)
            {
                // A new play session starts from the authored transforms; smoothing
                // state from the previous session must not leak in.
                _states.Clear();
                _needsReset = false;
            }

            var (selected, selectedTransform) = SelectCamera(gameObjects);
            if (selected is null || selectedTransform is null)
            {
                ContextScene.HasActiveCamera = false;
                return;
            }

            var state = GetState(selected, selectedTransform.WorldPosition);
            var output = ComputeOutput(selected, selectedTransform, state, deltaTime);

            selected.TargetPosition = output.target;
            selected.Position = output.final;

            ContextScene.ActiveCamera.Position = output.final;
            ContextScene.ActiveCamera.Zoom = Math.Max(0.01f, selected.Zoom);
            ContextScene.ActiveCamera.Rotation = selected.IgnoreRotation ? 0f : selected.Rotation;
            ContextScene.ActiveCamera.BackgroundColor = selected.BackgroundColor;
            ContextScene.HasActiveCamera = true;
        }

        public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
        {
            // SystemsManager.Render always runs, which makes this the play-stop
            // watcher: the next session must re-seed camera state.
            TickWhenNotPlaying();
        }

        /// <summary>Always-on tick; flags a state reset and drops the active-camera claim once play ends.</summary>
        public void TickWhenNotPlaying()
        {
            if (ContextScene?.Context.PlayState == true)
                return;

            _needsReset = true;
            ContextScene.HasActiveCamera = false;
        }

        private (GameCameraComponent?, TransformComponent?) SelectCamera(HashSet<GameObject> gameObjects)
        {
            GameCameraComponent? selected = null;
            TransformComponent? selectedTransform = null;

            // The warm set is a hash set with no stable order; the entity manager's
            // component bucket is insertion-ordered, so "first camera added wins"
            // is deterministic.
            foreach(var entity in ContextScene.Entities.GetEntitiesWithComponent(typeof(GameCameraComponent)))
            {
                if(!entity.isActive || !gameObjects.Contains(entity))
                    continue;

                var component = entity.GetComponent<GameCameraComponent>();
                if(component is null || !component.isEnabled)
                    continue;

                var transform = entity.GetComponent<TransformComponent>();
                if(transform is null)
                    continue;

                if(selected is null || (!selected.IsPrimary && component.IsPrimary))
                {
                    selected = component;
                    selectedTransform = transform;
                }
            }

            return (selected, selectedTransform);
        }

        private CameraState GetState(GameCameraComponent component, Vector2 seed)
        {
            if(!_states.TryGetValue(component, out var state))
            {
                state = new CameraState { Position = seed };
                _states[component] = state;
            }

            return state;
        }

        private (Vector2 target, Vector2 final) ComputeOutput(
            GameCameraComponent component,
            TransformComponent transform,
            CameraState state,
            float deltaTime)
        {
            var anchor = transform.WorldPosition + component.Offset;
            var followTransform = component.FollowTarget?.GetComponent<TransformComponent>();
            if(component.FollowTarget is { isActive: true } && followTransform is not null)
                anchor = followTransform.WorldPosition + component.FollowOffset + component.Offset;

            // Dead zone: an anchor within the radius leaves the camera unmoved.
            if(component.DeadZone > 0f)
            {
                var delta = anchor - state.Position;
                if(delta.LengthSquared() <= component.DeadZone * component.DeadZone)
                    anchor = state.Position;
            }

            var limitBounds = component.LimitEnabled
                ? new Rectangle(
                    component.LimitLeft,
                    component.LimitTop,
                    Math.Max(0, component.LimitRight - component.LimitLeft),
                    Math.Max(0, component.LimitBottom - component.LimitTop))
                : (Rectangle?)null;

            Vector2 final;
            if(limitBounds.HasValue && !component.LimitSmoothed)
            {
                // Ease toward the clamped anchor so the camera settles at the wall.
                var clampedAnchor = Vector2.Clamp(anchor, limitTopLeft(limitBounds.Value), limitBottomRight(limitBounds.Value));
                final = Smooth(state.Position, clampedAnchor, component.FollowSmoothing, deltaTime);
            }
            else
            {
                final = Smooth(state.Position, anchor, component.FollowSmoothing, deltaTime);
            }

            if(limitBounds.HasValue)
                final = Vector2.Clamp(final, limitTopLeft(limitBounds.Value), limitBottomRight(limitBounds.Value));

            if(component.SnapToPixels)
                final = new Vector2(MathF.Round(final.X), MathF.Round(final.Y));

            state.Position = final;
            return (anchor, final);
        }

        private static Vector2 limitTopLeft(Rectangle bounds) => new(bounds.Left, bounds.Top);

        private static Vector2 limitBottomRight(Rectangle bounds) => new(bounds.Right, bounds.Bottom);

        private static Vector2 Smooth(Vector2 current, Vector2 target, float smoothing, float deltaTime)
        {
            if (smoothing <= 0f)
                return target;

            var blend = Math.Clamp(smoothing * Math.Max(0f, deltaTime), 0f, 1f);
            return current + (target - current) * blend;
        }
    }
}
