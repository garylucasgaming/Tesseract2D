using Editor.Backend.Builds;
using Editor.Backend.Commands;
using Editor.Backend.Content;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Serialization;
using System.Text.Json;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the Build tool service: the canonical target list
/// (desktopgl/android/web) drives packaging, per-target dotnet publish reuses
/// the editor content build, and expected failures return a readable DTO
/// instead of throwing.
/// </summary>
public sealed class ProjectBuildServiceTests : IDisposable
{
    private const string ProjectName = "Demo";

    private readonly string _root;

    public ProjectBuildServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-build-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void CanonicalTargetListCarriesDesktopAndroidAndWeb()
    {
        Assert.Equal(
            new[] { "desktopgl", "android", "web" },
            BuildTargets.All.Select(target => target.Id).ToArray());

        var desktop = BuildTargets.All[0];
        Assert.Equal((BuildTargets.DesktopGl, "DesktopGL", BuildTargets.DesktopPlatform), (desktop.Id, desktop.Title, desktop.ProjectPlatform));
        var android = BuildTargets.All[1];
        Assert.Equal((BuildTargets.Android, BuildTargets.AndroidPlatform, BuildTargets.AndroidPlatform), (android.Id, android.Title, android.ProjectPlatform));
        var web = BuildTargets.All[2];
        Assert.Equal((BuildTargets.Web, BuildTargets.WebPlatform, BuildTargets.WebPlatform), (web.Id, web.Title, web.ProjectPlatform));

        Assert.Same(desktop, BuildTargets.Find("DESKTOPGL"));
        Assert.Same(android, BuildTargets.Find("Android"));
        Assert.Same(web, BuildTargets.Find("web"));
        Assert.Null(BuildTargets.Find("ios"));
    }

    [Theory]
    [InlineData("desktopgl", "Desktop")]
    [InlineData("desktop", "Desktop")]
    [InlineData("DESKTOPGL", "Desktop")]
    [InlineData("android", "Android")]
    [InlineData("web", "Web")]
    [InlineData("  Web  ", "Web")]
    public void TryNormalizePlatformAcceptsIdsAndSpellings(string value, string expected)
    {
        Assert.True(BuildTargets.TryNormalizePlatform(value, out var platform));
        Assert.Equal(expected, platform);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Node")]
    [InlineData("linux")]
    [InlineData("ios")]
    public void TryNormalizePlatformRejectsUnknownValues(string? value)
    {
        Assert.False(BuildTargets.TryNormalizePlatform(value, out var platform));
        Assert.Equal(string.Empty, platform);
    }

    [Fact]
    public void ListTargetsRequiresPlatformAndToolchain()
    {
        var probe = new FakeProbe { AndroidReason = "the .NET Android workload is missing" };
        var service = CreateService(out _, out _, probe);

        // Desktop enabled + no toolchain requirement.
        var desktop = service.ListTargets(new[] { "Desktop" }).Targets.Single(target => target.Id == BuildTargets.DesktopGl);
        Assert.True(desktop.Available);
        Assert.Null(desktop.UnavailableReason);

        // Web enabled: no extra workload is needed, so platform alone decides.
        var web = service.ListTargets(new[] { "Web" }).Targets.Single(target => target.Id == BuildTargets.Web);
        Assert.True(web.Available);
        Assert.Null(web.UnavailableReason);

        // Android enabled but toolchain missing: probe reason wins.
        var android = service.ListTargets(new[] { "Android" }).Targets.Single(target => target.Id == BuildTargets.Android);
        Assert.False(android.Available);
        Assert.Equal("the .NET Android workload is missing", android.UnavailableReason);

        // Platform not in the manifest keeps the manifest reason.
        var webMissing = service.ListTargets(new[] { "Desktop" }).Targets.Single(target => target.Id == BuildTargets.Web);
        Assert.False(webMissing.Available);
        Assert.Contains("Web", webMissing.UnavailableReason, StringComparison.Ordinal);
    }

    [Fact]
    public void ListTargetsWithoutProjectReturnsCatalogDecidedByToolchainProbe()
    {
        var probe = new FakeProbe { AndroidReason = "the .NET Android workload is missing" };
        var service = CreateService(out _, out _, probe);

        var catalog = service.ListTargets();

        Assert.Equal(
            new[] { BuildTargets.DesktopGl, BuildTargets.Android, BuildTargets.Web },
            catalog.Targets.Select(target => target.Id).ToArray());
        var desktop = catalog.Targets.Single(target => target.Id == BuildTargets.DesktopGl);
        Assert.True(desktop.Available);
        Assert.Null(desktop.UnavailableReason);
        var android = catalog.Targets.Single(target => target.Id == BuildTargets.Android);
        Assert.False(android.Available);
        Assert.Equal("the .NET Android workload is missing", android.UnavailableReason);
        // Catalog mode has no manifest filter: nothing carries a manifest reason.
        Assert.All(catalog.Targets, target =>
            Assert.DoesNotContain("manifest", target.UnavailableReason ?? string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task BuildTargetsListCommandWorksWithNoProjectOpen()
    {
        // The launcher's Create Project panel runs build.targets.list before any
        // project exists; the command must return the full catalog instead of
        // throwing "No project is open."
        var probe = new FakeProbe { AndroidReason = "the .NET Android workload is missing" };
        var service = CreateService(out _, out _, probe);
        var bareSession = new EditorSceneSession(
            new UserSettingsService(Path.Combine(_root, "no-project-settings.json")));
        var eventBus = new EventBus();
        var catalog = new CommandCatalog();
        BuildCommands.Register(catalog, bareSession, service, eventBus);
        var dispatcher = new CommandDispatcher(
            catalog, eventBus, new DirtyState(eventBus), new UndoStack());

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "build.targets.list",
            JsonSerializer.SerializeToElement(new { })));

        Assert.True(result.Success, result.Message ?? "dispatch failed");
        var targets = result.Output.GetProperty("targets");
        Assert.Equal(3, targets.GetArrayLength());
        var byId = targets.EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("id").GetString()!);
        Assert.True(byId[BuildTargets.DesktopGl].GetProperty("available").GetBoolean());
        var android = byId[BuildTargets.Android];
        Assert.False(android.GetProperty("available").GetBoolean());
        Assert.Equal(
            "the .NET Android workload is missing",
            android.GetProperty("unavailableReason").GetString());
    }

    [Fact]
    public async Task BuildRunsContentBuildThenPublishesIntoBuildFolder()
    {
        WriteDesktopProject();
        var service = CreateService(out var content, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Desktop" }, BuildTargets.DesktopGl);

        Assert.True(result.Success);
        Assert.Equal(1, content.Calls);
        var invocation = Assert.Single(runner.Invocations);
        Assert.Equal("dotnet", invocation.FileName);
        Assert.Equal(Path.GetDirectoryName(GetDesktopProjectPath())!, invocation.WorkingDirectory);
        Assert.Contains("publish", invocation.Arguments, StringComparison.Ordinal);
        Assert.Contains("-c Release", invocation.Arguments, StringComparison.Ordinal);
        Assert.Contains(GetDesktopProjectPath(), invocation.Arguments, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_root, "Build", "desktopgl"), invocation.Arguments, StringComparison.Ordinal);
        Assert.Equal(Path.Combine(_root, "Build", "desktopgl", $"{ProjectName}.Desktop.exe"), result.ExecutablePath);
        Assert.True(File.Exists(result.ExecutablePath));
        Assert.Empty(result.OutputLog);
    }

    [Fact]
    public async Task BuildWithoutDesktopPlatformNeverPublishes()
    {
        var service = CreateService(out var content, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Web" }, BuildTargets.DesktopGl);

        Assert.False(result.Success);
        Assert.Contains("Desktop", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, content.Calls);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task BuildWithoutGeneratedDesktopProjectRepairsItAndPublishes()
    {
        WriteGameplayProject();
        var service = CreateService(out var content, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Desktop" }, BuildTargets.DesktopGl);

        Assert.True(result.Success);
        Assert.Equal(1, content.Calls);
        var invocation = Assert.Single(runner.Invocations);
        Assert.Contains(GetDesktopProjectPath(), invocation.Arguments, StringComparison.Ordinal);
        Assert.True(File.Exists(GetDesktopProjectPath()));
        var generatedCsproj = File.ReadAllText(GetDesktopProjectPath());
        Assert.Contains($"{ProjectName}.Gameplay.csproj", generatedCsproj, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(GetDesktopProjectPath())!, "Program.cs")));
        Assert.True(File.Exists(result.ExecutablePath));
    }

    [Fact]
    public async Task BuildWithoutAnyProjectsReportsIncompleteProject()
    {
        var service = CreateService(out var content, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Desktop" }, BuildTargets.DesktopGl);

        Assert.False(result.Success);
        Assert.Contains("looks incomplete", result.Message, StringComparison.Ordinal);
        Assert.Contains(
            Path.Combine("Source", $"{ProjectName}.Gameplay", $"{ProjectName}.Gameplay.csproj"),
            result.Message,
            StringComparison.Ordinal);
        Assert.Contains("Recreate the project", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, content.Calls);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task BuildReportsDotnetFailureWithOutputLog()
    {
        WriteDesktopProject();
        var service = CreateService(out _, out var runner);
        runner.Result = new BuildProcessResult(1, "error CS0103: name does not exist");

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Desktop" }, BuildTargets.DesktopGl);

        Assert.False(result.Success);
        Assert.Contains("exit code 1", result.Message, StringComparison.Ordinal);
        Assert.Contains("error CS0103", result.OutputLog, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildCleansStaleOutputBeforePublishing()
    {
        WriteDesktopProject();
        var stale = Path.Combine(_root, "Build", "desktopgl", "stale.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        await File.WriteAllTextAsync(stale, "old");

        var service = CreateService(out _, out var runner);
        runner.OnRun = () => runner.SawStaleFile = File.Exists(stale);

        await service.BuildAsync(_root, ProjectName, new[] { "Desktop" }, BuildTargets.DesktopGl);

        Assert.False(runner.SawStaleFile);
    }

    [Fact]
    public async Task BuildReportsContentThenPublishStagesToProgress()
    {
        WriteDesktopProject();
        var service = CreateService(out _, out _);
        var stages = new List<string>();

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Desktop" }, BuildTargets.DesktopGl,
            progress: stages.Add);

        Assert.True(result.Success);
        // Content is built before the publish stage is announced, so a build job
        // relays truthful coarse milestones ("content", then "publish").
        Assert.Equal(new[] { "content", "publish" }, stages);
    }

    [Fact]
    public async Task BuildWithoutProgressStillBuildsUnchanged()
    {
        WriteDesktopProject();
        var service = CreateService(out var content, out var runner);

        // The synchronous build.run path passes no progress callback; the
        // overload must not change its observable behavior.
        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Desktop" }, BuildTargets.DesktopGl);

        Assert.True(result.Success);
        Assert.Equal(1, content.Calls);
        Assert.Single(runner.Invocations);
    }

    [Fact]
    public async Task BuildWebPublishesEngineWebWithMandatoryKniFlags()
    {
        WriteEngineHostProject("Engine.Web", "Engine.Web.csproj");
        WriteGameplayProject();
        var service = CreateService(out var content, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Web" }, BuildTargets.Web);

        Assert.True(result.Success);
        Assert.Equal(1, content.Calls);
        var invocation = Assert.Single(runner.Invocations);
        Assert.Equal("dotnet", invocation.FileName);
        Assert.Equal(Path.Combine(_root, "Engine.Web"), invocation.WorkingDirectory);
        Assert.Contains($"publish \"{Path.Combine(_root, "Engine.Web", "Engine.Web.csproj")}\"", invocation.Arguments, StringComparison.Ordinal);
        Assert.Contains("-c Release", invocation.Arguments, StringComparison.Ordinal);
        Assert.Contains("-p:EnableKniWeb=true -p:KniWebTfm=net8.0-browser", invocation.Arguments, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_root, "Build", "web"), invocation.Arguments, StringComparison.Ordinal);
        Assert.Equal(Path.Combine(_root, "Build", "web", "index.html"), result.ExecutablePath);
        Assert.True(File.Exists(result.ExecutablePath));
    }

    [Fact]
    public async Task BuildAndroidPublishesEngineAndroidWithCanonicalBandFlags()
    {
        WriteEngineHostProject("Engine.Android", "Engine.Android.csproj");
        var service = CreateService(out var content, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Android" }, BuildTargets.Android);

        Assert.True(result.Success);
        Assert.Equal(1, content.Calls);
        var invocation = Assert.Single(runner.Invocations);
        Assert.Equal(Path.Combine(_root, "Engine.Android"), invocation.WorkingDirectory);
        Assert.Contains($"publish \"{Path.Combine(_root, "Engine.Android", "Engine.Android.csproj")}\"", invocation.Arguments, StringComparison.Ordinal);
        Assert.Contains("-p:EnableKniAndroid=true", invocation.Arguments, StringComparison.Ordinal);
        // The canonical band comes from Engine.Android's default KniAndroidTfm;
        // the editor never sets the net11-band fallback override.
        Assert.DoesNotContain("KniAndroidTfm", invocation.Arguments, StringComparison.Ordinal);
        Assert.Contains(Path.Combine(_root, "Build", "android"), invocation.Arguments, StringComparison.Ordinal);
        Assert.Equal(Path.Combine(_root, "Build", "android", "Demo-Signed.apk"), result.ExecutablePath);
        Assert.True(File.Exists(result.ExecutablePath));
    }

    [Fact]
    public async Task BuildWithoutHostPlatformNeverPublishes()
    {
        var service = CreateService(out var content, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Desktop" }, BuildTargets.Web);

        Assert.False(result.Success);
        Assert.Contains("Web", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, content.Calls);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task BuildAndroidFailsReadablyWhenWorkloadIsMissing()
    {
        var probe = new FakeProbe { AndroidReason = "android packs for the net8.0 band are missing" };
        var service = CreateService(out var content, out var runner, probe);
        WriteEngineHostProject("Engine.Android", "Engine.Android.csproj");

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Android" }, BuildTargets.Android);

        Assert.False(result.Success);
        Assert.Contains("android packs for the net8.0 band are missing", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, content.Calls);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task BuildReportsMissingEngineHostProject()
    {
        WriteGameplayProject();
        var service = CreateService(out var content, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Web" }, BuildTargets.Web);

        Assert.False(result.Success);
        Assert.Contains("Could not locate 'Engine.Web\\Engine.Web.csproj'", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, content.Calls);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public async Task BuildWebReportsPublishWithoutArtifact()
    {
        WriteEngineHostProject("Engine.Web", "Engine.Web.csproj");
        WriteGameplayProject();
        var service = CreateService(out _, out var runner);
        runner.Result = new BuildProcessResult(0, "publish ok");
        runner.WriteArtifacts = false;

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Web" }, BuildTargets.Web);

        Assert.False(result.Success);
        Assert.Contains("no index.html was produced", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildDesktopPackageCarriesProjectContent()
    {
        WriteDesktopProject();
        WriteProjectContent();
        var service = CreateService(out var content, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Desktop" }, BuildTargets.DesktopGl);

        Assert.True(result.Success);
        Assert.Equal(1, content.Calls);

        // Self-containment: manifest, raw assets, and built XNBs ride inside the
        // package folder; pipeline obj intermediates do not.
        var package = Path.Combine(_root, "Build", "desktopgl");
        Assert.True(File.Exists(Path.Combine(package, "Content", "ProjectManifest.db")));
        Assert.True(File.Exists(Path.Combine(package, "Content", "Assets", "Scenes", "Main.scene")));
        Assert.True(File.Exists(Path.Combine(package, "Content", "Bin", "Content", "Assets", "Textures", "guy.xnb")));
        Assert.False(Directory.Exists(Path.Combine(package, "Content", "Assets", "Scenes", "obj")));
        Assert.Contains("self-contained", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildDesktopPackageWarnsWhenContentBuildProducesNothing()
    {
        WriteDesktopProject();
        var service = CreateService(out _, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Desktop" }, BuildTargets.DesktopGl);

        Assert.True(result.Success);
        Assert.Contains("content build produced no assets", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildWebPackageCompilesUserGameplayAndEmbedsProjectBundle()
    {
        WriteEngineHostProject("Engine.Web", "Engine.Web.csproj");
        WriteGameplayProject();
        WriteProjectContent();
        var service = CreateService(out _, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Web" }, BuildTargets.Web);

        Assert.True(result.Success);
        var invocation = Assert.Single(runner.Invocations);
        // The wasm app compiles the USER gameplay project, not just Engine.Gameplay.
        Assert.Contains(
            $"-p:GameplayProject=\"{Path.Combine(_root, "Source", $"{ProjectName}.Gameplay", $"{ProjectName}.Gameplay.csproj")}\"",
            invocation.Arguments,
            StringComparison.Ordinal);

        // The demo bundle is replaced by the user project; XNBs overlay content/.
        var site = Path.Combine(_root, "Build", "web");
        Assert.True(File.Exists(Path.Combine(site, "project", "Content", "ProjectManifest.db")));
        Assert.True(File.Exists(Path.Combine(site, "project", "Content", "Assets", "Scenes", "Main.scene")));
        Assert.True(File.Exists(Path.Combine(site, "content", "Assets", "Textures", "guy.xnb")));
        Assert.False(Directory.Exists(Path.Combine(site, "project", "Content", "Bin")));
        Assert.Contains("Serve this folder over HTTP", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildWebPackageWarnsWhenProjectHasNoManifest()
    {
        WriteEngineHostProject("Engine.Web", "Engine.Web.csproj");
        WriteGameplayProject();
        var service = CreateService(out _, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Web" }, BuildTargets.Web);

        Assert.True(result.Success);
        Assert.Contains("no content manifest", result.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_root, "Build", "web", "project")));
        // The gameplay project is mandatory now; the publish always binds it.
        Assert.Contains("GameplayProject", Assert.Single(runner.Invocations).Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildWebFailsReadablyWhenGameplayProjectIsMissing()
    {
        WriteEngineHostProject("Engine.Web", "Engine.Web.csproj");
        var service = CreateService(out var content, out var runner);

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Web" }, BuildTargets.Web);

        // A publish without the GameplayProject reference still SUCCEEDS and
        // ships only the engine sample; it must fail like the desktop target
        // treats an incomplete project instead of dropping the user's scripts.
        Assert.False(result.Success);
        Assert.Contains("looks incomplete", result.Message, StringComparison.Ordinal);
        Assert.Contains("user script types", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, content.Calls);
        Assert.Empty(runner.Invocations);
    }

    [Fact]
    public void EnsureKniRetargetPatchesLegacyGameplayCsprojAndIsIdempotent()
    {
        WriteGameplayProject();
        var gameplayPath = Path.Combine(
            _root, "Source", $"{ProjectName}.Gameplay", $"{ProjectName}.Gameplay.csproj");

        Assert.True(SolutionGenerator.EnsureKniRetarget(gameplayPath));
        var patched = File.ReadAllText(gameplayPath);
        Assert.Contains("KniWebTfm", patched, StringComparison.Ordinal);
        // The static net8.0 TargetFramework stays; the conditional group overrides it.
        Assert.Contains("<TargetFramework>net8.0</TargetFramework>", patched, StringComparison.Ordinal);
        Assert.Contains("</Project>", patched, StringComparison.Ordinal);

        // Second run: already retargeting, no-op.
        Assert.False(SolutionGenerator.EnsureKniRetarget(gameplayPath));
    }

    [Fact]
    public void GeneratedGameplayProjectCarriesKniChainRetarget()
    {
        WriteGameplayProject();
        var gameplayPath = Path.Combine(
            _root, "Source", $"{ProjectName}.Gameplay", $"{ProjectName}.Gameplay.csproj");

        // Self-heal to simulate what the generator would write for new projects,
        // then assert the shape the web publish depends on: a KniWebTfm
        // conditional TargetFramework that overrides the static net8.0.
        Assert.True(SolutionGenerator.EnsureKniRetarget(gameplayPath));
        var patched = File.ReadAllText(gameplayPath);
        Assert.Contains("Condition=\" '$(KniWebTfm)' != '' \">$(KniWebTfm)</TargetFramework>", patched, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BuildWebFlattensTheBlazorWwwRootLayout()
    {
        WriteEngineHostProject("Engine.Web", "Engine.Web.csproj");
        WriteGameplayProject();
        var service = CreateService(out _, out var runner);
        runner.WriteArtifacts = false;
        // Real Blazor WASM publish emits the servable site under wwwroot.
        runner.OnRun = () =>
        {
            var wwwRoot = Path.Combine(_root, "Build", "web", "wwwroot");
            Directory.CreateDirectory(wwwRoot);
            File.WriteAllText(Path.Combine(wwwRoot, "index.html"), "fake");
        };

        var result = await service.BuildAsync(
            _root, ProjectName, new[] { "Web" }, BuildTargets.Web);

        Assert.True(result.Success);
        Assert.Equal(Path.Combine(_root, "Build", "web", "index.html"), result.ExecutablePath);
        Assert.True(File.Exists(result.ExecutablePath));
        Assert.False(Directory.Exists(Path.Combine(_root, "Build", "web", "wwwroot")));
    }

    [Fact]
    public void RevealTargetIsPerTarget()
    {
        var webDirectory = Directory.CreateDirectory(Path.Combine(_root, "Build", "web"));
        var androidDirectory = Directory.CreateDirectory(Path.Combine(_root, "Build", "android"));
        var desktopDirectory = Directory.CreateDirectory(Path.Combine(_root, "Build", "desktopgl"));
        File.WriteAllText(Path.Combine(webDirectory.FullName, "index.html"), "html");
        var apk = Path.Combine(androidDirectory.FullName, "Demo-Signed.apk");
        File.WriteAllText(apk, "apk");
        var exe = Path.Combine(desktopDirectory.FullName, $"{ProjectName}.Desktop.exe");
        File.WriteAllText(exe, "exe");

        var web = ProjectBuildService.GetRevealTarget(_root, ProjectName, BuildTargets.Web);
        Assert.Equal(webDirectory.FullName, web.RevealPath);
        Assert.Null(web.SelectPath);
        Assert.True(web.ArtifactFound);

        var android = ProjectBuildService.GetRevealTarget(_root, ProjectName, BuildTargets.Android);
        Assert.Equal(androidDirectory.FullName, android.RevealPath);
        Assert.Null(android.SelectPath);
        Assert.True(android.ArtifactFound);

        var desktop = ProjectBuildService.GetRevealTarget(_root, ProjectName, BuildTargets.DesktopGl);
        Assert.Equal(exe, desktop.RevealPath);
        Assert.Equal(exe, desktop.SelectPath);
        Assert.True(desktop.ArtifactFound);

        // Missing artifacts still reveal the folder, and desktop loses its select path.
        Directory.Delete(webDirectory.FullName, recursive: true);
        Directory.Delete(androidDirectory.FullName, recursive: true);
        Directory.Delete(desktopDirectory.FullName, recursive: true);

        var empty = ProjectBuildService.GetRevealTarget(_root, ProjectName, BuildTargets.Web);
        Assert.Equal(webDirectory.FullName, empty.RevealPath);
        Assert.False(empty.ArtifactFound);

        var desktopMissing = ProjectBuildService.GetRevealTarget(_root, ProjectName, BuildTargets.DesktopGl);
        Assert.Null(desktopMissing.SelectPath);
        Assert.False(desktopMissing.ArtifactFound);
        Assert.Contains(Path.Combine("Build", "desktopgl"), desktopMissing.RevealPath, StringComparison.Ordinal);
    }

    private ProjectBuildService CreateService(
        out FakeContentBuildService content,
        out FakeProcessRunner runner,
        FakeProbe? probe = null)
    {
        content = new FakeContentBuildService();
        runner = new FakeProcessRunner();
        return new ProjectBuildService(
            content,
            runner,
            probe ?? new FakeProbe(),
            relativePath => File.Exists(Path.Combine(_root, relativePath))
                ? Path.Combine(_root, relativePath)
                : null);
    }

    private void WriteDesktopProject()
    {
        var path = GetDesktopProjectPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
    }

    private void WriteGameplayProject()
    {
        var path = Path.Combine(
            _root, "Source", $"{ProjectName}.Gameplay", $"{ProjectName}.Gameplay.csproj");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Full-form csproj like every generated project (a self-closing <Project />
        // has no </Project> anchor for the KNI retarget self-heal).
        File.WriteAllText(path, "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n  </PropertyGroup>\n</Project>");
    }

    private void WriteEngineHostProject(string folder, string file)
    {
        var path = Path.Combine(_root, folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
    }

    /// <summary>A minimal project content tree: manifest, raw scenes, built XNBs, and a pipeline obj dir to exclude.</summary>
    private void WriteProjectContent()
    {
        WriteFile(Path.Combine(_root, "Content", "ProjectManifest.db"), "{ }");
        WriteFile(Path.Combine(_root, "Content", "GameplayInput.inputactions"), "{ }");
        WriteFile(Path.Combine(_root, "Content", "Assets", "Scenes", "Main.scene"), "scene");
        WriteFile(Path.Combine(_root, "Content", "Assets", "Scenes", "obj", "junk.tmp"), "junk");
        WriteFile(Path.Combine(_root, "Content", "Bin", "Content", "Assets", "Textures", "guy.xnb"), "xnb");
    }

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private string GetDesktopProjectPath()
        => Path.Combine(_root, "Source", $"{ProjectName}.Desktop", $"{ProjectName}.Desktop.csproj");

    private sealed class FakeContentBuildService : IContentBuildService
    {
        public int Calls { get; private set; }

        public Task BuildAsync(string projectRoot, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed record Invocation(string FileName, string Arguments, string WorkingDirectory);

    private sealed class FakeProbe : IBuildToolchainProbe
    {
        public string? AndroidReason { get; set; }

        public string? GetUnavailableReason(string targetId)
            => string.Equals(targetId, BuildTargets.Android, StringComparison.OrdinalIgnoreCase)
                ? AndroidReason
                : null;
    }

    private sealed class FakeProcessRunner : IBuildProcessRunner
    {
        public List<Invocation> Invocations { get; } = new();

        public BuildProcessResult Result { get; set; } = new(0, string.Empty);

        public bool WriteArtifacts { get; set; } = true;

        public Action? OnRun { get; set; }

        public bool SawStaleFile { get; set; }

        public Task<BuildProcessResult> RunAsync(
            string fileName,
            string arguments,
            string workingDirectory,
            CancellationToken cancellationToken = default)
        {
            Invocations.Add(new Invocation(fileName, arguments, workingDirectory));
            OnRun?.Invoke();

            if (Result.ExitCode == 0 && WriteArtifacts)
            {
                var output = ExtractOutputDirectory(arguments);
                if (output is not null)
                {
                    Directory.CreateDirectory(output);
                    if (arguments.Contains("EnableKniWeb", StringComparison.Ordinal))
                    {
                        File.WriteAllText(Path.Combine(output, "index.html"), "fake");
                    }
                    else if (arguments.Contains("EnableKniAndroid", StringComparison.Ordinal))
                    {
                        File.WriteAllText(Path.Combine(output, "Demo-Signed.apk"), "fake");
                    }
                    else
                    {
                        File.WriteAllText(Path.Combine(output, "Demo.Desktop.exe"), "fake");
                    }
                }
            }

            return Task.FromResult(Result);
        }

        private static string? ExtractOutputDirectory(string arguments)
        {
            const string marker = "-o \"";
            var start = arguments.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0)
                return null;
            start += marker.Length;
            var end = arguments.IndexOf('"', start);
            return end < 0 ? null : arguments[start..end];
        }
    }
}
