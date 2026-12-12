using Engine.Core.ECS;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using static System.Runtime.InteropServices.JavaScript.JSType;

namespace Engine.Core.Runtime
{


    public class GameEvent
    {
        public GameObject? TargetGameObject
        {
            get; set;
        }
        public string TargetComponentTypeName { get; set; } = string.Empty;
        public string MethodName { get; set; } = string.Empty;

        
        private Action? _cachedDelegate;

        public void Invoke()
        {
            if(TargetGameObject == null)
                return;

            if(_cachedDelegate != null)
            {
                try
                {
                    _cachedDelegate();
                }
                catch(Exception ex)
                {
                    // BF18: a throwing target method must not break the update
                    // loop; log full detail (target, component, method, exception)
                    // and drop the cached delegate so the next dispatch rebinds.
                    Utilities.Log.Error($"[GameEvent] Target '{TargetGameObject.Name}' component '{TargetComponentTypeName}' method '{MethodName}' threw during dispatch: {ex}");
                    ClearCache();
                }
                return;
            }

            if(string.IsNullOrEmpty(TargetComponentTypeName) || string.IsNullOrEmpty(MethodName))
                return;

            try
            {
                var targetComponent = TargetGameObject.Components.Values
                    .FirstOrDefault(c => c.GetType().FullName == TargetComponentTypeName || c.GetType().Name == TargetComponentTypeName);

                if(targetComponent == null)
                {
                    // BF18: dangling target (removed component, or a legacy short
                    // name that no longer matches) is logged with full detail and
                    // dispatch continues; Invoke stays safe to call again.
                    Utilities.Log.Warning($"[GameEvent] Target '{TargetGameObject.Name}' has no component matching '{TargetComponentTypeName}'; event '{MethodName}' skipped.");
                    return;
                }

                // BF17: no DeclaredOnly here — public inherited methods are
                // discoverable at runtime, so the editor dropdown must list them
                // too (it is kept as a superset of this search).
                MethodInfo? methodInfo = targetComponent.GetType().GetMethod(
                    MethodName,
                    BindingFlags.Public | BindingFlags.Instance,
                    null,
                    Type.EmptyTypes,
                    null
                );

                if(methodInfo == null || methodInfo.ReturnType != typeof(void))
                {
                    Utilities.Log.Warning($"[GameEvent] Target '{TargetGameObject.Name}' component '{TargetComponentTypeName}' has no public parameterless void method '{MethodName}'; event skipped.");
                    return;
                }

                _cachedDelegate = (Action) Delegate.CreateDelegate(typeof(Action), targetComponent, methodInfo);
                _cachedDelegate();
            }
            catch(Exception ex)
            {
                // BF18: reflection/binding failures (bad arguments, ambiguous
                // matches, access issues) log with full detail and never escape.
                Utilities.Log.Error($"[GameEvent] Failed to bind target '{TargetGameObject.Name}' component '{TargetComponentTypeName}' method '{MethodName}': {ex}");
            }
        }

        public void ClearCache()
        {
            _cachedDelegate = null;
        }

        // ====================================================
        // BF15: removal sweep
        // ====================================================

        // Cached per component type: getters for members whose value is a
        // GameEvent, so the removal sweep can find live triples without
        // re-running reflection.
        private static readonly Dictionary<Type, List<Func<object, object?>>> _sweepMembersByType = new();
        private static readonly object _sweepMembersLock = new();

        /// <summary>
        /// Clears every GameEvent triple in the scene whose target is the removed
        /// owner: TargetGameObject is nulled and the cached delegate is dropped,
        /// which is exactly how a load with no resolvable target is represented.
        /// <paramref name="removedComponentType"/> limits the sweep to triples
        /// invoking that component type (component removal); null sweeps every
        /// triple targeting the owner (GameObject removal, including the destroy
        /// cascade — each destroyed object sweeps itself). The name match uses
        /// the same rule Invoke does: stored type name equals the component's
        /// FullName or short Name, case-sensitive.
        /// </summary>
        public static void SweepReferencesTo(GameObject removedOwner, Type? removedComponentType, IEnumerable<GameObject>? sceneObjects)
        {
            if(removedOwner == null || sceneObjects == null)
                return;

            foreach(var holder in sceneObjects)
            {
                if(holder == null)
                    continue;

                foreach(var component in holder.Components.Values)
                {
                    if(component == null)
                        continue;

                    foreach(var getGameEvent in GetSweepMembers(component.GetType()))
                    {
                        if(getGameEvent(component) is not GameEvent gameEvent)
                            continue;

                        if(!ReferenceEquals(gameEvent.TargetGameObject, removedOwner))
                            continue;

                        if(removedComponentType != null &&
                           gameEvent.TargetComponentTypeName != removedComponentType.FullName &&
                           gameEvent.TargetComponentTypeName != removedComponentType.Name)
                            continue;

                        gameEvent.TargetGameObject = null;
                        gameEvent.ClearCache();
                    }
                }
            }
        }

        private static List<Func<object, object?>> GetSweepMembers(Type componentType)
        {
            lock(_sweepMembersLock)
            {
                if(_sweepMembersByType.TryGetValue(componentType, out var cached))
                    return cached;

                var members = new List<Func<object, object?>>();
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
                foreach(var property in componentType.GetProperties(flags))
                {
                    if(typeof(GameEvent).IsAssignableFrom(property.PropertyType) && property.CanRead)
                        members.Add(componentInstance => property.GetValue(componentInstance));
                }
                foreach(var field in componentType.GetFields(flags))
                {
                    if(typeof(GameEvent).IsAssignableFrom(field.FieldType))
                        members.Add(field.GetValue);
                }

                _sweepMembersByType[componentType] = members;
                return members;
            }
        }
    }
}
