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
    /// Targets available to the open project: the manifest must enable the
    /// target's platform AND the external toolchain (workload, SDK packs) must
    /// be present. Unavailable targets carry a readable reason.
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
    private readonly IBuildToolchainProbe _toolchain;
    private readonly Func<string, string?> _engineProjectLocator;

    public ProjectBuildService(
        IContentBuildService? contentBuild = null,
        IBuildProcessRunner? processRunner = null,
        IBuildToolchainProbe? toolchain = null,
        Func<string, string?>? engineProjectLocator = null)
    {
        _contentBuild = contentBuild ?? new EditorContentBuildService();
        _processRunner = processRunner ?? new DotnetBuildProcessRunner();
        _toolchain = toolchain ?? new DotnetBuildToolchainProbe();
        _engineProjectLocator = engineProjectLocator ?? LocateEngineProject;
    }

    public BuildTargetListDto ListTargets(IReadOnlyList<string> projectPlatforms)
    {
        ArgumentNullException.ThrowIfNull(projectPlatforms);

        return new BuildTargetListDto(BuildTargets.All.Select(target =>
        {
            var platformEnabled = projectPlatforms.Contains(
                target.ProjectPlatform, StringComparer.OrdinalIgnoreCase);
            if (!platformEnabled)
            {
                return new BuildTargetStatusDto(
                    target.Id,
                    target.Title,
                    target.Description,
                    false,
                    $"The project manifest does not include the {target.ProjectPlatform} platform.");
            }

            var toolchainReason = _toolchain.GetUnavailableReason(target.Id);
            return new BuildTargetStatusDto(
                target.Id,
                target.Title,
                target.Description,
                toolchainReason is null,
                toolchainReason);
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

        var toolchainReason = _toolchain.GetUnavailableReason(target.Id);
        if (toolchainReason is not null)
        {
            return Failure(target, outputDirectory, string.Empty, toolchainReason);
        }

        if (string.Equals(target.Id, BuildTargets.Web, StringComparison.OrdinalIgnoreCase))
        {
            // Mandatory global properties: the multi-TFM Engine.Core reference
            // binding only engages when EnableKniWeb/KniWebTfm reach the
            // top-level command — a plain publish fails by design with the
            // self-explanatory _EnsureKniWebChain error.
            return await BuildHostTargetAsync(
                target,
                projectRoot,
                outputDirectory,
                Path.Combine("Engine.Web", "Engine.Web.csproj"),
                "-p:EnableKniWeb=true -p:KniWebTfm=net8.0-browser",
                FindWebIndex,
                "index.html",
                FlattenWwwRoot,
                cancellationToken,
                progress).ConfigureAwait(false);
        }

        if (string.Equals(target.Id, BuildTargets.Android, StringComparison.OrdinalIgnoreCase))
        {
            // Canonical band (net8.0-android) — Engine.Android defaults KniAndroidTfm
            // to it; the net11-band fallback is a documented manual route, never
            // set by the editor. The workload probe above already rejected
            // machines whose net8-band packs are missing (NETSDK1147).
            return await BuildHostTargetAsync(
                target,
                projectRoot,
                outputDirectory,
                Path.Combine("Engine.Android", "Engine.Android.csproj"),
                "-p:EnableKniAndroid=true",
                FindApk,
                "an APK",
                postPublish: null,
                cancellationToken,
                progress).ConfigureAwait(false);
        }

        return await BuildDesktopTargetAsync(
            target,
            projectRoot,
            projectName,
            outputDirectory,
            cancellationToken,
            progress).ConfigureAwait(false);
    }

    /// <summary>
    /// DesktopGL packaging: the generated Desktop project published in place.
    /// Kept verbatim from the pre-multi-target flow (self-heal included).
    /// </summary>
    private async Task<ProjectBuildResultDto> BuildDesktopTargetAsync(
        BuildTargetDto target,
        string projectRoot,
        string projectName,
        string outputDirectory,
        CancellationToken cancellationToken,
        Action<string>? progress)
    {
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
    /// Engine-host targets (web/android): publish the engine host project from the
    /// checkout (it is not part of the user project), then verify the target's
    /// artifact. Mirrors the desktop flow: content build first, clean output dir,
    /// one dotnet publish, artifact check.
    /// </summary>
    private async Task<ProjectBuildResultDto> BuildHostTargetAsync(
        BuildTargetDto target,
        string projectRoot,
        string outputDirectory,
        string engineProjectRelativePath,
        string globalProperties,
        Func<string, string?> artifactLocator,
        string artifactDescription,
        Action<string>? postPublish = null,
        CancellationToken cancellationToken = default,
        Action<string>? progress = null)
    {
        var csprojPath = _engineProjectLocator(engineProjectRelativePath);
        if (csprojPath is null)
        {
            return Failure(
                target,
                outputDirectory,
                string.Empty,
                $"Could not locate '{engineProjectRelativePath}' above the editor install (walked up to the checkout root). The '{target.Title}' host ships with the engine checkout.");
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

        var arguments = $"publish \"{csprojPath}\" -c Release --nologo -v minimal {globalProperties} -o \"{outputDirectory}\"";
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

        // Post-publish normalization (web: flatten the Blazor wwwroot layout)
        // runs before the artifact check so the locator sees the final layout.
        if (result.ExitCode == 0)
        {
            postPublish?.Invoke(outputDirectory);
        }

        var artifactPath = artifactLocator(outputDirectory);
        var success = result.ExitCode == 0 && artifactPath is not null;
        var message = success
            ? $"Built {target.Title} package."
            : result.ExitCode == 0
                ? $"dotnet publish finished but no {artifactDescription} was produced under '{outputDirectory}'."
                : $"dotnet publish failed with exit code {result.ExitCode}.";

        return new ProjectBuildResultDto(
            target.Id,
            target.Title,
            success,
            outputDirectory,
            artifactPath ?? string.Empty,
            message,
            Tail(result.Output, OutputLogLimit));
    }

    /// <summary>
    /// What build.reveal points File Explorer at, per target. Desktop selects the
    /// packaged exe when it exists (opening the folder otherwise); web and
    /// android always reveal the package folder — index.html needs an HTTP
    /// static server (file:// cannot run wasm) and the APK is picked from the
    /// folder by the user. Kept next to the packaging flow so the Build tool and
    /// any future launcher agree on the layout.
    /// </summary>
    public static (string RevealPath, string? SelectPath, bool ArtifactFound) GetRevealTarget(
        string projectRoot,
        string projectName,
        string targetId)
    {
        var outputDirectory = GetOutputDirectory(projectRoot, targetId);
        if (string.Equals(targetId, BuildTargets.Web, StringComparison.OrdinalIgnoreCase))
        {
            return (outputDirectory, null, FindWebIndex(outputDirectory) is not null);
        }

        if (string.Equals(targetId, BuildTargets.Android, StringComparison.OrdinalIgnoreCase))
        {
            return (outputDirectory, null, FindApk(outputDirectory) is not null);
        }

        var executablePath = Path.Combine(outputDirectory, $"{projectName}.Desktop.exe");
        return File.Exists(executablePath)
            ? (executablePath, executablePath, true)
            : (outputDirectory, null, false);
    }

    /// <summary>
    /// Package output for a target. Kept here so the Build tool and any future
    /// launcher read the same layout.
    /// </summary>
    public static string GetOutputDirectory(string projectRoot, string targetId)
        => Path.Combine(projectRoot, "Build", targetId);

    private static string? FindApk(string outputDirectory)
    {
        if (!Directory.Exists(outputDirectory))
        {
            return null;
        }

        return Directory
            .EnumerateFiles(outputDirectory, "*.apk", SearchOption.TopDirectoryOnly)
            .FirstOrDefault();
    }

    private static string? FindWebIndex(string outputDirectory)
    {
        var index = Path.Combine(outputDirectory, "index.html");
        if (File.Exists(index))
        {
            return index;
        }

        var wwwRootIndex = Path.Combine(outputDirectory, "wwwroot", "index.html");
        return File.Exists(wwwRootIndex) ? wwwRootIndex : null;
    }

    /// <summary>
    /// The Blazor WASM publish emits the servable site under <c>wwwroot</c> next
    /// to a web.config. Flatten it so <c>Build/web</c> itself is the site root a
    /// static HTTP server can serve directly. Best effort: if the move collides
    /// (or the layout is already flat), the publish output is kept as-is and the
    /// artifact locator still finds the index under <c>wwwroot</c>.
    /// </summary>
    private static void FlattenWwwRoot(string outputDirectory)
    {
        var wwwRoot = Path.Combine(outputDirectory, "wwwroot");
        if (!File.Exists(Path.Combine(wwwRoot, "index.html")))
        {
            return;
        }

        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(wwwRoot))
            {
                var destination = Path.Combine(outputDirectory, Path.GetFileName(entry));
                if (Directory.Exists(entry))
                {
                    Directory.Move(entry, destination);
                }
                else
                {
                    File.Move(entry, destination);
                }
            }

            Directory.Delete(wwwRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave the wwwroot layout in place; FindWebIndex still resolves it.
        }
    }

    /// <summary>
    /// Walks up from the host's base directory to the checkout root (the same
    /// convention TestRunnerService and ProjectFileCommands use) and returns the
    /// engine project file at <paramref name="relativePath"/>, or null.
    /// </summary>
    private static string? LocateEngineProject(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tesseract2D.sln")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
        {
            return null;
        }

        var projectPath = Path.Combine(directory.FullName, relativePath);
        return File.Exists(projectPath) ? projectPath : null;
    }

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
