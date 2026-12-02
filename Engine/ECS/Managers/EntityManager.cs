using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Managers
{
    public class EntityManager
    {
        // Master Storage: Fast O(1) retrieval, insertion, and deletion by ID
        private readonly Dictionary<Guid, GameObject> _entities = new();

        public GameScene ContextScene { get; set; } = null!;

        // High-Speed Filtering Cache: Component Type -> List of entities that own it
        // This stops systems from iterating through entities that lack their required components!
        private readonly Dictionary<Type, List<GameObject>> _componentTypeBuckets = new();

        public int EntityCount => _entities.Count;

        // Engine Events that systems can listen to
        public event Action<GameObject>? OnEntityCreated;
        public event Action<GameObject>? OnEntityRemoved;
        public event Action<GameObject>? OnEntityActiveChanged;
        public event Action<GameObject, GameComponent>? OnComponentAdded;
        public event Action<GameObject, GameComponent>? OnComponentRemoved;
        public event Action<GameObject, GameComponent>? OnComponentModified;


        //this adds an entity to the component bucket, as well as notifies any listeners who care about entities being created. 
        //it also subscribces to the entities on component added and removed events. so it can effectively update the component registry
        public void AddEntity(GameObject entity)
        {
            
            if(_entities.ContainsKey(entity.Id))
                return;

            _entities[entity.Id] = entity;

            entity.OnComponentAdded += HandleComponentAddedOnEntity;
            entity.OnComponentRemoved += HandleComponentRemovedFromEntity;
            entity.ActiveEvent += HandleActiveChangedOnEntity;
            


            if(!entity.Components.ContainsKey(typeof(TransformComponent)))
            {
                entity.AddComponent<TransformComponent>();
                
            }


            // Track this entity inside the optimized system lookup buckets
            foreach(var kvp in entity.Components)
            {
                RegisterEntityToComponentBucket(kvp.Value.GetType(), entity); // 👈 Target the active component value!
            }
            OnEntityCreated?.Invoke(entity);
        }

        //adds a component to the entity. which will flag the entities component event
        public void AddComponentToEntity<T>(GameObject entity) where T : GameComponent, new()
        {
            if(_entities.ContainsKey(entity.Id))
            {
                entity.AddComponent<T>();
                if(typeof(T) == typeof(PhysicsBodyComponent))
                {
                    Log.Warning("[Component]  Make sure to add a collider to the physics body object");
                }
                else if(typeof(T) == typeof(ColliderComponent))
                {
                    Log.Warning("[Component]  Make sure to add a physics body component to the collider object");
                }
            }


            // 1. Tell GameObject to update its list (This handles instance creation)


        }

        // removes enetity from registry and unsubcribces from its events
        public void RemoveEntity(GameObject entity)
        {
            if(!_entities.ContainsKey(entity.Id))
                return;

            _entities.Remove(entity.Id);
            entity.OnComponentAdded -= HandleComponentAddedOnEntity;
            entity.OnComponentRemoved -= HandleComponentRemovedFromEntity;
            entity.ActiveEvent -= HandleActiveChangedOnEntity;

            // Scrape the entity out of all quick-lookup cache buckets
            foreach(var bucket in _componentTypeBuckets.Values)
            {
                bucket.Remove(entity);

            }
            OnEntityRemoved?.Invoke(entity);
        }


        //removes component from entity and updates the registry. 
        public void RemoveComponentFromEntity<T>(GameObject entity) where T : GameComponent
        {
            if(_entities.ContainsKey(entity.Id))
            {
                var componentInstance = entity.GetComponent<T>();
                if(componentInstance == null)
                    return;
                entity.RemoveComponent<T>();
            }




        }

        public void NotifyComponentModified(GameObject entity, GameComponent component)
        {
            if(_entities.ContainsKey(entity.Id))
            {
                OnComponentModified?.Invoke(entity, component);
            }
        }

        //whenever an entity gets a component added to it, this meethod is subscribed to it's event and handles the registry update and fire for any listeners who care
        private void HandleComponentAddedOnEntity(GameObject entity, GameComponent component)
        {

            RegisterEntityToComponentBucket(component.GetType(), entity);
            OnComponentAdded?.Invoke(entity, component);
        }

        //whenever an entity has a component removed, this is subcribed to its event and handles the registry update and fires for any listeners who care
        private void HandleComponentRemovedFromEntity(GameObject entity, GameComponent component)
        {
            if(_componentTypeBuckets.TryGetValue(component.GetType(), out var bucket))
            {
                bucket.Remove(entity);
            }
            OnComponentRemoved?.Invoke(entity, component);
        }

        private void HandleActiveChangedOnEntity(GameObject entity, bool isActive)
        {
            if(_entities.ContainsKey(entity.Id))
            {
                OnEntityActiveChanged?.Invoke(entity);
            }
        }

        // finds a  entity  by its guid id. returns null if not found
        public GameObject? Find(Guid id)
        {
            return _entities.TryGetValue(id, out var entity) ? entity : null;
        }

        //finds an entity with a specific name
        public GameObject? Find(string name)
        {
            return _entities.Values.FirstOrDefault(e => e.Name == name);
        }

        //finds an entity  with a specific tag
        public GameObject? FindByTag(string tag)
        {
            return _entities.Values.FirstOrDefault(e => e.tags.Contains(tag));
        }

        public GameObject? FindByName(string name)
        {
            return _entities.Values.FirstOrDefault(e => e.Name == name);
        }

        public bool HasEntity(Guid id)
        {
            return _entities.ContainsKey(id);
        }

        // Returns ONLY the entities that actually possess the component type a system needs
        public IReadOnlyList<GameObject> GetEntitiesWithComponent(Type componentType)
        {
            if(_componentTypeBuckets.TryGetValue(componentType, out var bucket))
            {
                return bucket;
            }
            return Array.Empty<GameObject>();
        }

        public void RegisterEntityToComponentBucket(Type componentType, GameObject entity)
        {
            if(!_componentTypeBuckets.ContainsKey(componentType))
            {
                _componentTypeBuckets[componentType] = new List<GameObject>();
            }

            if(!_componentTypeBuckets[componentType].Contains(entity))
            {
                _componentTypeBuckets[componentType].Add(entity);
            }
        }

        // Exposed cleanly for serialization systems to export the raw flat array out to disk
        public List<GameObject> GetSerializableEntities()
        {
            return _entities.Values.ToList();
        }

        public IReadOnlyList<GameObject> GetQuery(IComponentQuery query)
        {
            // A17 query planner: single Has<T> queries and And-of-Has chains
            // resolve straight from the maintained component buckets instead of
            // scanning every entity; everything else falls back to the scan.
            // Semantics are identical to the scan: active entities whose
            // components satisfy the (polymorphic) query.
            if (query is HasComponentQuery hasQuery)
            {
                return GetBucketSnapshot(hasQuery.ComponentType);
            }

            if (query is AndQuery andQuery && andQuery.Children.All(child => child is HasComponentQuery))
            {
                return GetIntersectedBucketSnapshot(
                    andQuery.Children.Cast<HasComponentQuery>().Select(child => child.ComponentType));
            }

            List<GameObject> matchingEntities = new();

            // Iterate through your master O(1) dictionary values
            foreach(var entity in _entities.Values)
            {
                if(entity.isActive && query.IsMatched(entity))
                {
                    matchingEntities.Add(entity);
                }
            }

            return matchingEntities;
        }

        /// <summary>
        /// Snapshot of the active entities in the queried bucket plus every
        /// derived component bucket (HasComponentQuery is polymorphic via
        /// <c>IsAssignableFrom</c>).
        /// </summary>
        private IReadOnlyList<GameObject> GetBucketSnapshot(Type componentType)
        {
            var seen = new HashSet<GameObject>();
            var result = new List<GameObject>();
            AppendActiveBucketMembers(componentType, seen, result);
            foreach(var pair in _componentTypeBuckets)
            {
                if(pair.Key != componentType && componentType.IsAssignableFrom(pair.Key))
                {
                    AppendActiveBucketMembers(pair.Value, seen, result);
                }
            }

            return result;
        }

        /// <summary>Active entities matching every (polymorphically expanded) bucket.</summary>
        private IReadOnlyList<GameObject> GetIntersectedBucketSnapshot(IEnumerable<Type> componentTypes)
        {
            var expansions = componentTypes
                .Select(componentType =>
                {
                    var members = GetBucketSnapshot(componentType);
                    var membership = new HashSet<GameObject>(members);
                    return (Members: members, Membership: membership);
                })
                .ToList();
            var smallest = expansions.OrderBy(expansion => expansion.Members.Count).First();

            var result = new List<GameObject>();
            foreach(var entity in smallest.Members)
            {
                if(!entity.isActive)
                    continue;

                var matchesAll = true;
                foreach(var expansion in expansions)
                {
                    if(ReferenceEquals(expansion.Members, smallest.Members))
                        continue;

                    if(!expansion.Membership.Contains(entity))
                    {
                        matchesAll = false;
                        break;
                    }
                }

                if(matchesAll)
                {
                    result.Add(entity);
                }
            }

            return result;
        }

        private void AppendActiveBucketMembers(Type componentType, HashSet<GameObject> seen, List<GameObject> result)
        {
            if(_componentTypeBuckets.TryGetValue(componentType, out var bucket))
            {
                AppendActiveBucketMembers(bucket, seen, result);
            }
        }

        private void AppendActiveBucketMembers(IEnumerable<GameObject> bucket, HashSet<GameObject> seen, List<GameObject> result)
        {
            foreach(var entity in bucket)
            {
                if(entity.isActive && seen.Add(entity))
                {
                    result.Add(entity);
                }
            }
        }
    }
}
