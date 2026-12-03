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
            if(selectedPlatforms.Contains("Desktop"))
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

            if(selectedPlatforms.Contains("Android"))
                AddProjectToSln("Engine.Android", "Engine.Android.csproj", Guid.NewGuid().ToString());

            if(selectedPlatforms.Contains("iOS"))
                AddProjectToSln("Engine.Ios", "Engine.Ios.csproj", Guid.NewGuid().ToString());

            if(selectedPlatforms.Contains("Web"))
                AddProjectToSln("Engine.Web", "Engine.Web.csproj", Guid.NewGuid().ToString());

            File.WriteAllText(slnPath, slnBuilder.ToString());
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
