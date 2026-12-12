using System;
using System.Collections.Generic;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Utilities;

namespace Engine.Core.ECS.Systems
{
    public class TransformSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents
        {
            get; set;
        }
        private readonly HashSet<TransformComponent> _hookedComponents = new HashSet<TransformComponent>();

        // 👇 FIX: Track specific components actively being synced to allow deep hierarchy propagation
        private readonly HashSet<TransformComponent> _activeSyncingComponents = new HashSet<TransformComponent>();

        // BF27: transforms that must be (re)resolved against their parent / pushed down to
        // their children. Filled when a transform is first hooked (its state may predate this
        // system — scene load, pre-registration edits) and on every OnTransformChanged that
        // happens outside a sync pass. The per-frame full tree walk is gone: Update only
        // resolves the dirty set, so a frame with no transform changes does zero walking.
        private readonly HashSet<TransformComponent> _dirtyTransforms = new HashSet<TransformComponent>();

        // Scratch copy of the dirty set — resolving a dirty transform synchronously fires
        // (guarded) change events, which must not mutate the set while we enumerate it.
        private readonly List<TransformComponent> _dirtyScratch = new List<TransformComponent>();

        // BF27: cached child snapshots keyed by parent object, valid while the parent's
        // GameObject.HierarchyVersion matches. Replaces the per-visit GetChildGameObjects()
        // allocation + GetComponent scans in the old recursive walk.
        private readonly Dictionary<GameObject, ChildSnapshot> _childCache = new Dictionary<GameObject, ChildSnapshot>();

        private bool _cleanupHooked = false;

        private sealed class ChildSnapshot
        {
            public ChildSnapshot(int version, List<(GameObject Child, TransformComponent Transform)> children)
            {
                Version = version;
                Children = children;
            }

            public int Version { get; }
            public List<(GameObject Child, TransformComponent Transform)> Children { get; }
        }

        public TransformSystem()
        {
            RequiredComponents = Query.Has<TransformComponent>();
            UsedInEditor = true;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
        }

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            HookNewTransforms(gameObjects);
            EnsureDestroyedEntityCleanup();

            if(_dirtyTransforms.Count == 0)
                return;

            // Snapshot first: resolving a dirty transform synchronously fires (guarded)
            // change events, which must not disturb the set we are ordering against.
            _dirtyScratch.AddRange(_dirtyTransforms);

            foreach(var transform in _dirtyScratch)
            {
                // Already resolved as part of an ancestor's sync pass this frame.
                if(!_dirtyTransforms.Contains(transform))
                    continue;

                var entity = transform.gameObject;
                if(entity == null)
                {
                    _dirtyTransforms.Remove(transform);
                    continue;
                }

                // Top-down order matters: if an ancestor is also dirty, its sync pass
                // resolves this whole chain against the freshest parent world values.
                if(HasDirtyAncestor(entity))
                    continue;

                ResolveDirtyTransform(transform, entity);
                _dirtyTransforms.Remove(transform);
            }
            _dirtyScratch.Clear();
        }

        private void HookNewTransforms(HashSet<GameObject> gameObjects)
        {
            foreach(var entity in gameObjects)
            {
                var transform = entity.GetComponent<TransformComponent>();
                if(transform == null)
                    continue;

                if(_hookedComponents.Add(transform))
                {
                    transform.OnTransformChanged += HandleTransformModified;
                    // First sight: mark dirty so the tree is synced once here instead of
                    // being walked every frame like before.
                    _dirtyTransforms.Add(transform);
                }
            }
        }

        // Destroyed/deregistered entities must not keep their cache entries, hook or dirty
        // flag alive (previously _hookedComponents only ever grew — this also releases it).
        private void EnsureDestroyedEntityCleanup()
        {
            if(_cleanupHooked)
                return;

            var entities = ContextScene?.Entities;
            if(entities == null)
                return;

            entities.OnEntityRemoved += HandleEntityRemovedForCache;
            _cleanupHooked = true;
        }

        private void HandleEntityRemovedForCache(GameObject entity)
        {
            _childCache.Remove(entity);

            var transform = entity.GetComponent<TransformComponent>();
            if(transform == null)
                return;

            if(_hookedComponents.Remove(transform))
                transform.OnTransformChanged -= HandleTransformModified;
            _dirtyTransforms.Remove(transform);
        }

        private bool HasDirtyAncestor(GameObject entity)
        {
            var visited = new HashSet<GameObject>();
            var current = entity.Parent as GameObject;
            while(current != null && visited.Add(current))
            {
                var ancestorTransform = current.GetComponent<TransformComponent>();
                if(ancestorTransform != null && _dirtyTransforms.Contains(ancestorTransform))
                    return true;

                current = current.Parent as GameObject;
            }
            return false;
        }

        /// <summary>
        /// Resolves one dirty transform with the exact semantics of the old per-frame walk:
        /// roots keep their own world position and push it down; children take
        /// parent world + their stored local offsets (offsets win over a stale world).
        /// </summary>
        private void ResolveDirtyTransform(TransformComponent transform, GameObject entity)
        {
            bool wasAdded = _activeSyncingComponents.Add(transform);
            try
            {
                if(entity.Parent == null || entity.Parent is GameScene)
                {
                    // 3. Root objects trigger the full tree sync pass down to their children
                    SyncTransformHierarchy(entity, transform);
                    return;
                }

                if(entity.Parent is GameObject parentGameObject)
                {
                    var parentTransform = parentGameObject.GetComponent<TransformComponent>();
                    if(parentTransform != null)
                    {
                        var rawLocalFields = transform.LocalPosition;
                        var targetWorldX = parentTransform.X + rawLocalFields.X;
                        var targetWorldY = parentTransform.Y + rawLocalFields.Y;

                        if(Math.Abs(transform.X - targetWorldX) >= 0.001f ||
                            Math.Abs(transform.Y - targetWorldY) >= 0.001f)
                        {
                            // Guarded by _activeSyncingComponents, so this does not re-enter.
                            transform.WorldPosition = new Microsoft.Xna.Framework.Vector2(targetWorldX, targetWorldY);
                        }
                    }
                    else
                    {
                        // No parent transform: the old walk could not resolve past this
                        // node either, so nothing to resolve — just drop the dirty flag.
                        return;
                    }
                }

                SyncTransformHierarchy(entity, transform);
            }
            finally
            {
                if(wasAdded)
                    _activeSyncingComponents.Remove(transform);
            }
        }

        private void SyncTransformHierarchy(GameObject current, TransformComponent currentTransform)
        {
            var children = current.Children;
            if(children == null || children.Count == 0)
                return;

            var childList = GetCachedChildren(current, children);

            foreach(var pair in childList)
            {
                var child = pair.Child;
                var childTransform = pair.Transform;

                // BF27: this child is about to be consistent with its parent — drop any
                // pending dirty flag so Update does not redundantly re-resolve it.
                _dirtyTransforms.Remove(childTransform);

                var rawLocalFields = childTransform.LocalPosition;
                var targetWorldX = currentTransform.X + rawLocalFields.X;
                var targetWorldY = currentTransform.Y + rawLocalFields.Y;

                // 💡 FIX: Check if it actually needs an update before touching the property!
                if(Math.Abs(childTransform.X - targetWorldX) < 0.001f &&
                    Math.Abs(childTransform.Y - targetWorldY) < 0.001f)
                {
                    // Already perfectly in sync. Recurse down just in case grandchildren are dirty,
                    // but skip modifying this child (which prevents event/log spam)
                    SyncTransformHierarchy(child, childTransform);
                    continue;
                }

                bool wasAdded = _activeSyncingComponents.Add(childTransform);
                try
                {
                    childTransform.WorldPosition = new Microsoft.Xna.Framework.Vector2(targetWorldX, targetWorldY);

                    SyncTransformHierarchy(child, childTransform);
                }
                finally
                {
                    if(wasAdded)
                        _activeSyncingComponents.Remove(childTransform);
                }
            }
        }

        /// <summary>
        /// Cached (child, transform) pairs for <paramref name="current"/>, rebuilt only when
        /// the parent's <see cref="GameObject.HierarchyVersion"/> has moved on. The snapshot
        /// list is never mutated in place, so a mid-iteration SetParent on the live
        /// <see cref="GameObject.Children"/> list cannot break the walk.
        /// </summary>
        private List<(GameObject Child, TransformComponent Transform)> GetCachedChildren(
            GameObject current, List<GameObject> children)
        {
            var version = current.HierarchyVersion;
            if(_childCache.TryGetValue(current, out var snapshot) && snapshot.Version == version)
                return snapshot.Children;

            var rebuilt = new List<(GameObject, TransformComponent)>(children.Count);
            foreach(var child in children)
            {
                if(child == null)
                    continue;

                var childTransform = child.GetComponent<TransformComponent>();
                if(childTransform == null)
                    continue;

                rebuilt.Add((child, childTransform));
            }

            _childCache[current] = new ChildSnapshot(version, rebuilt);
            return rebuilt;
        }

        private void HandleTransformModified(TransformComponent modifiedTransform)
        {
            var entity = modifiedTransform.gameObject;
            if(entity == null)
                return;

            // 💡 FIX: Check the guard first so down-sync updates don't spam the console
            if(_activeSyncingComponents.Contains(modifiedTransform))
                return;

            // BF27: remember the change in case the immediate resolution below cannot run.
            _dirtyTransforms.Add(modifiedTransform);

            if(_activeSyncingComponents.Add(modifiedTransform))
            {
                try
                {
                    // If this object is a child of another GameObject, resolve the positioning adjustments
                    if(entity.Parent is GameObject parentGameObject)
                    {
                        var parentTransform = parentGameObject.GetComponent<TransformComponent>();
                        if(parentTransform != null)
                        {
                            if(modifiedTransform.IsSettingOffset)
                            {
                                // Changed via typing explicit local offsets into the Editor inspector -> update world coordinates
                                float newWorldX = parentTransform.X + modifiedTransform.XOffset;
                                float newWorldY = parentTransform.Y + modifiedTransform.YOffset;

                                modifiedTransform.WorldPosition = new Microsoft.Xna.Framework.Vector2(newWorldX, newWorldY);
                            }
                            else
                            {
                                // Moved via Gizmo drag, scene placements, or physics -> recalculate local layout offsets
                                modifiedTransform.XOffset = modifiedTransform.X - parentTransform.X;
                                modifiedTransform.YOffset = modifiedTransform.Y - parentTransform.Y;
                            }
                        }
                    }

                    // Push the updated positions all the way down to any attached sub-children
                    SyncTransformHierarchy(entity, modifiedTransform);

                    // Fully resolved synchronously — no per-frame follow-up needed.
                    _dirtyTransforms.Remove(modifiedTransform);
                }
                finally
                {
                    _activeSyncingComponents.Remove(modifiedTransform);
                }
            }
        }
    }
}
