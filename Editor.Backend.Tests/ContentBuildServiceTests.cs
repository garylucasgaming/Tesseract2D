using System.Text.Json;
using Editor.Backend.Content;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Engine.Content.Builder;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Engine.Frontend.Host;
using Microsoft.Xna.Framework.Content.Pipeline;
using MonoGame.Framework.Content.Pipeline.Builder;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class ContentBuildServiceTests : IDisposable
{
    private readonly List<string> _roots = new();

    [Fact]
    public void BuildArgumentsMirrorWinForms()
    {
        var root = CreateTempProjectRoot(out var manifest);
        var args = EditorContentBuildService.BuildArguments(root, manifest);

        Assert.Equal(ContentBuilderMode.Builder, args.Mode);
        Assert.Equal(ProjectLayout.GetAssetsPath(root, manifest), args.WorkingDirectory);
        Assert.Equal(ProjectLayout.GetAssetsPath(root, manifest), args.SourceDirectory);
        Assert.Equal(ProjectPaths.GetContentBinPath(root, manifest), args.OutputDirectory);
        // The runtime content root must be the builder output's Content folder,
        // so a built project always loads from where the builder wrote.
        Assert.Equal(Path.Combine(args.OutputDirectory, "Content"), ProjectPaths.GetContentRuntimeRoot(root, manifest));
        Assert.Equal(TargetPlatform.DesktopGL, args.Platform);
    }

    [Fact]
    public void BuildArgumentsDoNotTouchMgcb()
    {
        var root = CreateTempProjectRoot(out var manifest);
        _ = EditorContentBuildService.BuildArguments(root, manifest);

        Assert.Empty(Directory.GetFiles(root, "*.mgcb", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(root, "BuildContent.targets", SearchOption.AllDirectories));
    }

    public void Dispose()
    {
        foreach (var root in _roots)
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private string CreateTempProjectRoot(out ProjectManifest manifest)
    {
        var root = Path.Combine(Path.GetTempPath(), $"t2d-content-build-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        _roots.Add(root);

        manifest = new ProjectManifest
        {
            ProjectName = "ContentBuildTest",
            Content = new ContentSettingsDto
            {
                ContentRoot = "GameContent",
                AssetsRoot = "GameContent/Art",
            },
        };
        ProjectManifestSerializer.Save(ProjectLayout.GetManifestPath(root), manifest);
        return root;
    }
}

public sealed class EditorBackendHostContentBuildTests : IDisposable
{
    private static readonly JsonSerializerOptions PayloadOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _root;

    public EditorBackendHostContentBuildTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-host-build-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void FailedBuildDoesNotBlockShellNotification()
    {
        var rootPath = CreateProject(out var scenePath);
        var service = new FakeContentBuildService(fail: true);
        using var host = new EditorBackendHost(contentBuildService: service);

        var shells = new List<ProjectInfoDto>();
        host.EditorShellRequested = project => shells.Add(project);
        var hierarchyEvents = 0;
        using var subscription = host.EventBus.Subscribe(editorEvent =>
        {
            if (editorEvent.Type == EditorEventTypes.SceneHierarchyChanged)
                hierarchyEvents++;
        });

        host.EventBus.Publish(ProjectEvent(ProjectInfo(rootPath, scenePath)));

        Assert.Equal(1, service.Calls);
        Assert.Single(shells);
        Assert.Equal(rootPath, shells[0].RootPath);
        Assert.Equal(1, hierarchyEvents);
    }

    [Fact]
    public void SecondOpenReusesInFlightBuild()
    {
        var rootPath = CreateProject(out var scenePath);
        var service = new FakeContentBuildService();
        using var host = new EditorBackendHost(contentBuildService: service);

        var info = ProjectInfo(rootPath, scenePath);
        host.EventBus.Publish(ProjectEvent(info));
        host.EventBus.Publish(ProjectEvent(info));
        host.EventBus.Publish(ProjectEvent(ProjectInfo(
            rootPath + Path.DirectorySeparatorChar,
            scenePath)));

        Assert.Equal(1, service.Calls);
        service.Complete();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string CreateProject(out string scenePath)
    {
        var rootPath = Path.Combine(_root, $"project-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootPath);
        scenePath = "Content/Assets/Scenes/Main.scene";

        var context = new EngineContext
        {
            CurrentProjectRoot = rootPath,
            CurrentProjectName = "Demo",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Main" };
        scene.Spawn("Root", 0f, 0f);
        var fullPath = Path.Combine(rootPath, scenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        SceneSerializer.SaveScene(scene, fullPath);
        return rootPath;
    }

    private static ProjectInfoDto ProjectInfo(string rootPath, string scenePath)
        => new(
            rootPath,
            "Demo",
            "1.0.0",
            "1",
            scenePath,
            new[] { scenePath },
            new[] { "Desktop" });

    private static EditorEvent ProjectEvent(ProjectInfoDto info)
        => new(
            EditorEventTypes.ProjectOpened,
            JsonSerializer.SerializeToElement(info, PayloadOptions),
            "project.open");

    private sealed class FakeContentBuildService : IContentBuildService
    {
        private readonly TaskCompletionSource _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly bool _fail;
        private int _calls;

        public FakeContentBuildService(bool fail = false) => _fail = fail;

        public int Calls => Volatile.Read(ref _calls);

        public Task BuildAsync(string projectRoot, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return _fail
                ? Task.FromException(new InvalidOperationException("simulated content build failure"))
                : _completion.Task;
        }

        public void Complete() => _completion.TrySetResult();
    }
}
