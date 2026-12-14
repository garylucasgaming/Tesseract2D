namespace Editor.Backend.Tools;

/// <summary>
/// Stable ids for the built-in tool windows. Only these ids are persisted in user
/// settings; project-local and third-party tool ids are intentionally ignored.
/// </summary>
public static class BuiltInToolIds
{
    public const string Hierarchy = "hierarchy";
    public const string Database = "database";
    public const string Tilemap = "tilemap";
    public const string Inspector = "inspector";
    public const string Console = "console";
    public const string InputActions = "input-actions";
    public const string Assets = "assets";
    public const string Preferences = "preferences";
    public const string Scripts = "scripts";
    public const string ManagersSystems = "managers-systems";
    public const string Build = "build";
    public const string AiSetup = "ai-setup";
    public const string ToolWizard = "tool-wizard";

    // Kept for the legacy compiled descriptor in BuiltInToolManifests; it is not a
    // manifest shipped with the Alpha built-in suite.
    public const string Files = "files";

    public static IReadOnlyList<string> All { get; } = new[]
    {
        Hierarchy, Database, Tilemap, Inspector, Console, InputActions, Assets, Preferences,
        Scripts, ManagersSystems, Build, AiSetup, ToolWizard,
    };
}
