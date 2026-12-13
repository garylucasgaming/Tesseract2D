namespace Editor.Backend.Builds;

/// <summary>
/// A build target the editor can package for a project. The manifest selects
/// targets through <see cref="BuildTargetDto.ProjectPlatform"/> spellings
/// ("Desktop", "Android", "Web"); <see cref="BuildTargetDto.Id"/> is the
/// command-surface id ("desktopgl", "android", "web") — both are accepted.
/// </summary>
public sealed record BuildTargetDto(
    string Id,
    string Title,
    string ProjectPlatform,
    string Description);

/// <summary>
/// Canonical list of accepted build targets. Adding a platform target here is the
/// single place the Build tool learns about it.
/// </summary>
public static class BuildTargets
{
    public const string DesktopGl = "desktopgl";
    public const string Android = "android";
    public const string Web = "web";
    public const string DesktopPlatform = "Desktop";
    public const string AndroidPlatform = "Android";
    public const string WebPlatform = "Web";

    /// <summary>
    /// Legacy manifest platform with no build target yet (the Engine.Ios stub is
    /// retired in Phase 5). Accepted on the manifest surface so existing projects
    /// and the settings toggle keep working; build.targets.list never offers it.
    /// </summary>
    public const string LegacyIosPlatform = "iOS";

    public static IReadOnlyList<BuildTargetDto> All { get; } = Array.AsReadOnly(new[]
    {
        new BuildTargetDto(
            DesktopGl,
            "DesktopGL",
            DesktopPlatform,
            "Windows DesktopGL package: the generated Desktop project and gameplay assembly published under Build/desktopgl. The exe resolves the project's editor-built content and manifest by walking up to the project root, so it runs in place."),
        new BuildTargetDto(
            Android,
            AndroidPlatform,
            AndroidPlatform,
            "Android APK package: the KNI Android host (Engine.Android) published under Build/android, producing a signed APK. Requires the .NET Android workload for the canonical net8.0 band."),
        new BuildTargetDto(
            Web,
            WebPlatform,
            WebPlatform,
            "Web (WebAssembly) package: the Blazor WASM host (Engine.Web) published under Build/web. Serve the folder with a static HTTP server and open it in a browser; file:// cannot run WebAssembly."),
    });

    /// <summary>Manifest platform spellings backed by a build target.</summary>
    public static IReadOnlyList<string> ProjectPlatforms { get; } =
        All.Select(target => target.ProjectPlatform).ToArray();

    /// <summary>Every platform spelling the manifest surface accepts (build-backed
    /// platforms plus <see cref="LegacyIosPlatform"/>).</summary>
    public static IReadOnlyList<string> AcceptedPlatforms { get; } = new[]
    {
        DesktopPlatform, AndroidPlatform, WebPlatform, LegacyIosPlatform,
    };

    public static BuildTargetDto? Find(string? id)
        => All.FirstOrDefault(target =>
            string.Equals(target.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Maps a submitted platform value onto its canonical manifest spelling.
    /// Accepts build-target ids ("desktopgl" → "Desktop") alongside the platform
    /// spellings themselves, case-insensitively. Existing projects store the
    /// platform spellings, so those stay the persisted form — the ids are
    /// accepted aliases, not a rename.
    /// </summary>
    public static bool TryNormalizePlatform(string? value, out string platform)
    {
        platform = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var candidate = value.Trim();
        platform = Find(candidate)?.ProjectPlatform ?? candidate.ToLowerInvariant() switch
        {
            "desktop" => DesktopPlatform,
            "android" => AndroidPlatform,
            "web" => WebPlatform,
            "ios" => LegacyIosPlatform,
            _ => string.Empty,
        };
        return platform.Length > 0;
    }
}

public sealed record BuildTargetStatusDto(
    string Id,
    string Title,
    string Description,
    bool Available,
    string? UnavailableReason);

public sealed record BuildTargetListDto(IReadOnlyList<BuildTargetStatusDto> Targets);

/// <summary>
/// Outcome of one packaging run. <see cref="OutputLog"/> is the tail of the dotnet
/// publish output so a tool window can show the failure without a separate read.
/// </summary>
public sealed record ProjectBuildResultDto(
    string TargetId,
    string TargetTitle,
    bool Success,
    string OutputDirectory,
    string ExecutablePath,
    string Message,
    string OutputLog);

/// <summary>
/// Outcome of a "reveal the package" request. The backend re-derives the path
/// from the project root and target id (the frontend never supplies an absolute
/// path); <see cref="RevealedPath"/> is what File Explorer was pointed at.
/// </summary>
public sealed record BuildRevealResultDto(
    string TargetId,
    bool ExecutableFound,
    string RevealedPath,
    string Message);
