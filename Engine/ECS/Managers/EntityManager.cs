using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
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

        // High-Speed Filtering Cache: Component Type -> set of entities that own it.
        // This stops systems from iterating through entities that lack their required components!
        // BF25: HashSet buckets make registration idempotent in O(1) (duplicate spawn
        // reconciliation coalesces into a no-op) and removal O(1) — the old List buckets
        // paid a Contains scan on every register and an O(n) Remove on every destroy.
        private readonly Dictionary<Type, HashSet<GameObject>> _componentTypeBuckets = new();

        // BF25 reverse index: entity -> the component buckets it currently sits in.
        // RemoveEntity only touches O(components-per-entity) buckets instead of scraping
        // every bucket in the registry, so destroy cost no longer scales with bucket count.
        private readonly Dictionary<GameObject, HashSet<Type>> _entityBucketMemberships = new();

        // BF31: cached predicate-match sets for composite queries — anything with an
        // Or/Not branch the A17 fast path cannot serve from the component buckets.
        // A cached set holds every REGISTERED entity whose components satisfy the
        // query predicate regardless of active state; GetQuery filters isActive at
        // read time, exactly like the bucket snapshots. Reconciliation is
        // event-driven: component add/remove, entity add and entity destroy each
        // re-evaluate only the touched entity against every cached query, so
        // repeated evaluation never rescans the whole registry. Instance-owned
        // (no statics); the cache dies with the EntityManager/scene.
        private readonly Dictionary<IComponentQuery, QueryCacheEntry> _compositeQueryCache = new();

        // LRU cap: ad-hoc one-off query instances (editor tooling, tests) must not
        // grow the cache without bound; the least recently used entry is evicted
        // past the cap. SystemsManager-style callers hold one stable query instance
        // per system, so steady-state scenes sit well under the cap.
        private const int CompositeQueryCacheCapacity = 64;
        private long _compositeQueryCacheTick;

        private sealed class QueryCacheEntry
        {
            public readonly HashSet<GameObject> Matches = new();

            // Active-filtered view of Matches, handed out by GetQuery on cache
            // hits WITHOUT copying (BF31 residue): the list is shared cache
            // state, so callers must not mutate it. Rebuilt lazily whenever a
            // reconcile/prune or an active-state toggle invalidates it.
            public List<GameObject>? ActiveSnapshot;
            public bool SnapshotValid;
            public long LastUsed;
        }

        // BF31 residue: cached active-filtered bucket snapshots per component
        // type — GetBucketSnapshot used to allocate a fresh list + HashSet on
        // every call. Invalidated wholesale (cheap dictionary Clear) whenever
        // bucket membership changes or an entity's active state toggles, at the
        // same BF25 churn points that maintain the buckets themselves.
        private readonly Dictionary<Type, List<GameObject>> _bucketSnapshotCache = new();

        // BF31 diagnostic (tests): number of full-registry scans the composite
        // fallback path has performed. A cache hit never increments this.
        internal int CompositeQueryScanCount { get; private set; }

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

            // BF31: a freshly registered entity must join every cached composite
            // query set it satisfies (it was invisible to reconciliation while
            // unregistered).
            ReconcileCompositeQueryCaches(entity);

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

            // Bare-delete teardown: this path bypasses GameObject.Destroy(), so
            // the components' OnDestroy hooks (ColliderComponent's fixture
            // unhook included) would never run. Fire them here, once, for this
            // entity's own components — children are not touched, mirroring the
            // cascade's per-entity scope. Destroy-driven removals arrive with
            // _isDestroyed already set and bail in the guard.
            entity.TeardownOwnComponents();

            // BF15: sweep every GameEvent triple in the scene that still targets
            // this object before it leaves the registry. This is the single
            // choke point for GameObject removal — the Destroy cascade, the
            // editor's bare hierarchy delete, and list-item despawn all land
            // here — so a stale triple cannot outlive its target. The sweep
            // never calls back into the registry, so the destroy re-entrancy
            // guard and the child cascade are unaffected.
            GameEvent.SweepReferencesTo(entity, null, _entities.Values);

            _entities.Remove(entity.Id);
            entity.OnComponentAdded -= HandleComponentAddedOnEntity;
            entity.OnComponentRemoved -= HandleComponentRemovedFromEntity;
            entity.ActiveEvent -= HandleActiveChangedOnEntity;

            // BF25: scrape the entity out of only the quick-lookup buckets it actually
            // sits in, via the reverse index — O(components) instead of O(all buckets).
            bool scrapedFromBucket = false;
            if(_entityBucketMemberships.Remove(entity, out var memberships))
            {
                foreach(var componentType in memberships)
                {
                    if(_componentTypeBuckets.TryGetValue(componentType, out var bucket) && bucket.Remove(entity))
                    {
                        scrapedFromBucket = true;

                        // Drop empty buckets so polymorphic query expansion does not
                        // iterate dead keys as the scene churns.
                        if(bucket.Count == 0)
                            _componentTypeBuckets.Remove(componentType);
                    }
                }
            }

            if(scrapedFromBucket)
                InvalidateBucketSnapshots();

            // BF31: a destroyed/removed entity must leave every cached composite
            // query set unconditionally — reconciliation would re-admit it because
            // its components still satisfy the predicate, and the cache would leak
            // a stale reference.
            PruneCompositeQueryCaches(entity);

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

            // BF31: keep cached composite query sets in step before listeners observe
            // the mutation, mirroring the bucket-update-then-fire ordering above.
            ReconcileCompositeQueryCaches(entity);

            OnComponentAdded?.Invoke(entity, component);
        }

        //whenever an entity has a component removed, this is subcribed to its event and handles the registry update and fires for any listeners who care
        private void HandleComponentRemovedFromEntity(GameObject entity, GameComponent component)
        {
            var componentType = component.GetType();
            bool removedFromBucket = false;
            if(_componentTypeBuckets.TryGetValue(componentType, out var bucket))
            {
                removedFromBucket = bucket.Remove(entity);
                if(removedFromBucket && bucket.Count == 0)
                    _componentTypeBuckets.Remove(componentType);
            }
            bool removedFromMemberships = false;
            if(_entityBucketMemberships.TryGetValue(entity, out var memberships))
            {
                removedFromMemberships = memberships.Remove(componentType);
            }

            if(removedFromBucket || removedFromMemberships)
                InvalidateBucketSnapshots();

            // BF31: re-evaluate the touched entity against every cached composite
            // query (O(1) per cache) so a set never keeps an entity whose component
            // left. No registry rescan.
            ReconcileCompositeQueryCaches(entity);

            OnComponentRemoved?.Invoke(entity, component);
        }

        private void HandleActiveChangedOnEntity(GameObject entity, bool isActive)
        {
            if(_entities.ContainsKey(entity.Id))
            {
                // Shared-snapshot invalidation (BF31 residue): both cached query
                // views filter on isActive at read time, so a toggle must drop
                // them or the next read would hand out a stale snapshot.
                InvalidateBucketSnapshots();
                MarkCompositeSnapshotsDirty();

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
        // (BF25: the live bucket set, O(1) to fetch — no copy, no list scan).
        public IReadOnlyCollection<GameObject> GetEntitiesWithComponent(Type componentType)
        {
            if(_componentTypeBuckets.TryGetValue(componentType, out var bucket))
            {
                return bucket;
            }
            return Array.Empty<GameObject>();
        }

        public void RegisterEntityToComponentBucket(Type componentType, GameObject entity)
        {
            // BF25: HashSet.Add coalesces duplicate spawns/re-registrations in O(1);
            // the old List.Contains + Add pair was an O(n) scan per register.
            if(!_componentTypeBuckets.TryGetValue(componentType, out var bucket))
            {
                bucket = new HashSet<GameObject>();
                _componentTypeBuckets[componentType] = bucket;
            }

            if(bucket.Add(entity))
            {
                if(!_entityBucketMemberships.TryGetValue(entity, out var memberships))
                {
                    memberships = new HashSet<Type>();
                    _entityBucketMemberships[entity] = memberships;
                }
                memberships.Add(componentType);

                // Bucket membership changed: cached snapshots are stale.
                InvalidateBucketSnapshots();
            }
        }

        // Exposed cleanly for serialization systems to export the raw flat array out to disk
        public List<GameObject> GetSerializableEntities()
        {
            return _entities.Values.ToList();
        }

        // Aliasing rule (BF31 residue): the returned list is SHARED CACHE STATE —
        // callers must not mutate it. Both the bucket fast path and the composite
        // cache hand out their cached snapshot without copying; every surveyed
        // caller (SystemsManager warm-cache fill, AudioSystem listener resolve,
        // tests) only enumerates. The list is invalidated and rebuilt internally
        // on membership/active changes, so a stale reference observed later may
        // have been replaced — read it at call time.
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

            // BF31: composite queries (Or/Not branches the bucket fast path cannot
            // serve) resolve from the cached predicate-match set when one exists,
            // filtered to active entities at read time. Only a cache miss pays the
            // full-registry scan that builds the set. Cache hits return the shared
            // snapshot list directly — no per-call copy.
            if (_compositeQueryCache.TryGetValue(query, out var cached) )
            {
                cached.LastUsed = ++_compositeQueryCacheTick;

                if(!cached.SnapshotValid)
                {
                    cached.ActiveSnapshot = FilterActiveMatches(cached.Matches);
                    cached.SnapshotValid = true;
                }

                return cached.ActiveSnapshot!;
            }

            List<GameObject> matchingEntities = new();

            // Build the active-agnostic predicate-match set, then hand back the
            // active-filtered snapshot (same semantics as the pre-BF31 scan: an
            // inactive entity's components still satisfy the predicate, it is only
            // withheld from the result until it activates).
            foreach(var entity in _entities.Values)
            {
                if(query.IsMatched(entity))
                {
                    matchingEntities.Add(entity);
                }
            }

            var scanResult = new List<GameObject>();
            foreach(var entity in matchingEntities)
            {
                if(entity.isActive)
                    scanResult.Add(entity);
            }

            StoreCompositeQueryCacheEntry(query, matchingEntities, scanResult);

            return scanResult;
        }

        /// <summary>
        /// Snapshot of the active entities in the queried bucket plus every
        /// derived component bucket (HasComponentQuery is polymorphic via
        /// <c>IsAssignableFrom</c>). Cached per component type (BF31 residue):
        /// the returned list is shared cache state — callers must not mutate
        /// it. Invalidated wholesale on bucket membership or active-state
        /// changes (see the InvalidateBucketSnapshots call sites).
        /// </summary>
        private IReadOnlyList<GameObject> GetBucketSnapshot(Type componentType)
        {
            if(_bucketSnapshotCache.TryGetValue(componentType, out var cached))
                return cached;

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

            _bucketSnapshotCache[componentType] = result;
            return result;
        }

        // Bucket snapshots (and composite snapshots via
        // MarkCompositeSnapshotsDirty) filter on isActive at read time, so both
        // membership churn and active toggles drop them. Clear is O(cache size)
        // and only runs when the cache is non-empty.
        private void InvalidateBucketSnapshots()
        {
            if(_bucketSnapshotCache.Count > 0)
                _bucketSnapshotCache.Clear();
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

        // --- BF31 composite-query cache ---

        private void StoreCompositeQueryCacheEntry(IComponentQuery query, List<GameObject> matches, List<GameObject> activeSnapshot)
        {
            CompositeQueryScanCount++;

            var entry = new QueryCacheEntry
            {
                LastUsed = ++_compositeQueryCacheTick,
                ActiveSnapshot = activeSnapshot,
                SnapshotValid = true,
            };
            foreach(var entity in matches)
                entry.Matches.Add(entity);

            _compositeQueryCache[query] = entry;

            if(_compositeQueryCache.Count > CompositeQueryCacheCapacity)
                EvictLeastRecentlyUsedCompositeQueryEntry();
        }

        private void EvictLeastRecentlyUsedCompositeQueryEntry()
        {
            IComponentQuery? lruKey = null;
            long lruTick = long.MaxValue;

            foreach(var kvp in _compositeQueryCache)
            {
                if(kvp.Value.LastUsed < lruTick)
                {
                    lruTick = kvp.Value.LastUsed;
                    lruKey = kvp.Key;
                }
            }

            if(lruKey != null)
                _compositeQueryCache.Remove(lruKey);
        }

        /// <summary>
        /// Re-evaluates one touched entity against every cached composite query.
        /// O(cached queries) per mutation — the touched entity only, never a
        /// registry scan. HashSet Add/Remove are idempotent, so double-fires and
        /// duplicate-spawn reconciliation coalesce.
        /// </summary>
        private void ReconcileCompositeQueryCaches(GameObject entity)
        {
            if(_compositeQueryCache.Count == 0)
                return;

            // Only registered entities participate; a fire during teardown is a no-op.
            if(!_entities.ContainsKey(entity.Id))
                return;

            foreach(var kvp in _compositeQueryCache)
            {
                // Only an actual set change invalidates the shared snapshot; a
                // no-op Add/Remove leaves the cached list as-is.
                var changed = kvp.Key.IsMatched(entity)
                    ? kvp.Value.Matches.Add(entity)
                    : kvp.Value.Matches.Remove(entity);
                if(changed)
                    kvp.Value.SnapshotValid = false;
            }
        }

        /// <summary>
        /// Destroys are not reconciliations: a removed entity must leave every
        /// cached set even if its components would still satisfy the predicate,
        /// otherwise the cache holds stale (leaked) entity references.
        /// </summary>
        private void PruneCompositeQueryCaches(GameObject entity)
        {
            if(_compositeQueryCache.Count == 0)
                return;

            foreach(var entry in _compositeQueryCache.Values)
            {
                if(entry.Matches.Remove(entity))
                    entry.SnapshotValid = false;
            }
        }

        // An active toggle changes what the active-filtered snapshots should
        // contain without touching Matches, so every cached snapshot goes stale.
        private void MarkCompositeSnapshotsDirty()
        {
            foreach(var entry in _compositeQueryCache.Values)
                entry.SnapshotValid = false;
        }

        private static List<GameObject> FilterActiveMatches(HashSet<GameObject> matches)
        {
            var snapshot = new List<GameObject>();
            foreach(var entity in matches)
            {
                if(entity.isActive)
                    snapshot.Add(entity);
            }
            return snapshot;
        }
    }
}
