using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

// Project creation logs through the process-wide Log.OnLogEntry event. Serialize the
// assembly's tests so the log-bridge assertions cannot observe another test's log.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Editor.Backend.Tests;

public class ProjectServiceTests
{
    [Fact]
    public async Task CreateAsyncWritesValidV1ManifestAndStartupScene()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = CreateService(root);

        var info = await service.CreateAsync(parent, "BackendTestProject", new List<string> { "Desktop" });

        Assert.False(string.IsNullOrWhiteSpace(info.RootPath));
        var manifestPath = ProjectLayout.GetManifestPath(info.RootPath);
        var manifest = ProjectManifestSerializer.Load(manifestPath);
        Assert.Equal(1, manifest.Version);
        Assert.Contains("Content/Assets/Scenes/Main.scene", manifest.RegisteredScenes);
        var startupScenePath = ProjectLayout.GetStartupScenePath(info.RootPath, manifest);
        Assert.False(string.IsNullOrWhiteSpace(startupScenePath));
        Assert.True(File.Exists(startupScenePath));
    }

    [Fact]
    public async Task CreateAsyncGeneratesGameplayAndDesktopProjects()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = CreateService(root);

        var info = await service.CreateAsync(parent, "BackendHostProject", new List<string> { "Desktop" });

        Assert.True(File.Exists(Path.Combine(info.RootPath, "BackendHostProject.sln")));
        Assert.True(File.Exists(ProjectPaths.GetGameplayProjectPath(info.RootPath, info.Name)));
        Assert.True(File.Exists(ProjectPaths.GetDesktopProjectPath(info.RootPath, info.Name)));
    }

    [Fact]
    public async Task OpenAsyncReadsEngineVersionAndManifestVersion()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = CreateService(root);
        var created = await service.CreateAsync(parent, "BackendVersionedProject", new List<string> { "Desktop" });

        var info = await service.OpenAsync(created.RootPath);

        Assert.False(string.IsNullOrWhiteSpace(info.EngineVersion));
        Assert.Equal("1", info.ProjectManifestVersion);
        Assert.Equal(created.RootPath, info.RootPath);
        Assert.False(string.IsNullOrWhiteSpace(info.StartupScenePath));
    }

    [Fact]
    public async Task OpenAsyncUsesEngineAssemblyVersionRatherThanManifestFallback()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = CreateService(root);
        var created = await service.CreateAsync(parent, "EngineVersionProject");
        var manifestPath = ProjectLayout.GetManifestPath(created.RootPath);
        var manifest = ProjectManifestSerializer.Load(manifestPath);
        manifest.EngineVersion = "0.0.1";
        ProjectManifestSerializer.Save(manifestPath, manifest);

        var info = await service.OpenAsync(created.RootPath);

        Assert.False(string.IsNullOrWhiteSpace(info.EngineVersion));
        Assert.NotEqual("0.0.1", info.EngineVersion);
    }

    [Fact]
    public async Task OpeningExistingProjectUpdatesRecentListOrder()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = CreateService(root);
        var first = await service.CreateAsync(parent, "RecentProjectOne");
        var second = await service.CreateAsync(parent, "RecentProjectTwo");

        var opened = await service.OpenAsync(first.RootPath);
        var recent = await service.GetRecentAsync();

        Assert.Equal(2, recent.Count);
        Assert.Equal(opened.RootPath, recent[0].Path);
        Assert.Equal(second.RootPath, recent[1].Path);
    }

    [Fact]
    public async Task DeleteToRecycleBinAsyncCallsFakeDeleterAndRemovesRecentEntry()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var recycleBin = new FakeRecycleBinDeleter();
        var service = new ProjectService(
            new UserSettingsService(Path.Combine(root, "settings.json")),
            recycleBin);
        var created = await service.CreateAsync(parent, "DeleteMeProject");

        var recentBeforeDelete = await service.GetRecentAsync();
        Assert.Single(recentBeforeDelete);

        await service.DeleteToRecycleBinAsync(created.RootPath);

        Assert.True(recycleBin.DeleteDirectoryCalled);
        Assert.Empty(await service.GetRecentAsync());
        Assert.True(Directory.Exists(created.RootPath));
    }

    [Fact]
    public async Task DeleteToRecycleBinAsyncWithoutManifestThrowsAndLeavesRecentEntryUnchanged()
    {
        var root = CreateTempRoot();
        var candidate = Path.Combine(root, "not-a-project");
        Directory.CreateDirectory(candidate);
        var settingsPath = Path.Combine(root, "settings.json");
        var settings = new UserSettingsService(settingsPath);
        var recycleBin = new FakeRecycleBinDeleter();
        var service = new ProjectService(settings, recycleBin);
        await settings.TouchRecentProjectAsync(new RecentProjectDto(
            "Not a project",
            candidate,
            DateTimeOffset.UtcNow,
            new[] { "Desktop" }));
        var recentBefore = await service.GetRecentAsync();
        var settingsBefore = File.ReadAllText(settingsPath);

        Assert.False(File.Exists(ProjectLayout.GetManifestPath(candidate)));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.DeleteToRecycleBinAsync(candidate));

        Assert.True(exception.Message.Contains("manifest", StringComparison.OrdinalIgnoreCase));
        Assert.False(recycleBin.DeleteDirectoryCalled);
        Assert.False(recycleBin.DeleteFileCalled);
        var recentAfter = await service.GetRecentAsync();
        Assert.Single(recentAfter);
        Assert.Equal(candidate, recentAfter[0].Path);
        Assert.Equal(recentBefore[0].Name, recentAfter[0].Name);
        Assert.Equal(recentBefore[0].LastOpened, recentAfter[0].LastOpened);
        Assert.Equal(settingsBefore, File.ReadAllText(settingsPath));
    }

    [Fact]
    public async Task LiteralCurlyBraceManifestLoadsWithDefaults()
    {
        var root = CreateTempRoot();
        var manifestPath = ProjectLayout.GetManifestPath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
        File.WriteAllText(manifestPath, "{}");
        var service = CreateService(root);

        var info = await service.OpenAsync(root);

        Assert.Equal("1", info.ProjectManifestVersion);
        Assert.False(string.IsNullOrWhiteSpace(info.StartupScenePath));
    }

    [Fact]
    public async Task OpenAsyncMissingManifestThrowsReadableInvalidOperationException()
    {
        var root = CreateTempRoot();
        var service = CreateService(root);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.OpenAsync(root));

        Assert.True(exception.Message.Contains("manifest", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateAsyncRejectsBlankName()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = CreateService(root);

        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(parent, "   "));
    }

    [Fact]
    public async Task CreateAsyncRejectsNonCanonicalTargetPlatforms()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = CreateService(root);

        var exception = await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(
            parent, "BadPlatformProject", new List<string> { "Desktop", "Node" }));

        Assert.Contains("Unknown build target 'Node'", exception.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(parent, "BadPlatformProject")));
    }

    [Fact]
    public async Task CreateAsyncAcceptsBuildTargetIdsAndCanonicalizesSpellings()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = CreateService(root);

        var info = await service.CreateAsync(parent, "AliasPlatformProject",
            new List<string> { "desktopgl", "android", "WEB" });

        Assert.Equal(new[] { "Desktop", "Android", "Web" }, info.TargetPlatforms);
        var manifest = ProjectManifestSerializer.Load(
            ProjectLayout.GetManifestPath(info.RootPath));
        Assert.Equal(new[] { "Desktop", "Android", "Web" }, manifest.TargetPlatforms);
    }

    [Fact]
    public async Task CreateAsyncRejectsNameWithPathSeparator()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var service = CreateService(root);
        var name = "bad" + Path.DirectorySeparatorChar + "name";

        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateAsync(parent, name));
    }

    [Fact]
    public async Task CreateAsyncRejectsMissingParentDirectory()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "missing-parent");
        var service = CreateService(root);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => service.CreateAsync(parent, "Project"));
    }

    [Fact]
    public async Task CreateAsyncRejectsExistingProjectRoot()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        Directory.CreateDirectory(Path.Combine(parent, "ExistingProject"));
        var service = CreateService(root);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(parent, "ExistingProject"));
    }

    [Fact]
    public async Task ProjectCommandsDispatchThroughCommandDispatcherWithExpectedEvents()
    {
        var root = CreateTempRoot();
        var parent = Path.Combine(root, "parent");
        Directory.CreateDirectory(parent);
        var catalog = new CommandCatalog();
        var projects = CreateService(root);
        ProjectCommands.Register(catalog, projects);
        var (dispatcher, dirtyState, undoStack) = CreateDispatcher(catalog);

        var failed = await dispatcher.DispatchAsync(
            new CommandRequest("project.open", JsonSerializer.SerializeToElement(new { rootPath = Path.Combine(root, "missing") })));
        Assert.False(failed.Success);
        Assert.Equal("CommandFailed", failed.Error);
        Assert.Single(failed.Events);
        Assert.Equal("CommandFailed", failed.Events[0].Type);

        var created = await dispatcher.DispatchAsync(
            new CommandRequest("project.create", JsonSerializer.SerializeToElement(new { parentDirectory = parent, projectName = "DispatchedProject" })));
        Assert.True(created.Success);
        var createdEvents = created.Events.Where(e => e.Type == "ProjectCreated").ToList();
        Assert.Single(createdEvents);
        Assert.Equal(0, created.Events.Count(e => e.Type == "DirtyStateChanged"));
        Assert.False(dirtyState.IsDirty);
        Assert.False(undoStack.CanUndo);

        var createdRoot = Path.Combine(parent, "DispatchedProject");
        var opened = await dispatcher.DispatchAsync(
            new CommandRequest("project.open", JsonSerializer.SerializeToElement(new { rootPath = createdRoot })));
        Assert.True(opened.Success);
        var openedEvents = opened.Events.Where(e => e.Type == "ProjectOpened").ToList();
        Assert.Single(openedEvents);
        Assert.Equal(0, opened.Events.Count(e => e.Type == "DirtyStateChanged"));
        Assert.False(dirtyState.IsDirty);

        var deleted = await dispatcher.DispatchAsync(
            new CommandRequest("project.delete", JsonSerializer.SerializeToElement(new { rootPath = createdRoot })));
        Assert.True(deleted.Success);
        var deletedEvents = deleted.Events.Where(e => e.Type == "ProjectDeleted").ToList();
        Assert.Single(deletedEvents);
        Assert.Equal(0, deleted.Events.Count(e => e.Type == "DirtyStateChanged"));

        var recent = await dispatcher.DispatchAsync(new CommandRequest("project.recent", JsonSerializer.SerializeToElement(new { })));
        Assert.True(recent.Success);
        Assert.Empty(recent.Events);
        Assert.False(dirtyState.IsDirty);
    }

    [Fact]
    public async Task ProjectPickFolderForwardsSeamAndFailsWhenHostHasNoPicker()
    {
        var catalog = new CommandCatalog();
        var projects = CreateService(CreateTempRoot());
        string? picked = @"C:\Picked\Folder";
        ProjectCommands.Register(catalog, projects, pickFolder: () => picked);
        var (dispatcher, dirtyState, _) = CreateDispatcher(catalog);

        var success = await dispatcher.DispatchAsync(
            new CommandRequest("project.pickFolder", JsonSerializer.SerializeToElement(new { })));
        Assert.True(success.Success);
        Assert.Equal(@"C:\Picked\Folder", success.Output.GetProperty("path").GetString());
        Assert.Empty(success.Events);
        Assert.False(dirtyState.IsDirty);

        // Cancel path: the seam returns null and the command forwards it.
        picked = null;
        var cancelled = await dispatcher.DispatchAsync(
            new CommandRequest("project.pickFolder", JsonSerializer.SerializeToElement(new { })));
        Assert.True(cancelled.Success);
        Assert.Equal(JsonValueKind.Null, cancelled.Output.GetProperty("path").ValueKind);

        // A host without a picker seam reports a clean failure instead.
        var bareCatalog = new CommandCatalog();
        ProjectCommands.Register(bareCatalog, projects);
        var (bareDispatcher, _, _) = CreateDispatcher(bareCatalog);
        var missing = await bareDispatcher.DispatchAsync(
            new CommandRequest("project.pickFolder", JsonSerializer.SerializeToElement(new { })));
        Assert.False(missing.Success);
        Assert.Equal("CommandFailed", missing.Error);
    }

    [Fact]
    public async Task SettingsCommandsDispatchThroughCommandDispatcherWithExpectedEvents()
    {
        var root = CreateTempRoot();
        var catalog = new CommandCatalog();
        var settings = new UserSettingsService(Path.Combine(root, "settings.json"));
        SettingsCommands.Register(catalog, settings);
        var (dispatcher, dirtyState, undoStack) = CreateDispatcher(catalog);

        var loaded = await dispatcher.DispatchAsync(new CommandRequest("settings.load", JsonSerializer.SerializeToElement(new { })));
        Assert.True(loaded.Success);
        Assert.Empty(loaded.Events);
        Assert.False(dirtyState.IsDirty);

        var saved = await dispatcher.DispatchAsync(
            new CommandRequest(
                "settings.save",
                JsonSerializer.SerializeToElement(new { settings = new UserSettingsDto { SchemaVersion = 1, OpenBuiltInToolIds = new List<string> { BuiltInToolIds.Hierarchy } } })));
        Assert.True(saved.Success);
        var savedEvents = saved.Events.Where(e => e.Type == "SettingsChanged").ToList();
        Assert.Single(savedEvents);
        Assert.Equal(0, saved.Events.Count(e => e.Type == "DirtyStateChanged"));
        Assert.False(dirtyState.IsDirty);
        Assert.False(undoStack.CanUndo);
    }

    private static ProjectService CreateService(string root)
        => new(
            new UserSettingsService(Path.Combine(root, "settings.json")),
            new FakeRecycleBinDeleter());

    private static (CommandDispatcher Dispatcher, DirtyState DirtyState, UndoStack UndoStack) CreateDispatcher(CommandCatalog catalog)
    {
        var eventBus = new EventBus();
        var dirtyState = new DirtyState(eventBus);
        var undoStack = new UndoStack();
        return (new CommandDispatcher(catalog, eventBus, dirtyState, undoStack), dirtyState, undoStack);
    }

    private static string CreateTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "t2d-backend-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private sealed class FakeRecycleBinDeleter : IRecycleBinDeleter
    {
        public bool DeleteFileCalled { get; private set; }

        public bool DeleteDirectoryCalled { get; private set; }

        public void DeleteFile(string path)
        {
            DeleteFileCalled = true;
        }

        public void DeleteDirectory(string path)
        {
            DeleteDirectoryCalled = true;
        }
    }
}
