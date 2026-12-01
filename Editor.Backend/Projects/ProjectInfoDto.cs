namespace Editor.Backend.Projects;

public sealed record ProjectInfoDto(
    string RootPath,
    string Name,
    string EngineVersion,
    string ProjectManifestVersion,
    string StartupScenePath,
    IReadOnlyList<string> RegisteredScenes,
    IReadOnlyList<string> TargetPlatforms);
