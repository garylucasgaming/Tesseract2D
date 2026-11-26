using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

public class ManifestBackedPathTests
{
    [Fact]
    public void ManifestNullKeepsCanonicalPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-layout-{Guid.NewGuid():N}");
        var context = new EngineContext
        {
            CurrentProjectRoot = root,
            CurrentProjectName = "Fonts"
        };

        Assert.Equal(Path.Combine(root, "Content"), context.ContentPath);
        Assert.Equal(Path.Combine(root, "Content", "Assets"), context.AssetsPath);
        Assert.Equal(Path.Combine(root, "Content", "Assets", "Scenes"), context.ScenesPath);
        Assert.Equal(ProjectPaths.GetGameplayOutputDirectory(root, "Fonts"), context.ScriptOutputPath);
    }

    [Fact]
    public void ManifestOverridesScenesRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-layout-{Guid.NewGuid():N}");
        var context = new EngineContext
        {
            CurrentProjectRoot = root,
            CurrentProjectName = "Fonts",
            CurrentProjectManifest = new ProjectManifest
            {
                Content = new ContentSettingsDto
                {
                    ScenesRoot = "Custom/Scenes"
                }
            }
        };

        Assert.Equal(Path.Combine(root, "Custom", "Scenes"), context.ScenesPath);
        Assert.Equal(
            Path.Combine(root, "Custom", "Scenes", "Main.scene"),
            ProjectLayout.ResolveScenePath(root, context.CurrentProjectManifest, "Main.scene"));
    }

    [Fact]
    public void EmptyScriptOutputRootFallsBackToProjectPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-layout-{Guid.NewGuid():N}");
        var context = new EngineContext
        {
            CurrentProjectRoot = root,
            CurrentProjectName = "Fonts",
            CurrentProjectManifest = new ProjectManifest
            {
                Content = new ContentSettingsDto
                {
                    ScriptOutputRoot = ""
                }
            }
        };

        Assert.Equal(ProjectPaths.GetGameplayOutputDirectory(root, "Fonts"), context.ScriptOutputPath);
    }

    [Fact]
    public void ConfiguredScriptOutputRootOverridesProjectPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-layout-{Guid.NewGuid():N}");
        var context = new EngineContext
        {
            CurrentProjectRoot = root,
            CurrentProjectName = "Fonts",
            CurrentProjectManifest = new ProjectManifest
            {
                Content = new ContentSettingsDto
                {
                    ScriptOutputRoot = "Build/Gameplay"
                }
            }
        };

        Assert.Equal(Path.Combine(root, "Build", "Gameplay"), context.ScriptOutputPath);
    }

    [Fact]
    public void AbsoluteManifestPathFallsBackToCanonicalPath()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-layout-{Guid.NewGuid():N}");
        var manifest = new ProjectManifest
        {
            Content = new ContentSettingsDto
            {
                ScenesRoot = Path.Combine(Path.GetTempPath(), "not-inside-project")
            }
        };

        Assert.Equal(
            Path.Combine(root, "Content", "Assets", "Scenes"),
            ProjectLayout.Resolve(root, manifest, manifest.Content.ScenesRoot, "Content/Assets/Scenes"));
    }

    [Fact]
    public void ManifestPathsStayRelativeAfterSaveAndReload()
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-layout-{Guid.NewGuid():N}");
        var manifestPath = ProjectLayout.GetManifestPath(root);
        var manifest = new ProjectManifest
        {
            Content = new ContentSettingsDto
            {
                ScenesRoot = "Custom/Scenes"
            },
            RegisteredScenes = new List<string> { "Custom/Scenes/Main.scene" }
        };

        try
        {
            ProjectManifestSerializer.Save(manifestPath, manifest);
            var reloaded = ProjectManifestSerializer.Load(manifestPath);

            Assert.Equal("Custom/Scenes", reloaded.Content.ScenesRoot);
            Assert.All(reloaded.RegisteredScenes, path => Assert.False(Path.IsPathRooted(path)));
        }
        finally
        {
            if(File.Exists(manifestPath))
                File.Delete(manifestPath);
            if(Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
