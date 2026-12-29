namespace Editor.Backend.Events;

public static class EditorEventTypes
{
    public const string ActiveSceneChanged = "ActiveSceneChanged";
    public const string BuildJobCompleted = "BuildJobCompleted";
    public const string BuildJobUpdated = "BuildJobUpdated";
    public const string CommandFailed = "CommandFailed";
    public const string DatabaseChanged = "DatabaseChanged";
    public const string DirtyStateChanged = "DirtyStateChanged";
    public const string LogEntryReceived = "LogEntryReceived";
    public const string MapPaintModeChanged = "MapPaintModeChanged";
    public const string MapPaintRejected = "MapPaintRejected";
    public const string MapTileChanged = "MapTileChanged";
    public const string ProjectOpened = "ProjectOpened";
    public const string ProjectCreated = "ProjectCreated";
    public const string ProjectDeleted = "ProjectDeleted";
    public const string ProjectFilesChanged = "ProjectFilesChanged";
    public const string ProjectSettingsChanged = "ProjectSettingsChanged";
    public const string PropertyChanged = "PropertyChanged";
    public const string SceneHierarchyChanged = "SceneHierarchyChanged";
    public const string SceneLifecycleChanged = "SceneLifecycleChanged";
    public const string ScriptTypesReloaded = "ScriptTypesReloaded";
    public const string SelectionChanged = "SelectionChanged";
    public const string ShaderEffectsReloaded = "ShaderEffectsReloaded";
    public const string SettingsChanged = "SettingsChanged";
    public const string ThemePreviewChanged = "ThemePreviewChanged";
    public const string SimulationStateChanged = "SimulationStateChanged";
    public const string ToolOpened = "ToolOpened";
    public const string ToolClosed = "ToolClosed";
    public const string ToolManifestsChanged = "ToolManifestsChanged";
    public const string ToolsReloaded = "ToolsReloaded";
    public const string TransformChanged = "TransformChanged";
    public const string ViewportModeChanged = "ViewportModeChanged";
}
