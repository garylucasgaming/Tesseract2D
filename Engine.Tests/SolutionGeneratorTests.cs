using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

public class SolutionGeneratorTests
{
    [Fact]
    public void GeneratesGameplayAndDesktopProjectsForDesktopPlatform()
    {
        var projectRoot = Path.Combine(NewTempDirectory(), "DemoGame");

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
        var projectRoot = Path.Combine(NewTempDirectory(), "WebGame");

        SolutionGenerator.GenerateUserSolution(projectRoot, "WebGame", new List<string>());

        Assert.False(File.Exists(ProjectPaths.GetDesktopProjectPath(projectRoot, "WebGame")));
        Assert.True(File.Exists(ProjectPaths.GetGameplayProjectPath(projectRoot, "WebGame")));

        var solution = File.ReadAllText(Path.Combine(projectRoot, "WebGame.sln"));
        Assert.DoesNotContain("WebGame.Desktop", solution);
        Assert.DoesNotContain("Engine.Desktop.Host", solution);
    }

    private static string NewTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"t2d-solution-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
