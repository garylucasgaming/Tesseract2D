namespace Editor.Backend.Scenes;

/// <summary>
/// Canonical simulation mode names. The command boundary uses strings so the
/// React host receives readable values without an enum converter.
/// </summary>
public static class SimulationModes
{
    public const string Editor = "Editor";
    public const string Playing = "Playing";
    public const string Paused = "Paused";
}

/// <summary>
/// Boundary-safe snapshot of editor simulation state. Scene instances remain
/// inside <see cref="EditorSceneSession"/>. <see cref="SnapshotPath"/> stays on
/// the wire for compatibility and now carries the canonical active scene path,
/// which is the baseline reloaded by Stop; no temporary snapshot file is written.
/// </summary>
public sealed record SimulationStateDto(
    string Mode,
    string? ActiveScenePath,
    string? SnapshotPath);
