namespace Editor.Backend.Projects;

public sealed record ProjectInfoDto(
    string RootPath,
    string Name,
    string EngineVersion,
    string ProjectManifestVersion,
    string StartupScenePath,
    IReadOnlyList<string> RegisteredScenes,
    IReadOnlyList<string> TargetPlatforms,
    /// <summary>
    /// One-click AI setup outcome; only set by <c>project.create</c> when the
    /// optional <c>aiSetup</c> input was used. Null is omitted on
    /// serialization so <c>project.open</c> and unchecked creates keep their
    /// exact previous JSON shape (extra keys are ignored by clients, but the
    /// key disappears entirely for back-compat).
    /// </summary>
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    AiSetupOutcomeDto? AiSetup = null);

/// <summary>Soft-failure/success summary of the ai.create-time AI setup run.</summary>
public sealed record AiSetupOutcomeDto(
    bool Success,
    string Message,
    IReadOnlyList<string> FilesWritten);
