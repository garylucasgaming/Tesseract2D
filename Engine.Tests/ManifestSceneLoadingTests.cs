using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Engine.Tests;

public class ManifestSceneLoadingTests
{
    [Fact]
    public void LoadManifestScenesRegistersScenesAndActivatesStartup()
    {
        var root = NewProjectRoot("manifest-scenes");
        try
        {
            WriteScene(root, "First");
            WriteScene(root, "Second");
            var manifest = new ProjectManifest
            {
                RegisteredScenes = new List<string>
                {
                    "Content/Assets/Scenes/First.scene",
                    "Content/Assets/Scenes/Second.scene"
                },
                StartupScene = "Second"
            };
            var host = NewHost(root);

            host.LoadManifestScenes(manifest, root);

            Assert.True(host.Scenes.IsRegistered("First"));
            Assert.True(host.Scenes.IsRegistered("Second"));
            Assert.False(host.Scenes.IsActive("First"));
            Assert.True(host.Scenes.IsActive("Second"));
            Assert.Equal(0, host.Scenes.GetLoadOrder("First"));
            Assert.Equal(1, host.Scenes.GetLoadOrder("Second"));
            Assert.Same(host.Scenes.GetActiveScenes().Single(), host.Scene);
            Assert.Equal("Second", host.Scene!.SceneName);
            Assert.Same(manifest, host.Context.CurrentProjectManifest);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadManifestScenesFallsBackToMainForLegacyManifest()
    {
        var root = NewProjectRoot("manifest-legacy");
        try
        {
            WriteScene(root, "Main");
            var manifest = new ProjectManifest();
            var host = NewHost(root);

            host.LoadManifestScenes(manifest, root);

            Assert.True(host.Scenes.IsActive("Main"));
            Assert.Equal("Main", host.Scene!.SceneName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadManifestScenesUsesConfiguredScenesRoot()
    {
        var root = NewProjectRoot("manifest-custom-root");
        try
        {
            var customScenesDirectory = Path.Combine(root, "Game", "Scenes");
            Directory.CreateDirectory(customScenesDirectory);
            WriteSceneFile(Path.Combine(customScenesDirectory, "Custom.scene"), "Custom", root);

            var manifest = new ProjectManifest
            {
                Content = new ContentSettingsDto { ScenesRoot = "Game/Scenes" },
                RegisteredScenes = new List<string> { "Game/Scenes/Custom.scene" },
                StartupScene = "Custom"
            };
            var host = NewHost(root);

            host.LoadManifestScenes(manifest, root);

            Assert.Equal(
                Path.Combine(customScenesDirectory, "Custom.scene"),
                host.Scenes.GetSourcePath("Custom"));
            Assert.Equal("Custom", host.Scene!.SceneName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadManifestScenesThrowsForMissingRegisteredScene()
    {
        var root = NewProjectRoot("manifest-missing");
        try
        {
            var manifest = new ProjectManifest
            {
                RegisteredScenes = new List<string> { "Content/Assets/Scenes/Missing.scene" }
            };
            var host = NewHost(root);

            Assert.Throws<FileNotFoundException>(() => host.LoadManifestScenes(manifest, root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadManifestScenesRejectsInvalidStartupBeforeReplacingSceneSet()
    {
        var root = NewProjectRoot("manifest-invalid-startup");
        try
        {
            WriteScene(root, "Main");
            var host = NewHost(root);
            var oldScene = new GameScene(host.Context, session: host.Session);
            host.AttachScene(oldScene);

            var manifest = new ProjectManifest
            {
                RegisteredScenes = new List<string> { "Content/Assets/Scenes/Main.scene" },
                StartupScene = "Missing"
            };

            Assert.Throws<InvalidOperationException>(
                () => host.LoadManifestScenes(manifest, root));

            Assert.True(host.Scenes.IsRegistered("Attached"));
            Assert.True(host.Scenes.IsActive("Attached"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadManifestScenesRejectsRootedRegisteredScene()
    {
        var root = NewProjectRoot("manifest-rooted");
        var outsideRoot = NewProjectRoot("manifest-outside");
        try
        {
            WriteScene(outsideRoot, "Outside");
            var outsidePath = Path.Combine(
                outsideRoot, "Content", "Assets", "Scenes", "Outside.scene");
            var manifest = new ProjectManifest
            {
                RegisteredScenes = new List<string> { outsidePath }
            };
            var host = NewHost(root);

            Assert.Throws<InvalidOperationException>(
                () => host.LoadManifestScenes(manifest, root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
            Directory.Delete(outsideRoot, recursive: true);
        }
    }

    [Fact]
    public void LoadManifestScenesToleratesNullLastUsedScene()
    {
        var root = NewProjectRoot("manifest-null-legacy");
        try
        {
            WriteScene(root, "Main");
            var manifest = new ProjectManifest { LastUsedScene = null! };
            var host = NewHost(root);

            host.LoadManifestScenes(manifest, root);

            Assert.Equal("Main", host.Scene!.SceneName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadManifestScenesReplacesExistingSceneSet()
    {
        var root = NewProjectRoot("manifest-replace");
        try
        {
            WriteScene(root, "Main");
            var host = NewHost(root);
            var oldScene = new GameScene(host.Context, session: host.Session);
            var manager = new CountingManager();
            oldScene.Managers.AddManager(manager);
            host.AttachScene(oldScene);

            host.LoadManifestScenes(new ProjectManifest(), root);

            Assert.False(host.Scenes.IsRegistered("Attached"));
            Assert.Equal(1, manager.ShutdownCount);
            Assert.Equal("Main", host.Scene!.SceneName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void GetStartupScenePathPrefersRegisteredStartupScene()
    {
        var root = NewProjectRoot("manifest-startup-path");
        try
        {
            var customScenesDirectory = Path.Combine(root, "Game", "Scenes");
            Directory.CreateDirectory(customScenesDirectory);
            WriteSceneFile(Path.Combine(customScenesDirectory, "Custom.scene"), "Custom", root);

            var manifest = new ProjectManifest
            {
                Content = new ContentSettingsDto { ScenesRoot = "Game/Scenes" },
                RegisteredScenes = new List<string> { "Game/Scenes/Custom.scene" },
                StartupScene = "Custom"
            };

            Assert.Equal(
                Path.Combine(customScenesDirectory, "Custom.scene"),
                ProjectLayout.GetStartupScenePath(root, manifest));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RequestSceneChangeSwitchesActiveSceneAndReloadsTargetFresh()
    {
        var root = NewProjectRoot("scene-change");
        try
        {
            WriteScene(root, "First");
            WriteScene(root, "Second");
            var manifest = new ProjectManifest
            {
                RegisteredScenes = new List<string>
                {
                    "Content/Assets/Scenes/First.scene",
                    "Content/Assets/Scenes/Second.scene"
                },
                StartupScene = "First"
            };
            var host = NewHost(root);
            host.LoadManifestScenes(manifest, root);

            var firstBefore = host.Scene!;
            var secondBefore = host.Scenes.GetRegisteredScenes()
                .Single(scene => scene.SceneName == "Second");

            Assert.True(firstBefore.RequestSceneChange("Second"));
            host.RunFrames(1, 1f / 60f);

            Assert.Equal("Second", host.Scene!.SceneName);
            Assert.NotSame(secondBefore, host.Scene);
            Assert.False(host.Scenes.IsActive("First"));
            Assert.True(host.Scenes.IsActive("Second"));
            Assert.Equal(1, host.Scenes.GetLoadOrder("Second"));

            // Cycling back also reloads the target rather than reusing stale state.
            Assert.True(host.Scene.RequestSceneChange("First"));
            host.RunFrames(1, 1f / 60f);

            Assert.Equal("First", host.Scene!.SceneName);
            Assert.NotSame(firstBefore, host.Scene);
            Assert.True(host.Scenes.IsActive("First"));
            Assert.False(host.Scenes.IsActive("Second"));
            host.Shutdown();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RequestSceneChangeLoadsManifestSceneWhenOnlyOneSceneIsRegistered()
    {
        var root = NewProjectRoot("scene-change-manifest-fallback");
        try
        {
            WriteScene(root, "First");
            WriteScene(root, "Second");
            var manifest = new ProjectManifest
            {
                RegisteredScenes = new List<string>
                {
                    "Content/Assets/Scenes/First.scene",
                    "Content/Assets/Scenes/Second.scene"
                },
                StartupScene = "First"
            };
            var host = NewHost(root);
            host.Context.CurrentProjectManifest = manifest;
            host.LoadScene(Path.Combine(root, "Content", "Assets", "Scenes", "First.scene"));

            Assert.True(host.Scene!.RequestSceneChange("Second"));
            host.RunFrames(1, 1f / 60f);

            Assert.Equal("Second", host.Scene!.SceneName);
            Assert.True(host.Scenes.IsActive("Second"));
            Assert.False(host.Scenes.IsActive("First"));

            Assert.False(host.TrySwitchScene("MissingScene"));
            Assert.Equal("Second", host.Scene.SceneName);
            host.Shutdown();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoadManifestScenesReadsManifestFromProjectRootWhenOmitted()
    {
        var root = NewProjectRoot("manifest-from-disk");
        try
        {
            WriteScene(root, "Main");
            var manifest = new ProjectManifest
            {
                ProjectName = "FromDisk",
                RegisteredScenes = new List<string> { "Content/Assets/Scenes/Main.scene" },
                StartupScene = "Main"
            };
            ProjectManifestSerializer.Save(ProjectLayout.GetManifestPath(root), manifest);
            var host = NewHost(root);

            host.LoadManifestScenes(projectRoot: root);

            Assert.Equal("FromDisk", host.Context.CurrentProjectManifest!.ProjectName);
            Assert.Equal("Main", host.Scene!.SceneName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static GameHost NewHost(string root)
    {
        var context = new EngineContext { CurrentProjectRoot = root };
        var session = new SessionGlobals(context, new NullInputSource());
        return new GameHost(context, session, new NullFrameRenderer());
    }

    private static string NewProjectRoot(string label)
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void WriteScene(string root, string sceneName)
    {
        var path = Path.Combine(root, "Content", "Assets", "Scenes", $"{sceneName}.scene");
        WriteSceneFile(path, sceneName, root);
    }

    private static void WriteSceneFile(string path, string sceneName, string root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var context = new EngineContext { CurrentProjectRoot = root };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = sceneName };
        SceneSerializer.SaveScene(scene, path);
    }

    private sealed class CountingManager : GameManager
    {
        public int ShutdownCount { get; private set; }

        public override void Initialize()
        {
        }

        public override void Update(float deltaTime)
        {
        }

        public override void Shutdown() => ShutdownCount++;
    }
}
