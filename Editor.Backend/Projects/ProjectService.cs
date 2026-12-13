using System.Reflection;
using Editor.Backend.Builds;
using Editor.Backend.Settings;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;

namespace Editor.Backend.Projects;

/// <summary>
/// Project lifecycle operations exposed to the React launcher. All returned data is
/// DTO-only; no <see cref="ProjectManifest"/> instance leaves the backend.
/// </summary>
public sealed class ProjectService
{
    private readonly UserSettingsService _settings;
    private readonly IRecycleBinDeleter _recycleBin;
    private DateTimeOffset _lastRecentTimestamp = DateTimeOffset.MinValue;

    public ProjectService(UserSettingsService settings, IRecycleBinDeleter recycleBin)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _recycleBin = recycleBin ?? throw new ArgumentNullException(nameof(recycleBin));
    }

    public async Task<ProjectInfoDto> OpenAsync(string projectRoot)
    {
        var root = ValidateProjectRoot(projectRoot);
        var manifestPath = ProjectLayout.GetManifestPath(root);
        if (!File.Exists(manifestPath))
        {
            throw new InvalidOperationException(
                $"Project manifest not found at '{manifestPath}'. '{root}' is not a Tesseract2D project.");
        }

        var manifest = ProjectManifestSerializer.Load(manifestPath);
        var startupScenePath = ProjectLayout.GetStartupScenePath(root, manifest);
        var info = new ProjectInfoDto(
            root,
            manifest.ProjectName,
            ResolveEngineVersion(manifest),
            manifest.Version.ToString(),
            startupScenePath,
            manifest.RegisteredScenes.ToList(),
            manifest.TargetPlatforms.ToList());

        await _settings.TouchRecentProjectAsync(new RecentProjectDto(
            info.Name,
            root,
            NextRecentTimestamp(),
            info.TargetPlatforms)).ConfigureAwait(false);

        return info;
    }

    public async Task<ProjectInfoDto> CreateAsync(
        string parentDirectory,
        string projectName,
        IReadOnlyList<string>? targetPlatforms = null)
    {
        ValidateProjectName(projectName);
        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            throw new ArgumentException("A parent directory is required.", nameof(parentDirectory));
        }

        var parent = Path.GetFullPath(parentDirectory);
        if (!Directory.Exists(parent))
        {
            throw new DirectoryNotFoundException($"Parent directory not found: '{parent}'.");
        }

        var projectRoot = Path.Combine(parent, projectName);
        if (Directory.Exists(projectRoot) || File.Exists(projectRoot))
        {
            throw new InvalidOperationException($"A project already exists at '{projectRoot}'.");
        }

        var platforms = NormalizeTargetPlatforms(targetPlatforms);
        ProjectDirectoryFactory.CreateNewProject(parent, projectName, platforms);

        // The project-owned solution and gameplay/Desktop projects are what the game
        // builds from; the folder layout alone is not a buildable project.
        try
        {
            SolutionGenerator.GenerateUserSolution(projectRoot, projectName, platforms);
        }
        catch(Exception ex)
        {
            Log.Error($"[ProjectService] Solution generation failed for '{projectName}': {ex.GetType().Name}: {ex.Message}");
        }

        return await OpenAsync(projectRoot).ConfigureAwait(false);
    }

    /// <summary>
    /// Validates and canonicalizes the selected build targets for a new project.
    /// Accepts build-target ids ("desktopgl") and platform spellings ("Desktop")
    /// — see BuildTargets.TryNormalizePlatform — and rejects anything else so the
    /// manifest only ever stores canonical platform ids.
    /// </summary>
    private static List<string> NormalizeTargetPlatforms(IReadOnlyList<string>? targetPlatforms)
    {
        if (targetPlatforms is null || targetPlatforms.Count == 0)
        {
            return new List<string> { BuildTargets.DesktopPlatform };
        }

        var platforms = new List<string>();
        foreach (var target in targetPlatforms)
        {
            if (!BuildTargets.TryNormalizePlatform(target, out var platform))
            {
                throw new ArgumentException(
                    $"Unknown build target '{target}'. Accepted targets: {string.Join(", ", BuildTargets.ProjectPlatforms)} (or their build target ids).");
            }

            if (!platforms.Contains(platform))
            {
                platforms.Add(platform);
            }
        }

        return platforms;
    }

    public async Task DeleteToRecycleBinAsync(string projectRoot)
    {
        var root = ValidateProjectRoot(projectRoot);
        var manifestPath = ProjectLayout.GetManifestPath(root);
        if (!File.Exists(manifestPath))
        {
            throw new InvalidOperationException(
                $"Project manifest not found at '{manifestPath}'. '{root}' is not a Tesseract2D project.");
        }

        _recycleBin.DeleteDirectory(root);

        var settings = await _settings.LoadAsync().ConfigureAwait(false);
        var remaining = settings.RecentProjects
            .Where(project => !string.Equals(project.Path, root, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (remaining.Count == settings.RecentProjects.Count)
        {
            return;
        }

        settings.RecentProjects = remaining;
        await _settings.SaveAsync(settings).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RecentProjectDto>> GetRecentAsync()
    {
        var settings = await _settings.LoadAsync().ConfigureAwait(false);
        return settings.RecentProjects.ToList();
    }

    private DateTimeOffset NextRecentTimestamp()
    {
        var now = DateTimeOffset.UtcNow;
        if (now <= _lastRecentTimestamp)
        {
            now = _lastRecentTimestamp.AddTicks(1);
        }

        _lastRecentTimestamp = now;
        return now;
    }

    private static string ValidateProjectRoot(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            throw new ArgumentException("A project root path is required.", nameof(projectRoot));
        }

        return Path.GetFullPath(projectRoot);
    }

    private static void ValidateProjectName(string projectName)
    {
        if (string.IsNullOrWhiteSpace(projectName))
        {
            throw new ArgumentException("A project name is required.", nameof(projectName));
        }

        if (projectName is "." or "..")
        {
            throw new ArgumentException(
                "Project name must not be a relative path segment.",
                nameof(projectName));
        }

        var separators = new[]
        {
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar,
            Path.VolumeSeparatorChar,
        };
        if (projectName.IndexOfAny(separators) >= 0)
        {
            throw new ArgumentException(
                "Project name must not contain path separators.",
                nameof(projectName));
        }

        if (projectName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException(
                "Project name contains invalid characters.",
                nameof(projectName));
        }
    }

    private static string ResolveEngineVersion(ProjectManifest manifest)
    {
        var informational = typeof(ProjectManifest).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (string.IsNullOrWhiteSpace(informational))
        {
            return manifest.EngineVersion;
        }

        var buildMetadataIndex = informational.IndexOf('+');
        return buildMetadataIndex >= 0
            ? informational[..buildMetadataIndex]
            : informational;
    }
}
