using Engine.Core.Runtime;
using Xunit;

namespace Engine.Tests;

public class DesktopLaunchOptionsTests
{
    private static Func<string, string?> NoEnvironment => _ => null;

    [Fact]
    public void ProjectArgumentWinsOverEnvironmentAndDiscovery()
    {
        var argumentRoot = NewTempDirectory("t2d-arg");
        var environmentRoot = NewTempDirectory("t2d-env");

        var options = DesktopLaunchOptions.Parse(
            new[] { "--project", argumentRoot },
            startDirectory: NewTempDirectory("t2d-start"),
            readEnvironment: name => name == DesktopLaunchOptions.ProjectRootEnvironmentVariable
                ? environmentRoot
                : null);

        Assert.Equal(Normalize(argumentRoot), options.ProjectRoot);
    }

    [Fact]
    public void EqualsFormOfProjectArgumentIsSupported()
    {
        var argumentRoot = NewTempDirectory("t2d-arg-equals");

        var options = DesktopLaunchOptions.Parse(
            new[] { $"--project={argumentRoot}" },
            readEnvironment: NoEnvironment);

        Assert.Equal(Normalize(argumentRoot), options.ProjectRoot);
    }

    [Fact]
    public void EnvironmentFillsMissingProjectArgument()
    {
        var environmentRoot = NewTempDirectory("t2d-env-only");

        var options = DesktopLaunchOptions.Parse(
            Array.Empty<string>(),
            startDirectory: NewTempDirectory("t2d-start-env"),
            readEnvironment: name => name == DesktopLaunchOptions.ProjectRootEnvironmentVariable
                ? environmentRoot
                : null);

        Assert.Equal(Normalize(environmentRoot), options.ProjectRoot);
    }

    [Fact]
    public void DiscoversProjectRootFromNestedBuildDirectory()
    {
        var projectRoot = CreateProjectWithManifest();
        var nested = Path.Combine(projectRoot, "Source", "Demo.Desktop", "bin", "Debug", "net8.0");
        Directory.CreateDirectory(nested);

        var options = DesktopLaunchOptions.Parse(
            null,
            startDirectory: nested,
            readEnvironment: NoEnvironment);

        Assert.Equal(Normalize(projectRoot), options.ProjectRoot);
    }

    [Fact]
    public void ReturnsNullProjectWhenNothingIsDiscoverable()
    {
        var isolated = NewTempDirectory("t2d-none");
        var options = DesktopLaunchOptions.Parse(
            new[] { "--unknown-flag", "value" },
            startDirectory: isolated,
            readEnvironment: NoEnvironment);

        Assert.Null(options.ProjectRoot);
        Assert.Null(options.ScenePath);
        Assert.Null(options.GameplayAssemblyName);
    }

    [Fact]
    public void BareSceneNameResolvesUnderDefaultScenesRoot()
    {
        var projectRoot = CreateProjectWithManifest();

        var options = DesktopLaunchOptions.Parse(
            new[] { "--project", projectRoot, "--scene", "Main" },
            readEnvironment: NoEnvironment);

        Assert.Equal(
            Path.Combine(projectRoot, "Content", "Assets", "Scenes", "Main.scene"),
            options.ScenePath);
    }

    [Fact]
    public void RelativeScenePathResolvesAgainstProjectRoot()
    {
        var projectRoot = CreateProjectWithManifest();

        var options = DesktopLaunchOptions.Parse(
            new[] { "--project", projectRoot, "--scene", "Content/Assets/Scenes/Other.scene" },
            readEnvironment: NoEnvironment);

        Assert.Equal(
            Path.Combine(projectRoot, "Content", "Assets", "Scenes", "Other.scene"),
            options.ScenePath);
    }

    [Fact]
    public void SceneEnvironmentVariableIsUsedWhenArgumentIsMissing()
    {
        var projectRoot = CreateProjectWithManifest();

        var options = DesktopLaunchOptions.Parse(
            new[] { "--project", projectRoot },
            readEnvironment: name => name == DesktopLaunchOptions.SceneEnvironmentVariable
                ? "Main"
                : null);

        Assert.Equal(
            Path.Combine(projectRoot, "Content", "Assets", "Scenes", "Main.scene"),
            options.ScenePath);
    }

    [Fact]
    public void GameplayAssemblyComesFromEnvironmentAndEscapeDefaultsOff()
    {
        var options = DesktopLaunchOptions.Parse(
            Array.Empty<string>(),
            readEnvironment: name => name == DesktopLaunchOptions.GameplayAssemblyEnvironmentVariable
                ? "Demo.Gameplay"
                : null);

        Assert.Equal("Demo.Gameplay", options.GameplayAssemblyName);
        Assert.False(options.ExitOnEscape);
    }

    private static string CreateProjectWithManifest()
    {
        var root = NewTempDirectory("t2d-project");
        var content = Path.Combine(root, "Content");
        Directory.CreateDirectory(content);
        File.WriteAllText(Path.Combine(content, "ProjectManifest.db"), "{}");
        return root;
    }

    private static string NewTempDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Normalize(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
