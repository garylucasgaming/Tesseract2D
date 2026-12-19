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

        // Per-project context assemblies: maps a project root to the gameplay
        // assembly built for it. A process can host several projects at once
        // (combined template suites, the editor), and two of them may define
        // the same short type name in the global namespace — the legacy
        // AppDomain-wide scan cannot tell those apart and would report the
        // name ambiguous. The file being loaded pins the project, so the
        // serializers pass its path through FindContextAssemblyForPath and
        // the matching project's assembly wins before any wide scan.
        private static readonly List<(string Root, Assembly Assembly)> _contextAssemblies = new();

        /// <summary>
        /// Registers <paramref name="assembly"/> as the gameplay assembly of
        /// <paramref name="projectRoot"/>. Later registrations for the same
        /// root replace earlier ones; registrations accumulate across roots.
        /// </summary>
        public static void RegisterContextAssembly(string projectRoot, Assembly assembly)
        {
            if(string.IsNullOrWhiteSpace(projectRoot) || assembly == null)
                return;

            lock(_cacheLock)
            {
                string root = NormalizeRoot(projectRoot);
                _contextAssemblies.RemoveAll(entry => string.Equals(entry.Root, root, StringComparison.OrdinalIgnoreCase));
                _contextAssemblies.Add((root, assembly));
            }
        }

        /// <summary>
        /// Returns the registered context assembly whose project root is the
        /// closest ancestor directory of <paramref name="path"/> (a file or
        /// directory inside the project), or null when no root matches.
        /// </summary>
        public static Assembly? FindContextAssemblyForPath(string? path)
        {
            if(string.IsNullOrWhiteSpace(path))
                return null;

            string candidate;
            try
            {
                candidate = NormalizeRoot(path);
            }
            catch
            {
                return null;
            }

            lock(_cacheLock)
            {
                (string Root, Assembly Assembly)? best = null;
                foreach(var entry in _contextAssemblies)
                {
                    bool isPrefix = candidate.Equals(entry.Root, StringComparison.OrdinalIgnoreCase) ||
                                    candidate.StartsWith(entry.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                    if(!isPrefix)
                        continue;
                    if(best == null || entry.Root.Length > best.Value.Root.Length)
                        best = entry;
                }

                return best?.Assembly;
            }
        }

        private static string NormalizeRoot(string path)
        {
            string full = Path.GetFullPath(path);
            return Path.TrimEndingDirectorySeparator(full).ToString();
        }

        public static Type? FindType(string typeName, Type? requiredBaseType = null, Assembly? contextAssembly = null)
        {
            if(string.IsNullOrEmpty(typeName))
                return null;

            // Include base type in cache key to prevent collisions if same name exists under different bases.
            // The context assembly is part of the identity too: the same name
            // must resolve to a different type per owning project.
            string cacheKey = requiredBaseType != null ? $"{typeName}_{requiredBaseType.FullName}" : typeName;
            if(contextAssembly != null)
                cacheKey += $"|{contextAssembly.FullName ?? contextAssembly.Location}";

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

                // The context assembly (the gameplay assembly of the project
                // the loaded file belongs to) wins before any wide scan: two
                // projects can define the same type name in the global
                // namespace, and only the file's own project can pick the
                // right one.
                if(contextAssembly != null)
                {
                    Type? contextType = FindInAssembly(contextAssembly, lookupName, requiredBaseType);
                    if(contextType != null)
                    {
                        _typeCache[cacheKey] = contextType;
                        return contextType;
                    }
                }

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
                    Log.Error(
                        $"[TypeResolver] Ambiguous full name '{typeName}' across assemblies " +
                        $"[{DescribeAssemblies(exactMatches)}]; resolution rejected. Register a context " +
                        "assembly (TypeResolver.RegisterContextAssembly) for the project the loaded file belongs to.");
                    return null;
                }

                if(TryResolveUnique(shortNameMatches, cacheKey, typeName, "short name", out resolved))
                    return resolved;

                if(shortNameMatches.Count > 1)
                {
                    Log.Error(
                        $"[TypeResolver] Ambiguous short name '{typeName}' across assemblies " +
                        $"[{DescribeAssemblies(shortNameMatches)}]; resolution rejected. Register a context " +
                        "assembly (TypeResolver.RegisterContextAssembly) for the project the loaded file belongs to.");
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
        /// Clears every registered context assembly (test hygiene; hosts
        /// normally register once per loaded project).
        /// </summary>
        public static void ClearContextAssemblies()
        {
            lock(_cacheLock)
            {
                _contextAssemblies.Clear();
            }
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

        /// <summary>
        /// Exact full-name match inside one assembly, then a short-name scan
        /// of that assembly only. Used for context-assembly resolution.
        /// </summary>
        private static Type? FindInAssembly(Assembly assembly, string typeName, Type? requiredBaseType)
        {
            Type? type;
            try
            {
                type = assembly.GetType(typeName, false, true);
            }
            catch
            {
                type = null;
            }

            if(IsCompatible(type, requiredBaseType))
                return type;

            try
            {
                var matches = assembly.GetTypes()
                    .Where(t => t.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase) &&
                                IsCompatible(t, requiredBaseType))
                    .Distinct()
                    .ToList();
                return matches.Count == 1 ? matches[0] : null;
            }
            catch
            {
                return null;
            }
        }

        private static string DescribeAssemblies(List<Type> matches) =>
            string.Join(", ", matches
                .Select(match => match.Assembly.GetName().Name)
                .Distinct(StringComparer.OrdinalIgnoreCase));
    }
}
