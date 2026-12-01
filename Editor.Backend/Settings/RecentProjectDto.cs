namespace Editor.Backend.Settings;

public sealed record RecentProjectDto(
    string Name,
    string Path,
    DateTimeOffset LastOpened,
    IReadOnlyList<string> TargetPlatforms);
