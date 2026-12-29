using Engine.Core.Serialization;
using System.IO;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Canonical layout for user projects. All editor consumers that locate
    /// gameplay scripts or compiler output should use these helpers rather than
    /// composing their own paths.
    /// </summary>
    public static class ProjectPaths
    {
        /// <summary>
        /// Directory the content builder writes XNB output into:
        /// <c>&lt;contentRoot&gt;/Bin</c>. This is the single canonical builder
        /// output location; every runtime content root derives from it.
        /// </summary>
        public static string GetContentBinPath(string projectRoot, ProjectManifest? manifest)
        {
            if (string.IsNullOrWhiteSpace(projectRoot))
                return string.Empty;

            return Path.Combine(ProjectLayout.GetContentPath(projectRoot, manifest), "Bin");
        }

        /// <summary>
        /// Directory a MonoGame ContentManager loads built assets from:
        /// the builder output's Content folder (<c>&lt;contentRoot&gt;/Bin/Content</c>).
        /// Feed this to <c>Content.RootDirectory</c>; it is guaranteed to match
        /// <see cref="GetContentBinPath"/> exactly as the builder wrote it.
        /// </summary>
        public static string GetContentRuntimeRoot(string projectRoot, ProjectManifest? manifest)
        {
            return Path.Combine(GetContentBinPath(projectRoot, manifest), "Content");
        }

        public static string GetScriptSourceRoot(string projectRoot)
        {
            return Path.Combine(projectRoot, "Content", "Assets");
        }

        public static string GetGameplayProjectDirectory(string projectRoot, string projectName)
        {
            return Path.Combine(projectRoot, "Source", $"{projectName}.Gameplay");
        }

        public static string GetGameplayProjectPath(string projectRoot, string projectName)
        {
            return Path.Combine(
                GetGameplayProjectDirectory(projectRoot, projectName),
                $"{projectName}.Gameplay.csproj");
        }

        /// <summary>
        /// Directory of the project-owned DesktopGL host. The generated executable
        /// links the gameplay project at compile time and is the ship target.
        /// </summary>
        public static string GetDesktopProjectDirectory(string projectRoot, string projectName)
        {
            return Path.Combine(projectRoot, "Source", $"{projectName}.Desktop");
        }

        public static string GetDesktopProjectPath(string projectRoot, string projectName)
        {
            return Path.Combine(
                GetDesktopProjectDirectory(projectRoot, projectName),
                $"{projectName}.Desktop.csproj");
        }

        /// <summary>
        /// Directory of the optional project-owned dedicated server host: a headless
        /// console executable that boots a renderless <c>GameHost</c> over the same
        /// manifest scene set as the Desktop host.
        /// </summary>
        public static string GetServerProjectDirectory(string projectRoot, string projectName)
        {
            return Path.Combine(projectRoot, "Source", $"{projectName}.Server");
        }

        public static string GetServerProjectPath(string projectRoot, string projectName)
        {
            return Path.Combine(
                GetServerProjectDirectory(projectRoot, projectName),
                $"{projectName}.Server.csproj");
        }

        public static string GetGameplayOutputDirectory(string projectRoot, string projectName)
        {
            return Path.Combine(
                GetGameplayProjectDirectory(projectRoot, projectName),
                "bin",
                "Debug",
                "net8.0");
        }

        public static string GetGameplayAssemblyPath(string projectRoot, string projectName)
        {
            return Path.Combine(
                GetGameplayOutputDirectory(projectRoot, projectName),
                $"{projectName}.Gameplay.dll");
        }
    }
}
