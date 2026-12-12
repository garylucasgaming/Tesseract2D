using Engine.Core.Runtime;
using System;
using System.IO;

namespace Engine.Core.Utilities
{
    /// <summary>
    /// Legacy path helper kept for backwards compatibility. Paths resolve
    /// through <see cref="EngineContext"/> (the canonical project root the
    /// host sets on load) instead of a hardcoded sandbox folder. New code
    /// should use <see cref="ProjectLayout"/>/<see cref="ProjectPaths"/>
    /// directly.
    /// </summary>
    public static class AssetPathProvider
    {
        private static string? _projectRootOverride;

        /// <summary>
        /// The absolute path to the active game project directory.
        /// Explicit assignment wins; otherwise it follows the project root
        /// registered on <see cref="EngineContext.Current"/>.
        /// </summary>
        public static string ProjectRootPath
        {
            get => _projectRootOverride ?? ResolveFromContext();
            set => _projectRootOverride = value;
        }

        /// <summary>
        /// Combines a relative asset path with the active project root path.
        /// Use this before sending any path to File.WriteAllText or File.ReadAllText.
        /// </summary>
        public static string ResolveProjectPath(string relativePath)
        {
            return Path.Combine(ProjectRootPath, relativePath);
        }

        /// <summary>
        /// Resolves paths for internal baseline engine content (Icons, Default Templates).
        /// These safely remain relative to the running executable application folder.
        /// </summary>
        public static string ResolveEnginePath(string relativePath)
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CoreContent", relativePath);
        }

        /// <summary>
        /// Reads the project root from the engine context. With no project
        /// loaded it falls back to the executable folder so callers never get
        /// a synthetic directory outside the project layout.
        /// </summary>
        private static string ResolveFromContext()
        {
            var context = EngineContext.Current;
            if(!string.IsNullOrWhiteSpace(context?.CurrentProjectRoot))
            {
                return Path.GetFullPath(context.CurrentProjectRoot!);
            }

            return AppDomain.CurrentDomain.BaseDirectory;
        }
    }
}
