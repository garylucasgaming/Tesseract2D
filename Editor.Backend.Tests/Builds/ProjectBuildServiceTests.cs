using Editor.Backend.Builds;
using Editor.Backend.Content;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the Build tool service: DesktopGL is the only accepted
/// target, packaging reuses the editor content build and a single dotnet publish,
/// and expected failures return a readable DTO instead of throwing.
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
    public void DesktopGlIsTheOnlyAcceptedTarget()
    {
        var target = Assert.Single(BuildTargets.All);

        Assert.Equal(BuildTargets.DesktopGl, target.Id);
        Assert.Equal(BuildTargets.DesktopPlatform, target.ProjectPlatform);
        Assert.Same(target, BuildTargets.Find("DESKTOPGL"));
        Assert.Null(BuildTargets.Find("web"));
    }

    [Fact]
    public void ListTargetsReportsManifestAvailability()
    {
        var service = CreateService(out _, out _);

        var available = Assert.Single(service.ListTargets(new[] { "Desktop" }).Targets);
        Assert.True(available.Available);
        Assert.Null(available.UnavailableReason);

        var missing = Assert.Single(service.ListTargets(new[] { "Web" }).Targets);
        Assert.False(missing.Available);
        Assert.Contains("Desktop", missing.UnavailableReason, StringComparison.Ordinal);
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

    private ProjectBuildService CreateService(
        out FakeContentBuildService content,
        out FakeProcessRunner runner)
    {
        content = new FakeContentBuildService();
        runner = new FakeProcessRunner();
        return new ProjectBuildService(content, runner);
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
        File.WriteAllText(path, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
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

    private sealed class FakeProcessRunner : IBuildProcessRunner
    {
        public List<Invocation> Invocations { get; } = new();

        public BuildProcessResult Result { get; set; } = new(0, string.Empty);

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

            if (Result.ExitCode == 0)
            {
                var output = ExtractOutputDirectory(arguments);
                if (output is not null)
                {
                    Directory.CreateDirectory(output);
                    File.WriteAllText(
                        Path.Combine(output, "Demo.Desktop.exe"),
                        "fake");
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
