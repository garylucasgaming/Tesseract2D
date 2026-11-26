using Engine.Core.Utilities;
using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace Engine.Editor.Utilities
{
    public class ScriptAssemblyManager
    {
        private AssemblyLoadContext? _currentContext;

        private static List<Assembly> _loadedProjectAssemblies = new List<Assembly>();
        private static Assembly? _currentGameplayAssembly;

        public static IReadOnlyList<Assembly> LoadedProjectAssemblies => _loadedProjectAssemblies;
        public Assembly? CurrentAssembly
        {
            get; private set;
        }

        public void LoadGameplayAssembly(string dllPath)
        {
            // 1. Unload existing collectible context if present
            UnloadCurrentAssembly();

            string pdbPath = Path.ChangeExtension(dllPath, ".pdb");

            // 2. Read DLL and PDB bytes into memory streams (Prevents file locks on disk!)
            byte[] dllBytes = File.ReadAllBytes(dllPath);
            byte[]? pdbBytes = File.Exists(pdbPath) ? File.ReadAllBytes(pdbPath) : null;

            // 3. Create a collectible AssemblyLoadContext
            _currentContext = new AssemblyLoadContext($"GameplayContext_{Guid.NewGuid()}", isCollectible: true);

            using(MemoryStream dllStream = new MemoryStream(dllBytes))
            using(MemoryStream? pdbStream = pdbBytes != null ? new MemoryStream(pdbBytes) : null)
            {
                // Load assembly with debug symbols
                CurrentAssembly = _currentContext.LoadFromStream(dllStream, pdbStream);
            }

            _currentGameplayAssembly = CurrentAssembly;
            TypeResolver.SetPreferredAssembly(CurrentAssembly);

            Console.WriteLine($"[ScriptAssemblyManager] Successfully loaded {CurrentAssembly.FullName} into RAM!");
        }

        /// <summary>
        /// Refreshes the project assembly list and resolver cache. The gameplay
        /// assembly itself is loaded once by <see cref="LoadGameplayAssembly"/>;
        /// loading it again into the default context would create duplicate
        /// runtime types and make serialized component names ambiguous.
        /// </summary>
        public static void ReloadProjectAssemblies()
        {
            _loadedProjectAssemblies.Clear();
            if(_currentGameplayAssembly != null)
                _loadedProjectAssemblies.Add(_currentGameplayAssembly);

            TypeResolver.ClearCache();
        }


        public void UnloadCurrentAssembly()
        {
            if(_currentContext != null)
            {
                CurrentAssembly = null;
                _currentGameplayAssembly = null;
                _loadedProjectAssemblies.Clear();
                TypeResolver.SetPreferredAssembly(null);
                _currentContext.Unload();
                _currentContext = null;

                // Force Garbage Collection to clean up unloaded types
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }
}