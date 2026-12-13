using System.Diagnostics;
using Editor.Backend.Content;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;

namespace Editor.Backend.Builds;

public sealed record BuildProcessResult(int ExitCode, string Output);

/// <summary>
/// Runs one external packaging process. Abstracted so tests can assert the exact
/// dotnet publish invocation without launching a real build.
/// </summary>
public interface IBuildProcessRunner
{
    Task<BuildProcessResult> RunAsync(
        string fileName,
        string arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default);
}

public sealed class DotnetBuildProcessRunner : IBuildProcessRunner
{
    public async Task<BuildProcessResult> RunAsync(
        string fileName,
        string arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        var output = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\nERRORS:\n{stderr}";
        return new BuildProcessResult(process.ExitCode, output);
    }
}

public interface IProjectBuildService
{
    /// <summary>
    /// Targets available to the open project, derived from its manifest platforms.
    /// </summary>
    BuildTargetListDto ListTargets(IReadOnlyList<string> projectPlatforms);

    /// <summary>
    /// Builds content through the shared editor content service, then publishes the
    /// generated Desktop project into <c>Build/&lt;target&gt;</c>. Never throws for an
    /// expected packaging failure; the DTO carries the log tail and a message.
    /// <paramref name="progress"/> receives the coarse stage name as each stage
    /// starts ("content", then "publish") so build jobs can relay it; the
    /// synchronous <c>build.run</c> path passes nothing.
    /// </summary>
    Task<ProjectBuildResultDto> BuildAsync(
        string projectRoot,
        string projectName,
        IReadOnlyList<string> projectPlatforms,
        string targetId,
        CancellationToken cancellationToken = default,
        Action<string>? progress = null);
}

public sealed class ProjectBuildService : IProjectBuildService
{
    private const int OutputLogLimit = 12000;

    private readonly IContentBuildService _contentBuild;
    private readonly IBuildProcessRunner _processRunner;

    public ProjectBuildService(IContentBuildService? contentBuild = null, IBuildProcessRunner? processRunner = null)
    {
        _contentBuild = contentBuild ?? new EditorContentBuildService();
        _processRunner = processRunner ?? new DotnetBuildProcessRunner();
    }

    public BuildTargetListDto ListTargets(IReadOnlyList<string> projectPlatforms)
    {
        ArgumentNullException.ThrowIfNull(projectPlatforms);

        return new BuildTargetListDto(BuildTargets.All.Select(target =>
        {
            var available = projectPlatforms.Contains(target.ProjectPlatform, StringComparer.OrdinalIgnoreCase);
            return new BuildTargetStatusDto(
                target.Id,
                target.Title,
                target.Description,
                available,
                available
                    ? null
                    : $"The project manifest does not include the {target.ProjectPlatform} platform.");
        }).ToArray());
    }

    public async Task<ProjectBuildResultDto> BuildAsync(
        string projectRoot,
        string projectName,
        IReadOnlyList<string> projectPlatforms,
        string targetId,
        CancellationToken cancellationToken = default,
        Action<string>? progress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectName);
        ArgumentNullException.ThrowIfNull(projectPlatforms);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);

        var target = BuildTargets.Find(targetId)
            ?? throw new InvalidOperationException($"Unknown build target '{targetId}'.");
        var outputDirectory = GetOutputDirectory(projectRoot, target.Id);

        if (!projectPlatforms.Contains(target.ProjectPlatform, StringComparer.OrdinalIgnoreCase))
        {
            return Failure(
                target,
                outputDirectory,
                string.Empty,
                $"The project manifest does not include the {target.ProjectPlatform} platform.");
        }

        var csprojPath = ProjectPaths.GetDesktopProjectPath(projectRoot, projectName);
        if (!File.Exists(csprojPath))
        {
            // Legacy projects created before the Desktop host layout ship only
            // Source/<Name>.Gameplay; self-heal by generating the missing Desktop
            // project instead of failing the build.
            try
            {
                csprojPath = SolutionGenerator.EnsureDesktopProject(projectRoot, projectName);
                Log.Info($"[Build] Generated missing {projectName}.Desktop project for packaging.");
            }
            catch (Exception ex)
            {
                var gameplayCsprojPath = ProjectPaths.GetGameplayProjectPath(projectRoot, projectName);
                var failureMessage = File.Exists(gameplayCsprojPath)
                    ? $"The Desktop project is missing and could not be generated: {ex.Message}"
                    : $"The project looks incomplete: Source/{projectName}.Desktop and {gameplayCsprojPath} are both missing. Recreate the project from the launcher.";

                return Failure(target, outputDirectory, string.Empty, failureMessage);
            }
        }

        // Reuse the editor's canonical content build so the package ships current
        // content. The service logs failures instead of throwing.
        progress?.Invoke("content");
        await _contentBuild.BuildAsync(projectRoot, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (Directory.Exists(outputDirectory))
                Directory.Delete(outputDirectory, recursive: true);
            Directory.CreateDirectory(outputDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure(
                target,
                outputDirectory,
                string.Empty,
                $"Could not prepare the output directory: {ex.Message}");
        }

        var arguments = $"publish \"{csprojPath}\" -c Release --nologo -v minimal -o \"{outputDirectory}\"";
        progress?.Invoke("publish");
        BuildProcessResult result;
        try
        {
            result = await _processRunner
                .RunAsync("dotnet", arguments, Path.GetDirectoryName(csprojPath)!, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failure(target, outputDirectory, string.Empty, $"dotnet publish could not start: {ex.Message}");
        }

        var executablePath = Path.Combine(outputDirectory, $"{projectName}.Desktop.exe");
        var success = result.ExitCode == 0 && File.Exists(executablePath);
        var message = success
            ? $"Built {target.Title} package."
            : result.ExitCode == 0
                ? $"dotnet publish finished but {Path.GetFileName(executablePath)} was not produced."
                : $"dotnet publish failed with exit code {result.ExitCode}.";

        return new ProjectBuildResultDto(
            target.Id,
            target.Title,
            success,
            outputDirectory,
            executablePath,
            message,
            Tail(result.Output, OutputLogLimit));
    }

    /// <summary>
    /// Package output for a target. Kept here so the Build tool and any future
    /// launcher read the same layout.
    /// </summary>
    public static string GetOutputDirectory(string projectRoot, string targetId)
        => Path.Combine(projectRoot, "Build", targetId);

    private static ProjectBuildResultDto Failure(
        BuildTargetDto target,
        string outputDirectory,
        string outputLog,
        string message)
        => new(
            target.Id,
            target.Title,
            false,
            outputDirectory,
            string.Empty,
            message,
            outputLog);

    private static string Tail(string value, int limit)
        => value.Length <= limit ? value : value[^limit..];
}
