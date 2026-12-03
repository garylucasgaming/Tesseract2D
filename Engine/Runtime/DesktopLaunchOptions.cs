using System;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Resolved launch configuration for a standalone DesktopGL host.
    /// <para>
    /// Precedence is explicit argument, then environment variable, then discovery
    /// from the host's base directory. Parsing never throws on unknown arguments or
    /// a missing project: the host decides how to degrade.
    /// </para>
    /// </summary>
    public sealed class DesktopLaunchOptions
    {
        public const string ProjectRootArgument = "--project";
        public const string SceneArgument = "--scene";

        public const string ProjectRootEnvironmentVariable = "TESSERACT2D_PROJECT_ROOT";
        public const string SceneEnvironmentVariable = "TESSERACT2D_SCENE";
        public const string GameplayAssemblyEnvironmentVariable = "TESSERACT2D_GAMEPLAY_ASSEMBLY";

        /// <summary>Absolute project root, or null when none could be resolved.</summary>
        public string? ProjectRoot { get; set; }

        /// <summary>Absolute scene file path that overrides the manifest scene set.</summary>
        public string? ScenePath { get; set; }

        /// <summary>
        /// Gameplay assembly to force-load before scene deserialization so custom
        /// script types resolve. Generated project hosts set this to
        /// <c>&lt;Name&gt;.Gameplay</c>.
        /// </summary>
        public string? GameplayAssemblyName { get; set; }

        /// <summary>
        /// True for the repository sample host (Escape quits); false for a real game,
        /// where Escape belongs to gameplay.
        /// </summary>
        public bool ExitOnEscape { get; set; }

        /// <summary>
        /// Resolves launch options from command-line arguments, environment variables,
        /// and project discovery. Never throws for unknown arguments.
        /// </summary>
        /// <param name="args">Command-line arguments, usually the host's <c>args</c>.</param>
        /// <param name="startDirectory">Directory discovery starts from; defaults to the app base directory.</param>
        /// <param name="readEnvironment">Environment reader, injectable for tests.</param>
        public static DesktopLaunchOptions Parse(
            string[]? args,
            string? startDirectory = null,
            Func<string, string?>? readEnvironment = null)
        {
            var environment = readEnvironment ?? Environment.GetEnvironmentVariable;
            string? projectArgument = null;
            string? sceneArgument = null;

            if(args is not null)
            {
                for(var index = 0; index < args.Length; index++)
                {
                    if(TryReadValue(args, ref index, ProjectRootArgument, out var projectValue))
                    {
                        projectArgument = projectValue;
                    }
                    else if(TryReadValue(args, ref index, SceneArgument, out var sceneValue))
                    {
                        sceneArgument = sceneValue;
                    }
                }
            }

            var projectRoot = ResolveProjectRoot(
                projectArgument ?? environment(ProjectRootEnvironmentVariable),
                startDirectory);

            return new DesktopLaunchOptions
            {
                ProjectRoot = projectRoot,
                ScenePath = ResolveScenePath(sceneArgument ?? environment(SceneEnvironmentVariable), projectRoot),
                GameplayAssemblyName = Normalize(environment(GameplayAssemblyEnvironmentVariable))
            };
        }

        /// <summary>
        /// Walks up from <paramref name="startDirectory"/> looking for
        /// <c>Content/ProjectManifest.db</c>. Returns the project root or null.
        /// </summary>
        public static string? DiscoverProjectRoot(string? startDirectory)
        {
            var start = string.IsNullOrWhiteSpace(startDirectory)
                ? AppContext.BaseDirectory
                : startDirectory;

            DirectoryInfo? directory;
            try
            {
                directory = new DirectoryInfo(Path.GetFullPath(start));
            }
            catch(Exception)
            {
                return null;
            }

            while(directory is not null)
            {
                var manifestPath = Path.Combine(
                    directory.FullName,
                    ProjectLayout.ManifestRelativePath.Replace('/', Path.DirectorySeparatorChar));

                if(File.Exists(manifestPath))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            return null;
        }

        private static string? ResolveProjectRoot(string? explicitRoot, string? startDirectory)
        {
            if(!string.IsNullOrWhiteSpace(explicitRoot))
            {
                return NormalizeRoot(explicitRoot);
            }

            return DiscoverProjectRoot(startDirectory);
        }

        private static string? ResolveScenePath(string? scenePath, string? projectRoot)
        {
            if(string.IsNullOrWhiteSpace(scenePath))
            {
                return null;
            }

            var trimmed = scenePath.Trim();
            if(Path.IsPathRooted(trimmed))
            {
                return Path.GetFullPath(trimmed);
            }

            if(string.IsNullOrWhiteSpace(projectRoot))
            {
                return Path.GetFullPath(trimmed);
            }

            var hasDirectory = trimmed.Contains('/') || trimmed.Contains('\\');
            if(!hasDirectory)
            {
                var fileName = trimmed.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)
                    ? trimmed
                    : trimmed + ".scene";

                return Path.GetFullPath(Path.Combine(
                    ProjectLayout.GetScenesPath(projectRoot, null),
                    fileName));
            }

            return Path.GetFullPath(Path.Combine(projectRoot, trimmed));
        }

        private static string? NormalizeRoot(string path)
        {
            var trimmed = path.Trim();
            if(trimmed.Length == 0)
            {
                return null;
            }

            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        }

        private static string? Normalize(string? value)
            => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static bool TryReadValue(
            string[] args,
            ref int index,
            string name,
            out string? value)
        {
            var argument = args[index];

            if(argument.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                value = argument[(name.Length + 1)..].Trim();
                return true;
            }

            if(!string.Equals(argument, name, StringComparison.OrdinalIgnoreCase))
            {
                value = null;
                return false;
            }

            // A following argument that starts with "--" is the next flag, not a value.
            if(index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = args[++index].Trim();
                return true;
            }

            value = null;
            return true;
        }
    }
}
