using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// Stamps the Visual Studio solution and project files for a game project.
    /// <para>
    /// A Desktop-enabled project owns a <c>Source/&lt;Name&gt;.Desktop</c> executable
    /// that links <c>Source/&lt;Name&gt;.Gameplay</c> and the shared
    /// <c>Engine.Desktop.Host</c> library at compile time. The checked-in
    /// <c>Engine.Desktop</c> sample host is intentionally not part of generated
    /// solutions.
    /// </para>
    /// <para>
    /// <see cref="EnsureDesktopProject"/> repairs legacy projects that predate the
    /// Desktop host layout by generating the missing <c>Source/&lt;Name&gt;.Desktop</c>
    /// project and (when present) appending it to the existing solution file.
    /// </para>
    /// </summary>
    public static class SolutionGenerator
    {
        public const string DesktopHostProjectFileName = "Engine.Desktop.Host.csproj";

        public static void GenerateUserSolution(string projectRoot, string projectName, List<string> selectedPlatforms)
        {
            // 1. Locate the engine root source folder
            string engineInstallDir = GetEngineSourceRoot();

            // 2. Create Source/<Name>.Gameplay, referencing Engine.Core and linking Content/Assets
            string gameplayDir = ProjectPaths.GetGameplayProjectDirectory(projectRoot, projectName);
            Directory.CreateDirectory(gameplayDir);

            string engineCorePath = FindProjectFile(engineInstallDir, "Engine.Core.csproj");
            string relativeEngineCore = Path.GetRelativePath(gameplayDir, engineCorePath);

            // Compile the canonical Content/Assets script tree from the gameplay project.
            string scriptSourceRoot = ProjectPaths.GetScriptSourceRoot(projectRoot);
            string relativeAssetsPath = Path.GetRelativePath(gameplayDir, scriptSourceRoot);

            string gameplayCsprojContent = $@"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <!-- KNI chain-retarget (same pattern as Engine.Gameplay.csproj): desktop stays
       net8.0; when a KNI web/android host passes the EnableKni*/Tfm globals, this
       project retargets to the host band so Engine.Core's KNI-typed reference
       binds and the web wasm app can compile the project's gameplay assembly. -->
  <PropertyGroup>
    <KniAndroidTfm Condition="" '$(KniAndroidTfm)' == '' "">net8.0-android</KniAndroidTfm>
    <TargetFramework Condition="" '$(KniWebTfm)' != '' "">$(KniWebTfm)</TargetFramework>
    <TargetFramework Condition="" '$(KniWebTfm)' == '' and '$(EnableKniAndroid)' == 'true' "">$(KniAndroidTfm)</TargetFramework>
    <IsRidAgnostic Condition="" '$(EnableKniAndroid)' == 'true' "">true</IsRidAgnostic>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include=""{relativeEngineCore}"" />
  </ItemGroup>

  <!-- Include Content/Assets files so they show up under the project hierarchy in Visual Studio -->
  <ItemGroup>
    <Compile Include=""{relativeAssetsPath}\**\*.cs"" />
  </ItemGroup>
</Project>";

            string gameplayCsprojPath = Path.Combine(gameplayDir, $"{projectName}.Gameplay.csproj");
            File.WriteAllText(gameplayCsprojPath, gameplayCsprojContent);

            // 3. Create Source/<Name>.Desktop when the Desktop platform is selected
            string? desktopCsprojPath = null;
            if(selectedPlatforms.Contains("Desktop", StringComparer.OrdinalIgnoreCase))
            {
                desktopCsprojPath = GenerateDesktopHost(
                    projectRoot,
                    projectName,
                    engineInstallDir,
                    gameplayCsprojPath);
            }

            // 4. Generate the Master .sln File
            string slnPath = Path.Combine(projectRoot, $"{projectName}.sln");
            StringBuilder slnBuilder = new StringBuilder();

            slnBuilder.AppendLine("Microsoft Visual Studio Solution File, Format Version 12.00");
            slnBuilder.AppendLine("# Visual Studio Version 17");
            slnBuilder.AppendLine("VisualStudioVersion = 17.0.31903.59");
            slnBuilder.AppendLine("MinimumVisualStudioVersion = 10.0.40219.1");

            void AddProjectToSln(string displayName, string csprojFileName, string guid)
            {
                string absolutePath = FindProjectFile(engineInstallDir, csprojFileName);

                if(!File.Exists(absolutePath))
                {
                    Console.WriteLine($"[SolutionGenerator Warning] Could not locate project file '{csprojFileName}' under: {engineInstallDir}");
                    return;
                }

                AppendProject(slnBuilder, projectRoot, displayName, absolutePath, guid);
            }

            void AddLocalProjectToSln(string displayName, string absolutePath, string guid)
            {
                if(!File.Exists(absolutePath))
                {
                    Console.WriteLine($"[SolutionGenerator Warning] Could not locate local project file at: {absolutePath}");
                    return;
                }

                AppendProject(slnBuilder, projectRoot, displayName, absolutePath, guid);
            }

            // Add Engine and User projects to solution
            AddProjectToSln("Engine.Core", "Engine.Core.csproj", Guid.NewGuid().ToString());
            AddProjectToSln("Engine.Content", "Engine.Content.csproj", Guid.NewGuid().ToString());
            AddLocalProjectToSln($"{projectName}.Gameplay", gameplayCsprojPath, Guid.NewGuid().ToString());

            if(desktopCsprojPath is not null)
            {
                AddProjectToSln("Engine.Desktop.Host", DesktopHostProjectFileName, Guid.NewGuid().ToString());
                AddLocalProjectToSln($"{projectName}.Desktop", desktopCsprojPath, Guid.NewGuid().ToString());
            }

            if(selectedPlatforms.Contains("Android", StringComparer.OrdinalIgnoreCase))
                AddProjectToSln("Engine.Android", "Engine.Android.csproj", Guid.NewGuid().ToString());

            if(selectedPlatforms.Contains("Web", StringComparer.OrdinalIgnoreCase))
                AddProjectToSln("Engine.Web", "Engine.Web.csproj", Guid.NewGuid().ToString());

            File.WriteAllText(slnPath, slnBuilder.ToString());
        }

        /// <summary>
        /// Repairs a legacy project that predates the Desktop host layout: generates
        /// the missing <c>Source/&lt;Name&gt;.Desktop</c> project (csproj + Program.cs,
        /// same templates as <see cref="GenerateUserSolution"/>) and, if the
        /// <c>&lt;Name&gt;.sln</c> file exists and does not yet reference the Desktop
        /// project, appends it there. Idempotent: returns the existing Desktop csproj
        /// path unchanged when the project is already present.
        /// </summary>
        /// <param name="projectRoot">Root folder of the user project.</param>
        /// <param name="projectName">Name of the user project.</param>
        /// <returns>Absolute path of the Desktop csproj, existing or newly generated.</returns>
        /// <exception cref="InvalidOperationException">
        /// The gameplay project is missing (the project cannot be repaired) or an IO
        /// error prevented generation.
        /// </exception>
        public static string EnsureDesktopProject(string projectRoot, string projectName)
        {
            string desktopCsprojPath = ProjectPaths.GetDesktopProjectPath(projectRoot, projectName);
            if(File.Exists(desktopCsprojPath))
            {
                return desktopCsprojPath;
            }

            string gameplayCsprojPath = ProjectPaths.GetGameplayProjectPath(projectRoot, projectName);
            if(!File.Exists(gameplayCsprojPath))
            {
                throw new InvalidOperationException(
                    $"Cannot generate {projectName}.Desktop because {gameplayCsprojPath} is missing. Recreate the project from the launcher.");
            }

            try
            {
                string engineInstallDir = GetEngineSourceRoot();

                string hostCsprojPath = FindProjectFile(engineInstallDir, DesktopHostProjectFileName);
                if(!File.Exists(hostCsprojPath))
                {
                    throw new InvalidOperationException(
                        $"Could not locate '{DesktopHostProjectFileName}' under: {engineInstallDir}. The engine installation looks incomplete; reinstall the engine or recreate the project from the launcher.");
                }

                string generatedCsprojPath = GenerateDesktopHost(
                    projectRoot,
                    projectName,
                    engineInstallDir,
                    gameplayCsprojPath);

                AppendDesktopProjectToSolution(projectRoot, projectName, generatedCsprojPath);

                Console.WriteLine($"[SolutionGenerator] Generated missing {projectName}.Desktop project at: {generatedCsprojPath}");
                return generatedCsprojPath;
            }
            catch(Exception ex) when (
                ex is IOException or
                UnauthorizedAccessException or
                NotSupportedException or
                System.Security.SecurityException)
            {
                throw new InvalidOperationException(
                    $"Could not generate {projectName}.Desktop under {projectRoot}: {ex.GetType().Name}: {ex.Message}",
                    ex);
            }
        }

        /// <summary>
        /// Repairs a legacy gameplay csproj that predates the KNI chain-retarget:
        /// legacy projects carry a static net8.0 TargetFramework, so the editor's
        /// web publish (which retargets the whole chain through the KniWebTfm
        /// global) cannot compile them for the browser band — NuGet fails with
        /// NU1201. Appends the same retarget PropertyGroup the generator now
        /// writes; a late property group overrides the static one only when its
        /// condition holds, so desktop builds are unchanged. Idempotent: no-op
        /// when the csproj already retargets.
        /// </summary>
        /// <param name="gameplayCsprojPath">Absolute path of the user gameplay csproj.</param>
        /// <returns>True when the file was patched, false when already compatible.</returns>
        public static bool EnsureKniRetarget(string gameplayCsprojPath)
        {
            if(!File.Exists(gameplayCsprojPath))
            {
                return false;
            }

            string content = File.ReadAllText(gameplayCsprojPath);
            if(content.Contains("KniWebTfm", StringComparison.Ordinal))
            {
                return false;
            }

            const string retargetGroup = """
                  <!-- KNI chain-retarget (added by the editor's packaging; same pattern
                       as Engine.Gameplay.csproj): inert for desktop builds, retargets
                       to the web/android band when a KNI host passes its globals. -->
                  <PropertyGroup>
                    <KniAndroidTfm Condition=" '$(KniAndroidTfm)' == '' ">net8.0-android</KniAndroidTfm>
                    <TargetFramework Condition=" '$(KniWebTfm)' != '' ">$(KniWebTfm)</TargetFramework>
                    <TargetFramework Condition=" '$(KniWebTfm)' == '' and '$(EnableKniAndroid)' == 'true' ">$(KniAndroidTfm)</TargetFramework>
                    <IsRidAgnostic Condition=" '$(EnableKniAndroid)' == 'true' ">true</IsRidAgnostic>
                  </PropertyGroup>

                """;
            int closingIndex = content.LastIndexOf("</Project>", StringComparison.OrdinalIgnoreCase);
            if(closingIndex < 0)
            {
                return false;
            }

            string updated = string.Concat(
                content.AsSpan(0, closingIndex),
                retargetGroup,
                content.AsSpan(closingIndex));
            File.WriteAllText(gameplayCsprojPath, updated);
            Console.WriteLine($"[SolutionGenerator] Added KNI chain-retarget to {gameplayCsprojPath}");
            return true;
        }

        /// <summary>
        /// Appends the generated Desktop project to an existing solution file. A simple
        /// text insert before the Global section: Visual Studio tolerates missing
        /// per-project configuration sections, and dotnet publish never reads the sln.
        /// Skipped silently when no solution file exists or it already references the
        /// Desktop project.
        /// </summary>
        private static void AppendDesktopProjectToSolution(
            string projectRoot,
            string projectName,
            string desktopCsprojPath)
        {
            string slnPath = Path.Combine(projectRoot, $"{projectName}.sln");
            if(!File.Exists(slnPath))
            {
                return;
            }

            string content = File.ReadAllText(slnPath);
            string relativePath = Path.GetRelativePath(projectRoot, desktopCsprojPath);
            if(content.Contains(relativePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string projectBlock =
                $"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"{projectName}.Desktop\", \"{relativePath}\", \"{{{Guid.NewGuid().ToString().ToUpperInvariant()}}}\""
                + Environment.NewLine
                + "EndProject"
                + Environment.NewLine
                + Environment.NewLine;

            int insertionIndex = FindGlobalSectionIndex(content);
            string updated = insertionIndex < 0
                ? content + projectBlock
                : string.Concat(content.AsSpan(0, insertionIndex), projectBlock, content.AsSpan(insertionIndex));

            File.WriteAllText(slnPath, updated);
        }

        /// <summary>
        /// Index of the line that opens the Global section ("Global" on its own line),
        /// or -1 when the file has no Global section.
        /// </summary>
        private static int FindGlobalSectionIndex(string content)
        {
            int lineStart = 0;
            while(lineStart <= content.Length)
            {
                int lineEnd = content.IndexOf('\n', lineStart);
                if(lineEnd < 0)
                {
                    lineEnd = content.Length;
                }

                if(string.Equals(content[lineStart..lineEnd].Trim(), "Global", StringComparison.Ordinal))
                {
                    return lineStart;
                }

                if(lineEnd >= content.Length)
                {
                    break;
                }

                lineStart = lineEnd + 1;
            }

            return -1;
        }

        private static string GenerateDesktopHost(
            string projectRoot,
            string projectName,
            string engineInstallDir,
            string gameplayCsprojPath)
        {
            string desktopDir = ProjectPaths.GetDesktopProjectDirectory(projectRoot, projectName);
            Directory.CreateDirectory(desktopDir);

            string hostCsprojPath = FindProjectFile(engineInstallDir, DesktopHostProjectFileName);
            string relativeHost = Path.GetRelativePath(desktopDir, hostCsprojPath);
            string relativeGameplay = Path.GetRelativePath(desktopDir, gameplayCsprojPath);

            string desktopCsprojContent = $@"<Project Sdk=""Microsoft.NET.Sdk"">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <RollForward>Major</RollForward>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include=""MonoGame.Framework.DesktopGL"" Version=""3.8.*"" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include=""{relativeHost}"" />
    <ProjectReference Include=""{relativeGameplay}"" />
  </ItemGroup>
</Project>";

            string desktopCsprojPath = Path.Combine(desktopDir, $"{projectName}.Desktop.csproj");
            File.WriteAllText(desktopCsprojPath, desktopCsprojContent);

            string programContent = $@"using Engine.Core.Runtime;
using Engine.Desktop.Host;

// Project-owned DesktopGL host. Gameplay code is compile-time linked and copied
// next to this executable; DesktopGame force-loads it before scene deserialization
// so the project's components, managers, and systems resolve.
var options = DesktopLaunchOptions.Parse(args, AppContext.BaseDirectory);
options.GameplayAssemblyName = ""{projectName}.Gameplay"";

using var game = new DesktopGame(options);
game.Run();
";

            File.WriteAllText(Path.Combine(desktopDir, "Program.cs"), programContent);
            return desktopCsprojPath;
        }

        private static void AppendProject(
            StringBuilder slnBuilder,
            string projectRoot,
            string displayName,
            string absolutePath,
            string guid)
        {
            string relPath = Path.GetRelativePath(projectRoot, absolutePath);
            slnBuilder.AppendLine($"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"{displayName}\", \"{relPath}\", \"{{{guid}}}\"");
            slnBuilder.AppendLine("EndProject");
        }

        private static string GetEngineSourceRoot()
        {
            DirectoryInfo? dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);

            while(dir != null)
            {
                if(File.Exists(Path.Combine(dir.FullName, "Tesseract2D.sln")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }

            return AppDomain.CurrentDomain.BaseDirectory;
        }

        /// <summary>
        /// Finds a checked-in engine project by file name. Engine projects all live one
        /// directory below the repository root, so only top-level directories are
        /// probed; a recursive scan is slow and can fail on unrelated directories.
        /// </summary>
        private static string FindProjectFile(string rootDir, string csprojFileName)
        {
            var direct = Path.Combine(rootDir, csprojFileName);
            if(File.Exists(direct))
            {
                return direct;
            }

            try
            {
                foreach(var directory in Directory.GetDirectories(rootDir))
                {
                    var candidate = Path.Combine(directory, csprojFileName);
                    if(File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
            catch(IOException)
            {
                // Fall through to the unresolved path so the caller can warn.
            }
            catch(UnauthorizedAccessException)
            {
                // Fall through to the unresolved path so the caller can warn.
            }

            return direct;
        }
    }
}
