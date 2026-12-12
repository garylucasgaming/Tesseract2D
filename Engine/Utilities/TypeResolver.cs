using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Engine.Core.Utilities
{
    public static class TypeResolver
    {
        private static readonly Dictionary<string, Type> _typeCache = new();
        private static readonly object _cacheLock = new();
        private static Assembly? _preferredAssembly;

        public static Type? FindType(string typeName, Type? requiredBaseType = null)
        {
            if(string.IsNullOrEmpty(typeName))
                return null;

            // Include base type in cache key to prevent collisions if same name exists under different bases
            string cacheKey = requiredBaseType != null ? $"{typeName}_{requiredBaseType.FullName}" : typeName;

            lock(_cacheLock)
            {
                if(_typeCache.TryGetValue(cacheKey, out var cachedType))
                    return cachedType;

                string lookupName = typeName;
                string? requestedAssemblyName = null;
                int assemblySeparator = typeName.IndexOf(',');
                if(assemblySeparator > 0)
                {
                    lookupName = typeName.Substring(0, assemblySeparator).Trim();
                    requestedAssemblyName = typeName.Substring(assemblySeparator + 1).Trim();
                }

                // SaveScene writes AssemblyQualifiedName for managers and systems.
                // Prefer the current gameplay assembly so collectible-ALC types are
                // found even when an older default-context copy has the same identity.
                if(requestedAssemblyName != null && IsPreferredAssemblyMatch(requestedAssemblyName))
                {
                    Type? preferredType = _preferredAssembly!.GetType(lookupName, false, true);
                    if(IsCompatible(preferredType, requiredBaseType))
                    {
                        _typeCache[cacheKey] = preferredType!;
                        return preferredType;
                    }
                }

                Type? type = Type.GetType(typeName, false);
                if(requestedAssemblyName == null)
                {
                    if(IsCompatible(type, requiredBaseType))
                    {
                        _typeCache[cacheKey] = type!;
                        return type;
                    }
                }
                else if(type != null &&
                        IsCompatible(type, requiredBaseType) &&
                        AssemblyIdentityMatches(type.Assembly, requestedAssemblyName))
                {
                    // Type.GetType can still return a type for an AQN whose
                    // identity is wrong (notably System.Private.CoreLib), so
                    // validate the resolved assembly before accepting it.
                    _typeCache[cacheKey] = type;
                    return type;
                }

                var exactMatches = new List<Type>();
                var shortNameMatches = new List<Type>();

                // On-miss scan scope: when a gameplay assembly has been
                // injected (SetPreferredAssembly), only that assembly is
                // scanned — an AppDomain-wide scan can re-introduce stale
                // default-context copies of a hot-reloaded assembly, which is
                // exactly the identity collision the preferred assembly exists
                // to break. Callers with no injected provider (desktop host
                // without a configured gameplay assembly, engine-internal
                // serialization before any host injection) keep the legacy
                // AppDomain fallback — a deferred decision, not a behavior
                // change for them.
                foreach(var assembly in CandidateAssembliesForMissScan())
                {
                    if(requestedAssemblyName != null)
                    {
                        // The preferred gameplay assembly was already tried by simple
                        // name above so a hot-reloaded copy can win even if its version
                        // changed. Every other assembly must match the full requested
                        // identity (name, version, culture, and public-key-token
                        // presence/value); an AQN must not resolve into an unrelated
                        // assembly that happens to contain the same type name.
                        if(!AssemblyIdentityMatches(assembly, requestedAssemblyName))
                            continue;

                        type = assembly.GetType(lookupName, false, true);
                        if(IsCompatible(type, requiredBaseType))
                            exactMatches.Add(type!);
                        continue;
                    }

                    // Try matching by full name or exact name with base check.
                    type = assembly.GetType(typeName, false, true);
                    if(IsCompatible(type, requiredBaseType))
                        exactMatches.Add(type!);

                    // Fallback: search class name across all namespaces with base check.
                    try
                    {
                        shortNameMatches.AddRange(
                            assembly.GetTypes()
                                .Where(t => t.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase) &&
                                            IsCompatible(t, requiredBaseType)));
                    }
                    catch
                    {
                        // Ignore dynamic assemblies that throw on GetTypes()
                    }
                }

                exactMatches = CollapseDuplicateIdentities(exactMatches);
                shortNameMatches = CollapseDuplicateIdentities(shortNameMatches);

                if(TryResolveUnique(exactMatches, cacheKey, typeName, "full name", out var resolved))
                    return resolved;

                if(exactMatches.Count > 1)
                {
                    Log.Warning($"[TypeResolver] Ambiguous full name '{typeName}'; skipping resolution.");
                    return null;
                }

                if(TryResolveUnique(shortNameMatches, cacheKey, typeName, "short name", out resolved))
                    return resolved;

                if(shortNameMatches.Count > 1)
                {
                    Log.Warning($"[TypeResolver] Ambiguous short name '{typeName}'; skipping resolution.");
                    return null;
                }

                return null;
            }
        }

        public static void ClearCache()
        {
            lock(_cacheLock)
            {
                _typeCache.Clear();
            }
        }

        /// <summary>
        /// Assemblies scanned when the direct lookups miss. With an injected
        /// gameplay assembly: that assembly plus the engine assembly (scene
        /// and database files store component types by short name, and engine
        /// types live outside the gameplay assembly — they must stay
        /// resolvable). Everything else stays excluded: an AppDomain-wide
        /// scan can re-introduce stale default-context copies of a
        /// hot-reloaded gameplay assembly, the exact identity collision the
        /// preferred assembly exists to break. With no injected provider the
        /// legacy AppDomain fallback applies (provider-less callers — see the
        /// deferred decision in the scan call site).
        /// </summary>
        private static IEnumerable<Assembly> CandidateAssembliesForMissScan()
        {
            if(_preferredAssembly != null)
            {
                yield return _preferredAssembly;

                var engineAssembly = typeof(TypeResolver).Assembly;
                if(!ReferenceEquals(engineAssembly, _preferredAssembly))
                    yield return engineAssembly;

                yield break;
            }

            foreach(var assembly in AppDomain.CurrentDomain.GetAssemblies())
                yield return assembly;
        }

        /// <summary>
        /// Marks the assembly whose types should win when the same assembly
        /// identity is loaded more than once (for example across a hot reload).
        /// Passing null clears the preference.
        /// </summary>
        public static void SetPreferredAssembly(Assembly? assembly)
        {
            lock(_cacheLock)
            {
                _preferredAssembly = assembly;
                _typeCache.Clear();
            }
        }

        private static List<Type> CollapseDuplicateIdentities(List<Type> matches)
        {
            var byIdentity = new Dictionary<string, Type>();
            foreach(var type in matches)
            {
                string key = $"{type.Assembly.FullName ?? string.Empty}|{type.FullName ?? type.Name}";
                if(!byIdentity.TryGetValue(key, out var existing))
                {
                    byIdentity[key] = type;
                }
                else if(IsPreferred(type) && !IsPreferred(existing))
                {
                    byIdentity[key] = type;
                }
            }

            return byIdentity.Values.ToList();
        }

        private static bool IsPreferred(Type type) =>
            _preferredAssembly != null && ReferenceEquals(type.Assembly, _preferredAssembly);

        private static bool IsPreferredAssemblyMatch(string assemblyIdentity)
        {
            if(_preferredAssembly == null || string.IsNullOrWhiteSpace(assemblyIdentity))
                return false;

            try
            {
                string? requestedName = new AssemblyName(assemblyIdentity).Name;
                return string.Equals(
                    requestedName,
                    _preferredAssembly.GetName().Name,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool AssemblyIdentityMatches(Assembly assembly, string assemblyIdentity)
        {
            try
            {
                var requested = new AssemblyName(assemblyIdentity);
                var actual = assembly.GetName();

                if(!string.Equals(requested.Name, actual.Name, StringComparison.OrdinalIgnoreCase))
                    return false;
                if(!string.Equals(requested.Version?.ToString(), actual.Version?.ToString(), StringComparison.Ordinal))
                    return false;
                if(!string.Equals(
                       NormalizeCulture(requested.CultureName),
                       NormalizeCulture(actual.CultureName),
                       StringComparison.OrdinalIgnoreCase))
                    return false;

                byte[]? requestedToken = requested.GetPublicKeyToken();
                byte[]? actualToken = actual.GetPublicKeyToken();
                bool requestedHasToken = requestedToken != null && requestedToken.Length > 0;
                bool actualHasToken = actualToken != null && actualToken.Length > 0;
                if(requestedHasToken != actualHasToken)
                    return false;
                if(requestedHasToken && !requestedToken!.SequenceEqual(actualToken!))
                    return false;

                return true;
            }
            catch
            {
                return false;
            }
        }

        // AssemblyName reports neutral culture as null or the empty string on
        // different inputs; treat both spellings as the same identity.
        private static string NormalizeCulture(string? culture) =>
            string.IsNullOrEmpty(culture) || culture.Equals("neutral", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : culture;

        private static bool TryResolveUnique(
            List<Type> matches,
            string cacheKey,
            string typeName,
            string matchKind,
            out Type? resolved)
        {
            var distinct = matches.Distinct().ToList();
            if(distinct.Count != 1)
            {
                resolved = null;
                return false;
            }

            resolved = distinct[0];
            _typeCache[cacheKey] = resolved;
            return true;
        }

        private static bool IsCompatible(Type? type, Type? requiredBaseType) =>
            type != null && (requiredBaseType == null || requiredBaseType.IsAssignableFrom(type));
    }
}
