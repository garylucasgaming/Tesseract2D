using Engine.Core.ECS.Components;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Systems
{
    public class ScriptComponentSystem : GameSystem
    {
        public override IComponentQuery RequiredComponents
        {
            get;
            set;
        }


        public ScriptComponentSystem()
        {
            RequiredComponents = Query.Has<ScriptComponent>();
            UsedInEditor = false;
        }

        // BF28: GameObject → ScriptComponent pairs are resolved once and reused
        // across frames instead of a GetComponent call per entity per frame. A
        // pair is invalidated when its component detaches (DetachComponent
        // nulls gameObject) or its entity leaves this system's warm cache
        // (destroy cascade / editor bare delete / scene cache rebuild) —
        // a stale pair can never outlive its owner.
        private readonly Dictionary<GameObject, ScriptComponent> _scriptCache = new();
        private readonly List<GameObject> _staleBuffer = new();

        /// <summary>BF28 diagnostic accessor: is this entity's script pair cached?</summary>
        public bool HasCachedScript(GameObject gameObject) => _scriptCache.ContainsKey(gameObject);

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            PruneStalePairs(gameObjects);

            // Snapshot the warm cache: a script may spawn (PrefabRuntime /
            // GameScene.Spawn) or destroy entities during Update, which mutates
            // the system caches through Entities.OnEntityCreated/OnEntityRemoved.
            var snapshot = new List<GameObject>(gameObjects.Count);
            foreach(var gameObject in gameObjects)
                snapshot.Add(gameObject);

            foreach(var gameObject in snapshot)
            {
                if(!TryGetCachedScript(gameObject, out var comp))
                    continue;

                if(!gameObject.isActive)
                {

                    if(comp.hasStarted)
                    {
                        comp.hasStarted = false;
                    }
                }


                if(!comp.hasStarted && gameObject.isActive)
                {
                    // Frame-time delivery (plan 2.1): record this frame's delta
                    // before Start so one-shot timers set up there can read it.
                    comp.SetFrameDeltaTime(deltaTime);
                    comp.Start();
                    comp.hasStarted = true;
                }


                if(gameObject.isActive && comp.IsActive)
                {

                    // Record the delta before dispatch so DeltaTime stays
                    // current even when a subclass overrides Update(float)
                    // without chaining to the base bridge.
                    comp.SetFrameDeltaTime(deltaTime);

                    // Parameterless script methods keep working: the base
                    // Update(float) records the delta and forwards to Update().
                    // Scripts overriding Update(float) get the delta directly.
                    comp.Update(deltaTime);
                }
            }
        }

        // BF28: drops pairs whose entity left the warm cache or whose component
        // detached. Runs every frame over the cached set (a few hundred pairs
        // at most) with no GetComponent calls.
        private void PruneStalePairs(HashSet<GameObject> currentEntities)
        {
            if(_scriptCache.Count == 0)
                return;

            _staleBuffer.Clear();
            foreach(var pair in _scriptCache)
            {
                if(!currentEntities.Contains(pair.Key) || pair.Value.gameObject == null)
                    _staleBuffer.Add(pair.Key);
            }

            foreach(var stale in _staleBuffer)
                _scriptCache.Remove(stale);
        }

        // BF28: returns the cached pair or resolves and caches it. Returns
        // false when the entity has no live ScriptComponent.
        private bool TryGetCachedScript(GameObject gameObject, out ScriptComponent script)
        {
            if(_scriptCache.TryGetValue(gameObject, out var cached) && cached.gameObject != null)
            {
                script = cached;
                return true;
            }

            var resolved = gameObject.GetComponent<ScriptComponent>();
            if(resolved == null || resolved.gameObject == null)
            {
                script = null!;
                return false;
            }

            _scriptCache[gameObject] = resolved;
            script = resolved;
            return true;
        }
    }
}
