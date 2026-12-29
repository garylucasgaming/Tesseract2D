using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

public class SolutionGeneratorTests : IDisposable
{
    private readonly List<string> _tempRoots = new();

    [Fact]
    public void GeneratesGameplayAndDesktopProjectsForDesktopPlatform()
    {
        var projectRoot = TrackTempDirectory("DemoGame");

        SolutionGenerator.GenerateUserSolution(projectRoot, "DemoGame", new List<string> { "Desktop" });

        var gameplayCsprojPath = ProjectPaths.GetGameplayProjectPath(projectRoot, "DemoGame");
        var desktopCsprojPath = ProjectPaths.GetDesktopProjectPath(projectRoot, "DemoGame");

        Assert.True(File.Exists(gameplayCsprojPath));

        var gameplayCsproj = File.ReadAllText(gameplayCsprojPath);
        Assert.Contains("Engine.Core.csproj", gameplayCsproj);
        Assert.Contains("Content\\Assets\\**\\*.cs", gameplayCsproj);

        Assert.True(File.Exists(desktopCsprojPath));
        var desktopCsproj = File.ReadAllText(desktopCsprojPath);
        Assert.Contains("<OutputType>WinExe</OutputType>", desktopCsproj);
        Assert.Contains("Engine.Desktop.Host.csproj", desktopCsproj);
        Assert.Contains("DemoGame.Gameplay.csproj", desktopCsproj);

        var program = File.ReadAllText(Path.Combine(Path.GetDirectoryName(desktopCsprojPath)!, "Program.cs"));
        Assert.Contains("DesktopLaunchOptions.Parse", program);
        Assert.Contains("GameplayAssemblyName = \"DemoGame.Gameplay\"", program);

        var solution = File.ReadAllText(Path.Combine(projectRoot, "DemoGame.sln"));
        Assert.Contains("DemoGame.Gameplay", solution);
        Assert.Contains("DemoGame.Desktop", solution);
        Assert.Contains("Engine.Desktop.Host", solution);
        Assert.DoesNotContain("Engine.Desktop\\Engine.Desktop.csproj", solution);
    }

    [Fact]
    public void OmitsDesktopHostWhenDesktopPlatformIsNotSelected()
    {
        var projectRoot = TrackTempDirectory("WebGame");

        SolutionGenerator.GenerateUserSolution(projectRoot, "WebGame", new List<string>());

        Assert.False(File.Exists(ProjectPaths.GetDesktopProjectPath(projectRoot, "WebGame")));
        Assert.True(File.Exists(ProjectPaths.GetGameplayProjectPath(projectRoot, "WebGame")));

        var solution = File.ReadAllText(Path.Combine(projectRoot, "WebGame.sln"));
        Assert.DoesNotContain("WebGame.Desktop", solution);
        Assert.DoesNotContain("Engine.Desktop.Host", solution);
    }

    [Fact]
    public void GeneratesDesktopProjectForLowercaseDesktopPlatform()
    {
        var projectRoot = TrackTempDirectory("CaseGame");

        SolutionGenerator.GenerateUserSolution(projectRoot, "CaseGame", new List<string> { "desktop" });

        Assert.True(File.Exists(ProjectPaths.GetDesktopProjectPath(projectRoot, "CaseGame")));

        var solution = File.ReadAllText(Path.Combine(projectRoot, "CaseGame.sln"));
        Assert.Contains("CaseGame.Desktop", solution);
        Assert.Contains("Engine.Desktop.Host", solution);
    }

    [Fact]
    public void GeneratesServerProjectWhenOptedIn()
    {
        var projectRoot = TrackTempDirectory("ServerGame");

        SolutionGenerator.GenerateUserSolution(
            projectRoot, "ServerGame", new List<string> { "Desktop" }, includeServerTemplate: true);

        var serverCsprojPath = ProjectPaths.GetServerProjectPath(projectRoot, "ServerGame");
        Assert.True(File.Exists(serverCsprojPath));

        var serverCsproj = File.ReadAllText(serverCsprojPath);
        Assert.Contains("<OutputType>Exe</OutputType>", serverCsproj);
        Assert.Contains("Engine.Networking.csproj", serverCsproj);
        Assert.Contains("ServerGame.Gameplay.csproj", serverCsproj);

        var program = File.ReadAllText(Path.Combine(Path.GetDirectoryName(serverCsprojPath)!, "Program.cs"));
        Assert.Contains("GameBootstrap.Initialize", program);
        Assert.Contains("GameplayAssemblyName = \"ServerGame.Gameplay\"", program);
        Assert.Contains("NullFrameRenderer", program);
        Assert.Contains("NetworkSession.Host", program);

        var solution = File.ReadAllText(Path.Combine(projectRoot, "ServerGame.sln"));
        Assert.Contains("ServerGame.Server", solution);
        Assert.Contains("Engine.Networking", solution);
    }

    [Fact]
    public void OmitsServerProjectByDefault()
    {
        var projectRoot = TrackTempDirectory("NoServerGame");

        SolutionGenerator.GenerateUserSolution(
            projectRoot, "NoServerGame", new List<string> { "Desktop" });

        Assert.False(File.Exists(ProjectPaths.GetServerProjectPath(projectRoot, "NoServerGame")));

        var solution = File.ReadAllText(Path.Combine(projectRoot, "NoServerGame.sln"));
        Assert.DoesNotContain("NoServerGame.Server", solution);
        Assert.DoesNotContain("Engine.Networking", solution);
    }

    [Fact]
    public void EnsureDesktopProjectGeneratesMissingDesktopProjectAndAppendsToSolution()
    {
        var projectRoot = TrackTempDirectory("LegacyGame");
        WriteLegacyGameplayProject(projectRoot, "LegacyGame");
        WriteLegacySolution(projectRoot, "LegacyGame");

        var desktopCsprojPath = SolutionGenerator.EnsureDesktopProject(projectRoot, "LegacyGame");

        Assert.Equal(ProjectPaths.GetDesktopProjectPath(projectRoot, "LegacyGame"), desktopCsprojPath);
        Assert.True(File.Exists(desktopCsprojPath));

        var desktopCsproj = File.ReadAllText(desktopCsprojPath);
        Assert.Contains("<OutputType>WinExe</OutputType>", desktopCsproj);
        Assert.Contains("Engine.Desktop.Host.csproj", desktopCsproj);
        Assert.Contains("LegacyGame.Gameplay.csproj", desktopCsproj);

        var program = File.ReadAllText(Path.Combine(Path.GetDirectoryName(desktopCsprojPath)!, "Program.cs"));
        Assert.Contains("DesktopLaunchOptions.Parse", program);
        Assert.Contains("GameplayAssemblyName = \"LegacyGame.Gameplay\"", program);

        var solution = File.ReadAllText(Path.Combine(projectRoot, "LegacyGame.sln"));
        Assert.Contains("LegacyGame.Gameplay", solution);
        Assert.Contains("LegacyGame.Desktop", solution);
    }

    [Fact]
    public void EnsureDesktopProjectAppendsToPreExistingSolutionWithoutDesktopEntry()
    {
        var projectRoot = TrackTempDirectory("AppendGame");
        WriteLegacyGameplayProject(projectRoot, "AppendGame");
        WriteLegacySolution(projectRoot, "AppendGame");

        SolutionGenerator.EnsureDesktopProject(projectRoot, "AppendGame");

        var solution = File.ReadAllText(Path.Combine(projectRoot, "AppendGame.sln"));
        Assert.Contains("AppendGame.Desktop", solution);
        Assert.Contains("Source\\AppendGame.Desktop\\AppendGame.Desktop.csproj", solution);
        // The Global section must stay intact and after the inserted project block.
        Assert.True(
            solution.IndexOf("AppendGame.Desktop", StringComparison.Ordinal)
            < solution.IndexOf("Global\n", StringComparison.Ordinal));
        Assert.Contains("EndGlobal", solution);
    }

    [Fact]
    public void EnsureDesktopProjectIsIdempotent()
    {
        var projectRoot = TrackTempDirectory("IdempotentGame");
        WriteLegacyGameplayProject(projectRoot, "IdempotentGame");

        var firstPath = SolutionGenerator.EnsureDesktopProject(projectRoot, "IdempotentGame");
        var firstContent = File.ReadAllText(firstPath);

        var secondPath = SolutionGenerator.EnsureDesktopProject(projectRoot, "IdempotentGame");

        Assert.Equal(firstPath, secondPath);
        Assert.Equal(firstContent, File.ReadAllText(firstPath));
    }

    [Fact]
    public void EnsureDesktopProjectThrowsWhenGameplayProjectIsMissing()
    {
        var projectRoot = TrackTempDirectory("BrokenGame");

        var exception = Assert.Throws<InvalidOperationException>(
            () => SolutionGenerator.EnsureDesktopProject(projectRoot, "BrokenGame"));

        Assert.Contains(
            ProjectPaths.GetGameplayProjectPath(projectRoot, "BrokenGame"),
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains("Recreate the project", exception.Message, StringComparison.Ordinal);
    }

    private static void WriteLegacyGameplayProject(string projectRoot, string projectName)
    {
        var gameplayDir = ProjectPaths.GetGameplayProjectDirectory(projectRoot, projectName);
        Directory.CreateDirectory(gameplayDir);
        File.WriteAllText(
            Path.Combine(gameplayDir, $"{projectName}.Gameplay.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\" />");
    }

    /// <summary>
    /// Minimal solution file fixture without any Desktop project entry.
    /// </summary>
    private static void WriteLegacySolution(string projectRoot, string projectName)
    {
        var originalSolution =
            "Microsoft Visual Studio Solution File, Format Version 12.00\n"
            + "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"" + projectName + ".Gameplay\", \"Source\\" + projectName + ".Gameplay\\" + projectName + ".Gameplay.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\n"
            + "EndProject\n"
            + "Global\n"
            + "\tGlobalSection(SolutionConfigurationPlatforms) = preSolution\n"
            + "\tEndGlobalSection\n"
            + "EndGlobal\n";
        File.WriteAllText(Path.Combine(projectRoot, $"{projectName}.sln"), originalSolution);
    }

    /// <summary>
    /// Mirror of the legacy pre-Desktop fixture: only the gameplay project exists
    /// under the project root.
    /// </summary>
    private string TrackTempDirectory(string projectName)
    {
        var guidRoot = Path.Combine(Path.GetTempPath(), $"t2d-solution-{Guid.NewGuid():N}");
        Directory.CreateDirectory(guidRoot);
        _tempRoots.Add(guidRoot);
        var projectRoot = Path.Combine(guidRoot, projectName);
        Directory.CreateDirectory(projectRoot);
        return projectRoot;
    }

    public void Dispose()
    {
        foreach (var root in _tempRoots)
        {
            try
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort cleanup; temp files are removed by the OS eventually.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
