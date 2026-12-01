using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Manifest-aware path resolution. Configured content paths are
    /// project-relative; absolute or escaping paths fall back to the canonical
    /// layout. Scene entries are stricter: rooted paths are rejected so a manifest
    /// cannot silently redirect scene loading outside the project. Explicit host
    /// overrides should be passed to <c>GameHost.LoadScene</c> directly.
    /// </summary>
    public static class ProjectLayout
    {
        public const string ManifestRelativePath = "Content/ProjectManifest.db";
        public const string GameplayInputFileName = "GameplayInput.inputactions";

        private const string DefaultContentRoot = "Content";
        private const string DefaultAssetsRoot = "Content/Assets";
        private const string DefaultScenesRoot = "Content/Assets/Scenes";
        private const string DefaultScriptsRoot = "Content/Assets/Scripts";
        private const string DefaultDatabasesRoot = "Content/Assets/Databases";

        public static string GetManifestPath(string projectRoot)
        {
            return Resolve(projectRoot, null, ManifestRelativePath, ManifestRelativePath);
        }

        public static string Resolve(
            string projectRoot,
            ProjectManifest? manifest,
            string configuredRelativePath,
            string fallbackRelativePath)
        {
            if(string.IsNullOrWhiteSpace(projectRoot))
                return string.Empty;

            var root = Path.GetFullPath(projectRoot);
            var relativePath = Normalize(configuredRelativePath);

            if(string.IsNullOrEmpty(relativePath) || !IsWithinProject(root, relativePath))
                relativePath = Normalize(fallbackRelativePath);

            if(string.IsNullOrEmpty(relativePath))
                return root;

            return Path.GetFullPath(Path.Combine(root, relativePath));
        }

        public static string GetContentPath(string projectRoot, ProjectManifest? manifest)
        {
            return Resolve(
                projectRoot,
                manifest,
                manifest?.Content?.ContentRoot ?? DefaultContentRoot,
                DefaultContentRoot);
        }

        public static string GetAssetsPath(string projectRoot, ProjectManifest? manifest)
        {
            return Resolve(
                projectRoot,
                manifest,
                manifest?.Content?.AssetsRoot ?? DefaultAssetsRoot,
                DefaultAssetsRoot);
        }

        public static string GetScenesPath(string projectRoot, ProjectManifest? manifest)
        {
            return Resolve(
                projectRoot,
                manifest,
                manifest?.Content?.ScenesRoot ?? DefaultScenesRoot,
                DefaultScenesRoot);
        }

        public static string GetScriptsPath(string projectRoot, ProjectManifest? manifest)
        {
            return Resolve(
                projectRoot,
                manifest,
                manifest?.Content?.ScriptSourceRoot ?? DefaultScriptsRoot,
                DefaultScriptsRoot);
        }

        /// <summary>
        /// Engine-owned action map. It lives beside the project manifest under the
        /// configured content root, not under <c>Assets</c>, so the MonoGame content
        /// builder never treats it as an XNB source.
        /// </summary>
        public static string GetInputActionsPath(string projectRoot, ProjectManifest? manifest)
        {
            return Path.Combine(
                GetContentPath(projectRoot, manifest),
                GameplayInputFileName);
        }

        public static string GetDatabasesPath(string projectRoot, ProjectManifest? manifest)
        {
            return Resolve(
                projectRoot,
                manifest,
                manifest?.Content?.DatabasesRoot ?? DefaultDatabasesRoot,
                DefaultDatabasesRoot);
        }

        public static string GetScriptOutputPath(
            string projectRoot,
            ProjectManifest? manifest,
            string? projectName)
        {
            if(string.IsNullOrWhiteSpace(projectRoot))
                return string.Empty;

            var configured = manifest?.Content?.ScriptOutputRoot;
            if(!string.IsNullOrWhiteSpace(configured))
            {
                return Resolve(projectRoot, manifest, configured, string.Empty);
            }

            var effectiveProjectName = string.IsNullOrWhiteSpace(projectName)
                ? Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot)))
                : projectName;

            return ProjectPaths.GetGameplayOutputDirectory(projectRoot, effectiveProjectName);
        }

        /// <summary>
        /// Resolves the scene an editor or headless host should open first.
        /// Registered scenes win; legacy manifests fall back to the last used
        /// scene and then <c>Main.scene</c>.
        /// </summary>
        public static string GetStartupScenePath(string projectRoot, ProjectManifest? manifest)
        {
            if(string.IsNullOrWhiteSpace(projectRoot))
                return string.Empty;

            var registered = manifest?.RegisteredScenes?
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToList() ?? new List<string>();

            if(registered.Count > 0)
            {
                var startup = manifest?.StartupScene;
                if(string.IsNullOrWhiteSpace(startup))
                    return ResolveScenePath(projectRoot, manifest, registered[0]);

                var startupKey = NormalizeSceneKey(startup);
                var startupFileName = NormalizeSceneKey(
                    Path.GetFileNameWithoutExtension(startup.Replace('\\', '/')));

                var match = registered.FirstOrDefault(path =>
                    string.Equals(NormalizeSceneKey(path), startupKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                        NormalizeSceneKey(Path.GetFileNameWithoutExtension(path.Replace('\\', '/'))),
                        startupFileName,
                        StringComparison.OrdinalIgnoreCase));

                if(match == null)
                    throw new InvalidOperationException(
                        $"[ProjectLayout] Startup scene '{startup}' is not registered by the project manifest.");

                return ResolveScenePath(projectRoot, manifest, match);
            }

            var candidates = new List<string>();
            var lastUsed = manifest?.LastUsedScene?.Replace('\\', '/').Trim();
            if(!string.IsNullOrWhiteSpace(lastUsed))
            {
                if(!lastUsed.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
                    lastUsed += ".scene";
                candidates.Add(lastUsed);
            }
            candidates.Add("Content/Assets/Scenes/Main.scene");

            foreach(var candidate in candidates)
            {
                var path = ResolveScenePath(projectRoot, manifest, candidate);
                if(File.Exists(path))
                    return path;
            }

            return ResolveScenePath(projectRoot, manifest, candidates[^1]);
        }

        public static string ResolveScenePath(
            string projectRoot,
            ProjectManifest? manifest,
            string scenePath)
        {
            if(string.IsNullOrWhiteSpace(projectRoot))
                return string.Empty;

            if(string.IsNullOrWhiteSpace(scenePath))
                return string.Empty;

            if(Path.IsPathRooted(scenePath))
                throw new InvalidOperationException(
                    $"[ProjectLayout] Scene path '{scenePath}' must be project-relative.");

            var normalized = scenePath.Replace('\\', '/').Trim().TrimStart('/');
            var hasDirectory = normalized.Contains('/');

            if(hasDirectory)
                return Resolve(projectRoot, manifest, normalized, DefaultScenesRoot);

            var scenesRelativePath = manifest?.Content?.ScenesRoot ?? DefaultScenesRoot;
            if(!IsWithinProject(Path.GetFullPath(projectRoot), scenesRelativePath))
                scenesRelativePath = DefaultScenesRoot;

            return Resolve(
                projectRoot,
                manifest,
                $"{scenesRelativePath.Trim().TrimStart('/').Replace('\\', '/')}/{normalized}",
                DefaultScenesRoot);
        }

        private static string Normalize(string path)
        {
            if(string.IsNullOrWhiteSpace(path))
                return string.Empty;

            return path.Replace('\\', '/').Trim().TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        }

        private static string NormalizeSceneKey(string value)
        {
            return value.Replace('\\', '/').Trim().TrimStart('/');
        }

        private static bool IsWithinProject(string root, string relativePath)
        {
            if(Path.IsPathRooted(relativePath))
                return false;

            var candidate = Path.GetFullPath(Path.Combine(root, relativePath));
            var trimmedRoot = Path.TrimEndingDirectorySeparator(root);

            return candidate.StartsWith(
                       trimmedRoot + Path.DirectorySeparatorChar,
                       StringComparison.OrdinalIgnoreCase)
                   || string.Equals(candidate, trimmedRoot, StringComparison.OrdinalIgnoreCase);
        }
    }
}
