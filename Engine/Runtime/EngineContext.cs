using Engine.Core.ECS;
using Engine.Core.Serialization;
using System;
using System.IO;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// The engine-facing description of the currently mounted project and session.
    /// Hosts create one context per session; the frozen editor bridges its static
    /// context manager onto this type.
    /// </summary>
    public interface IEngineContext
    {
        string? CurrentProjectRoot { get; set; }
        string? CurrentProjectName { get; set; }
        ProjectManifest? CurrentProjectManifest { get; set; }
        bool IsProjectLoaded { get; }

        bool PlayState { get; set; }
        int SelectedTileIndex { get; set; }

        GameScene? ActiveScene { get; set; }

        string ContentPath { get; }
        string BinPath { get; }
        string AssetsPath { get; }
        string ProjectSettingsPath { get; }
        string LibraryPath { get; }
        string ScenesPath { get; }
        string ScriptsPath { get; }
        string ScriptSourcePath { get; }
        string ScriptOutputPath { get; }
        string PrefabsPath { get; }
        string AudioPath { get; }
        string DatabasePath { get; }
        string MaterialsPath { get; }
        string TexturesPath { get; }
        string SpritesheetsPath { get; }
        string CurvesPath { get; }
        string GraphsPath { get; }
        string NoisesPath { get; }
        string TimelinesPath { get; }
        string AnimTreesPath { get; }
        string TileRulesPath { get; }

        string ResolveToAbsolutePath(string relativePath);
        string GetRelativePath(string absolutePath);
        string GetPath(params string[] segments);
    }

    /// <summary>
    /// Mutable, injectable implementation of <see cref="IEngineContext"/>.
    /// </summary>
    public sealed class EngineContext : IEngineContext
    {
        /// <summary>
        /// Compatibility context for code paths that have not been given an
        /// explicit context yet. New hosts should create their own instance.
        /// </summary>
        public static EngineContext Current { get; set; } = new();

        public string? CurrentProjectRoot { get; set; }
        public string? CurrentProjectName { get; set; }
        public ProjectManifest? CurrentProjectManifest { get; set; }

        public bool PlayState { get; set; }
        public int SelectedTileIndex { get; set; } = -1;

        public GameScene? ActiveScene { get; set; }

        public bool IsProjectLoaded => !string.IsNullOrEmpty(CurrentProjectRoot);

        public string ContentPath => ProjectLayout.GetContentPath(
            CurrentProjectRoot ?? string.Empty,
            CurrentProjectManifest);
        public string BinPath => ResolveFromContent("Bin", "Content/Bin");
        public string AssetsPath => ProjectLayout.GetAssetsPath(
            CurrentProjectRoot ?? string.Empty,
            CurrentProjectManifest);
        public string ProjectSettingsPath => GetPath("ProjectSettings");
        public string LibraryPath => GetPath("Library");
        public string ScenesPath => ProjectLayout.GetScenesPath(
            CurrentProjectRoot ?? string.Empty,
            CurrentProjectManifest);
        public string ScriptsPath => ProjectLayout.GetScriptsPath(
            CurrentProjectRoot ?? string.Empty,
            CurrentProjectManifest);
        public string ScriptSourcePath => ScriptsPath;
        public string ScriptOutputPath => ProjectLayout.GetScriptOutputPath(
            CurrentProjectRoot ?? string.Empty,
            CurrentProjectManifest,
            CurrentProjectName);
        public string PrefabsPath => ResolveFromAssets("Prefabs", "Content/Assets/Prefabs");
        public string AudioPath => ResolveFromAssets("Audio", "Content/Assets/Audio");
        public string DatabasePath => ProjectLayout.GetDatabasesPath(
            CurrentProjectRoot ?? string.Empty,
            CurrentProjectManifest);
        public string MaterialsPath => ResolveFromAssets("Materials", "Content/Assets/Materials");
        public string TexturesPath => ResolveFromAssets("Textures", "Content/Assets/Textures");
        public string SpritesheetsPath => ResolveFromAssets("Spritesheets", "Content/Assets/Spritesheets");
        public string CurvesPath => ResolveFromAssets("Curves", "Content/Assets/Curves");
        public string GraphsPath => ResolveFromAssets("Graphs", "Content/Assets/Graphs");
        public string NoisesPath => ResolveFromAssets("Noises", "Content/Assets/Noises");
        public string TimelinesPath => ResolveFromAssets("Timelines", "Content/Assets/Timelines");
        public string AnimTreesPath => ResolveFromAssets("AnimTrees", "Content/Assets/AnimTrees");
        public string TileRulesPath => ResolveFromAssets("TileRules", "Content/Assets/TileRules");

        public string ResolveToAbsolutePath(string relativePath)
        {
            if(!IsProjectLoaded)
            {
                throw new InvalidOperationException(
                    "[Engine Context] Cannot resolve paths while no project context is mounted.");
            }

            var cleanRelative = relativePath.Replace('\\', '/').TrimStart('/')
                .Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(CurrentProjectRoot!, cleanRelative);
        }

        public string GetRelativePath(string absolutePath)
        {
            if(!IsProjectLoaded)
                return absolutePath;

            var cleanRoot = CurrentProjectRoot!.Replace('\\', '/').TrimEnd('/') + "/";
            var cleanAbsolute = absolutePath.Replace('\\', '/');

            if(cleanAbsolute.StartsWith(cleanRoot, StringComparison.OrdinalIgnoreCase))
                return cleanAbsolute[cleanRoot.Length..];

            return absolutePath;
        }

        public string GetPath(params string[] segments)
        {
            if(!IsProjectLoaded)
                return string.Empty;

            var path = CurrentProjectRoot!;
            foreach(var segment in segments)
            {
                path = Path.Combine(path, segment);
            }
            return path;
        }

        private string ResolveFromContent(string child, string fallbackRelativePath)
        {
            var configured = CurrentProjectManifest?.Content?.ContentRoot;
            var combined = string.IsNullOrWhiteSpace(configured)
                ? fallbackRelativePath
                : $"{configured.Replace('\\', '/').Trim().TrimStart('/')}/{child}";

            return ProjectLayout.Resolve(
                CurrentProjectRoot ?? string.Empty,
                CurrentProjectManifest,
                combined,
                fallbackRelativePath);
        }

        private string ResolveFromAssets(string child, string fallbackRelativePath)
        {
            var configured = CurrentProjectManifest?.Content?.AssetsRoot;
            var combined = string.IsNullOrWhiteSpace(configured)
                ? fallbackRelativePath
                : $"{configured.Replace('\\', '/').Trim().TrimStart('/')}/{child}";

            return ProjectLayout.Resolve(
                CurrentProjectRoot ?? string.Empty,
                CurrentProjectManifest,
                combined,
                fallbackRelativePath);
        }
    }
}
