using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization; // Essential for protecting our hierarchy from JSON loops!
using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Utilities;


namespace Engine.Core.ECS
{
    public class GameObject
    {

        [ReadOnly]
        public bool IsRuntimeCreated { get; set; } = false;

        private bool _isActive = true;

        [Header("Entity")]
        public string Name { get; set; } = "Game Object";

        [ToggleButton]
        public bool isActive { 
            get => _isActive;
            set 
            {
            _isActive = value;
                if(_isActive)
                {
                    OnEnable();
                }
                else
                {
                    OnDisable();
                }
                    ActiveEvent?.Invoke(this, isActive);
            }
        }

        

        public List<String> tags { get; set; } = new List<String>();
       
        [HideInInspector]
        public Dictionary<Type, GameComponent> Components { get; set; } = new Dictionary<Type, GameComponent>();
        //public List<GameComponent> Components { get; set; } = new List<GameComponent>();

        [HideInInspector]
        public GameScene ContextScene { get; set; } = null!;

        // Marks an object as torn down so Destroy() cannot run twice on the same tree (re-entrant OnDestroy callbacks, double destroy).
        [HideInInspector]
        public bool _isDestroyed = false;

        public event Action<GameObject, GameComponent>? OnComponentAdded;
        public event Action<GameObject, GameComponent>? OnComponentRemoved;
        public event Action<GameObject, bool>? ActiveEvent;
        public event Action<GameObject, GameObject>? ParentChangedEvent;


        // --- NEW: Hierarchy Tracking Properties ---

        // CRITICAL: Prevent circular reference crashes when saving scenes 

        [HideInInspector]
        public Guid Id { get; set; } = Guid.NewGuid();

        [HideInInspector]
        public GameObject? Parent
        {
            get; private set;
        }

        [HideInInspector]
        public Guid ParentId { get; set; } = Guid.Empty;


        [HideInInspector]
        public List<GameObject> Children { get; set; } = new List<GameObject>();

        // O(1) membership mirror of Children for the AddChild/SetParent/
        // RemoveChild relationship checks (the list scans were O(n) per
        // call). The List stays the iterated/serialized source of truth; the
        // set is maintained only by SetParent — the single mutation site for
        // both structures.
        [HideInInspector]
        private readonly HashSet<GameObject> _childSet = new();

        // BF27: bumped whenever this object's Children list structurally changes
        // (SetParent attach/detach) or a component is added/removed (a child gaining a
        // TransformComponent changes what the parent's cached child snapshot contains).
        // TransformSystem keys its cached child lists off this counter instead of
        // re-walking the hierarchy every frame. Per-instance state — no statics.
        [HideInInspector]
        public int HierarchyVersion { get; private set; }

        internal void BumpHierarchyVersion() => HierarchyVersion++;


        // --- NEW: Frontloaded Core Components ---



        // --- NEW: Hierarchy Management Methods ---

        private bool IsDescendantOf(GameObject candidateAncestor)
        {
            var visited = new HashSet<GameObject>();
            var current = Parent;

            while(current != null && visited.Add(current))
            {
                if(current == candidateAncestor)
                    return true;

                current = current.Parent;
            }

            return false;
        }

        /// <summary>
        /// Attaches a child GameObject to this object, automatically handling transform inheritance.
        /// </summary>
        /// 

        public void AddChild(GameObject child)
        {
            if(child is null || child == this || IsDescendantOf(child))
                return;

            // A bare child must be registered before SetParent so it joins scene queries and serialization.
            if(ContextScene != null && child.ContextScene == null)
                ContextScene.AddGameObject(child);

            // SetParent detaches the old parent, writes ParentId, and fires ParentChangedEvent.
            child.SetParent(this);
        }

        /// <summary>
        /// Removes a child relationship and returns the object back to the root scene level.
        /// </summary>
        public void RemoveChild(GameObject child)
        {
            if(child is null || !_childSet.Contains(child))
                return;

            // SetParent(null) detaches the old parent, writes ParentId, and fires ParentChangedEvent.
            child.SetParent(null);
        }

        public List<GameObject> GetChildGameObjects()
        {
            var tempList = new List<GameObject>();
            foreach(var child in Children)
            {
                if(child is GameObject gameObject)
                {
                    tempList.Add(gameObject);

                }
            }
            return tempList;
        }

        public GameObject? GetChildGameObject(string name)
        {
            foreach(var child in Children)
            {
                if(child is GameObject gameObject)
                {
                    if(gameObject.Name == name)
                    {
                        return gameObject;
                    }
                }
            }
            return null;
        }

        public List<GameObject> GetAllChildren()
        {
            var allChildren = new List<GameObject>();
            foreach(var child in Children)
            {
                if(child is GameObject go)
                {
                    allChildren.Add(go);
                    // Recursively pull all descendants down the tree
                    allChildren.AddRange(go.GetAllChildren());
                }
            }
            return allChildren;
        }

        public void SetParent(GameObject? newParent)
        {
            // Prevent redundant updates if the parent isn't actually changing
            if(Parent == newParent)
                return;

            // 1. Clean up old parent relationship if it exists
            if(Parent != null)
            {
                // BF27: bump the old parent so its cached child snapshot (TransformSystem) rebuilds.
                if(Parent.Children.Remove(this))
                {
                    Parent._childSet.Remove(this);
                    Parent.BumpHierarchyVersion();
                }
            }

            // 2. Assign the new parent reference and ID (handles null/root-level reset)
            Parent = newParent;
            ParentId = newParent?.Id ?? Guid.Empty;

            if(newParent != null)
            {
                if(!newParent._childSet.Contains(this))
                {
                    newParent.Children.Add(this);
                    newParent._childSet.Add(this);
                    // BF27: bump the new parent for the same reason.
                    newParent.BumpHierarchyVersion();
                }

                var myTransform = this.GetComponent<TransformComponent>();
                var parentTransform = newParent.GetComponent<TransformComponent>();

                if(myTransform != null && parentTransform != null)
                {
                    // Synchronize the offsets using coordinates loaded from JSON/runtime
                    myTransform.XOffset = myTransform.X - parentTransform.X;
                    myTransform.YOffset = myTransform.Y - parentTransform.Y;
                }
            }

            // 3. 💡 FIRE THE EVENT HERE so any listeners (like your WinForms UI tree) know to refresh
            ParentChangedEvent?.Invoke(this, newParent);
        }



        /// <summary>
        /// Instantiates and attaches a component of type T to this GameObject.
        /// </summary>
        public T AddComponent<T>() where T : GameComponent, new()
        {
            if(HasComponent<T>())
            {
                Log.Warning($"[ECS Warning] Component of type '{typeof(T).Name}' is already attached to '{Name}'.");
                return GetComponent<T>()!;
            }

            T newComponent = new T { gameObject = this };

            Components[typeof(T)] = newComponent;
            newComponent.isEnabled = true;
            OnComponentAdded?.Invoke(this, newComponent);

            // Load-gating: the next load pass (e.g. SpriteRenderSystem) must
            // see the new component (a freshly added sprite/shader needs its
            // assets loaded).
            ContextScene?.Systems?.MarkContentLoadDirty();

            // BF27: a child gaining a component (notably a TransformComponent) changes
            // what its parent's cached child snapshot must contain.
            Parent?.BumpHierarchyVersion();

            return newComponent;
        }

        public void AddComponent(GameComponent component)
        {
            if(component == null)
                return;

            Type componentType = component.GetType();

            // Use your non-generic component list to check for duplicates safely at runtime
            if(Components.ContainsKey(componentType))
            {
                Log.Warning($"[ECS Warning] Component of type '{componentType.Name}' is already attached to '{Name}'.");
                return;
            }

            component.gameObject = this;
            Components[componentType] = component;
            component.isEnabled = true;

            // This instantly updates the EntityManager's buckets in real-time!
            OnComponentAdded?.Invoke(this, component);

            // Load-gating: see the generic overload — the pass must see the
            // new component.
            ContextScene?.Systems?.MarkContentLoadDirty();

            // BF27: see the generic overload — parent's cached child snapshot may change.
            Parent?.BumpHierarchyVersion();
        }

        public T? GetComponent<T>() where T : GameComponent
        {
            Type targetType = typeof(T);
            // return Components.OfType<T>().FirstOrDefault();
            if(Components.TryGetValue(targetType, out var exactComponent))
            {
                return exactComponent as T;
            }

            foreach(var component in Components.Values)
            {
                if(component is T polymorphicComponent)
                {
                    return polymorphicComponent;
                }
            }
            return null;
        }

        public bool HasComponent<T>() where T : GameComponent
        {
            if(Components.ContainsKey(typeof(T)))
            {
                return Components.ContainsKey(typeof(T));
            }
            else
                return false;
           
        }

        public bool HasComponents(params Type[] componentTypes)
        {
            // If no components are requested, technically it has all of them
            if(componentTypes == null || componentTypes.Length == 0)
                return true;

            // Verify that every single requested type exists exactly as a key in our dictionary
            foreach(var requiredType in componentTypes)
            {
                // O(1) direct hash check instead of looping and checking IsAssignableFrom!
                if(!Components.ContainsKey(requiredType))
                {
                    return false; // If even one exact type is missing, it fails immediately
                }
            }

            return true;
        }

        /// <summary>
        /// Removes the first component matching type T from this object.
        /// </summary>
        public void RemoveComponent<T>() where T : GameComponent
        {
            if(typeof(T) == typeof(TransformComponent))
                throw new InvalidOperationException("TransformComponent is critical to the engine and cannot be removed.");

            var componentToRemove = GetComponent<T>();
            if(componentToRemove == null)
                return;

            var storedKey = Components
                .FirstOrDefault(kvp => ReferenceEquals(kvp.Value, componentToRemove))
                .Key;
            if(storedKey == null)
                return;

            DetachComponent(componentToRemove, storedKey);
        }

        public void RemoveComponent(GameComponent component)
        {
            if(component.GetType() == typeof(TransformComponent))
                throw new InvalidOperationException("TransformComponent is critical to the engine and cannot be removed.");

            if(Components.ContainsKey(component.GetType()))
            {
                DetachComponent(component, component.GetType());
            }
        }

        // Shared detach path so the generic and non-generic RemoveComponent disable and unhook identically.
        private void DetachComponent(GameComponent component, Type storedKey)
        {
            component.gameObject = null;
            component.isEnabled = false;
            Components.Remove(storedKey);
            OnComponentRemoved?.Invoke(this, component);

            // Load-gating: a removed sprite/shader leaves the pass's input
            // set; the bump keeps the gated version honest even though the
            // prune path handles the unhook itself.
            ContextScene?.Systems?.MarkContentLoadDirty();

            // BF27: parent's cached child snapshot may reference the detached component.
            Parent?.BumpHierarchyVersion();

            // BF15: triples elsewhere in the scene invoking this component type
            // on this object just lost their target — clear them. Whole-object
            // destruction is swept wholesale by EntityManager.RemoveEntity, so
            // this only needs the component-shaped half of the sweep.
            if(ContextScene != null)
                GameEvent.SweepReferencesTo(this, component.GetType(), ContextScene.Entities.GetSerializableEntities());
        }



        public void OnDisable()
        {
            foreach(var kvp in Components)
            {
                if(kvp.Value is ScriptComponent script)
                {
                    // Only trigger if it was initialized and running
                   
                    script.OnDisable();
                    script.hasStarted = false;
                }
            }
        }

        public void OnEnable()
        {
            foreach(var kvp in Components)
            {
                if(kvp.Value is ScriptComponent script)
                {
                    
                    script.OnEnable();
                    
                }
            }
        }

        

        public void Destroy()
        {
            // Guard against double-destroy and re-entrant OnDestroy callbacks tearing down the same tree twice.
            if(ContextScene == null || _isDestroyed)
                return;

            _isDestroyed = true;

            // 1. Notify systems manager immediately to wipe it out of all warm hashes
            ContextScene.Systems?.OnEntityDestroyed(this);

            // 2. Propagate destruction downward to all tracking scripts
            foreach(var kvp in Components)
            {
                if(kvp.Value is ScriptComponent script)
                {
                    // Reset lifecycle flags just in case
                    
                    script.hasStarted = false;
                }
            }

            // 3. Fire OnDestroy on this object's components while hierarchy links are still valid
            foreach(var component in Components.Values)
            {
                component.OnDestroy();
            }

            // 4. Recursively destroy all children so the whole subtree leaves the hierarchy and scene registry
            var currentChildren = new List<GameObject>(Children);
            foreach(var child in currentChildren)
            {
                child.Destroy();
            }

            // 5. Unlink relationships dynamically from the hierarchy tree
            Parent?.RemoveChild(this);

            // 6. Finally, pull the plug out of the underlying registry bucket array
            ContextScene.Entities.RemoveEntity(this);
        }

        /// <summary>
        /// Bare-delete teardown (used by <see cref="EntityManager.RemoveEntity"/>
        /// for editor hierarchy deletes and list-item despawns that bypass
        /// <see cref="Destroy"/>): fire <c>OnDestroy</c> on this object's own
        /// components — unhooking fixture delegates and other external
        /// subscriptions — without recursing into children or touching the
        /// hierarchy/registry. Uses the same guard as the Destroy cascade, so
        /// a Destroy-driven <c>RemoveEntity</c> (which already ran step 3 of
        /// the cascade) bails instead of firing <c>OnDestroy</c> twice.
        /// </summary>
        public void TeardownOwnComponents()
        {
            if(_isDestroyed)
                return;

            _isDestroyed = true;

            foreach(var component in Components.Values)
            {
                component.OnDestroy();
            }
        }



    }
}
