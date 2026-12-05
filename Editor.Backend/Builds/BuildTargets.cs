namespace Editor.Backend.Builds;

/// <summary>
/// A build target the editor can package for a project. Alpha accepts DesktopGL
/// only; generated projects select it through the manifest's "Desktop" platform.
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
    public const string DesktopPlatform = "Desktop";

    public static IReadOnlyList<BuildTargetDto> All { get; } = Array.AsReadOnly(new[]
    {
        new BuildTargetDto(
            DesktopGl,
            "DesktopGL",
            DesktopPlatform,
            "Windows DesktopGL package: the generated Desktop project and gameplay assembly published under Build/desktopgl. The exe resolves the project's editor-built content and manifest by walking up to the project root, so it runs in place."),
    });

    public static BuildTargetDto? Find(string? id)
        => All.FirstOrDefault(target =>
            string.Equals(target.Id, id, StringComparison.OrdinalIgnoreCase));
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
