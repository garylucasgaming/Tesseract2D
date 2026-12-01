using Editor.Backend.Events;

namespace Editor.Backend.Tools;

/// <summary>
/// Compiled descriptors for the four built-in tools. Command and event names are
/// metadata only; Tasks 6-9 supply their implementations.
/// </summary>
public static class BuiltInToolManifests
{
    public static IReadOnlyList<ToolManifestDto> All { get; } = Array.AsReadOnly(new[]
    {
        new ToolManifestDto
        {
            Id = BuiltInToolIds.Hierarchy,
            Title = "Hierarchy",
            ApiVersion = 1,
            Surface = "declarative",
            Dock = "left",
            Permissions = new[] { "scene:read", "selection:read", "scene:write", "selection:write" },
            Commands = new[] { "hierarchy.refresh", "selection.set", "scene.list", "scene.activate" },
            Events = new[] { "SceneHierarchyChanged", "SelectionChanged", "ActiveSceneChanged" },
            DefaultVisible = true,
            Menu = "Window/Hierarchy",
            Views = new[]
            {
                new ToolViewDto
                {
                    Kind = "list",
                    Source = "scene.hierarchy",
                    RefreshOn = new[] { "SceneHierarchyChanged" },
                },
                new ToolViewDto { Kind = "button", Label = "Refresh", Command = "hierarchy.refresh" },
                new ToolViewDto { Kind = "status", Label = "No scene open" },
            },
        },
        new ToolManifestDto
        {
            Id = BuiltInToolIds.Inspector,
            Title = "Inspector",
            ApiVersion = 1,
            Surface = "declarative",
            Dock = "right",
            Permissions = new[] { "selection:read", "property:write" },
            Commands = new[] { "selection.get", "property.set" },
            Events = new[] { "SelectionChanged", "PropertyChanged" },
            DefaultVisible = true,
            Menu = "Window/Inspector",
            Views = new[]
            {
                new ToolViewDto
                {
                    Kind = "keyValueGrid",
                    Source = "selection.properties",
                    RefreshOn = new[] { "SelectionChanged", "PropertyChanged" },
                },
                new ToolViewDto { Kind = "form", Source = "selection.properties" },
                new ToolViewDto { Kind = "button", Label = "Apply", Command = "property.set" },
            },
        },
        new ToolManifestDto
        {
            Id = BuiltInToolIds.Files,
            Title = "Files",
            ApiVersion = 1,
            Surface = "declarative",
            Dock = "left",
            Permissions = new[] { "files:read" },
            Commands = new[] { "files.list", "files.open" },
            Events = new[] { "FilesChanged" },
            DefaultVisible = true,
            Menu = "Window/Files",
            Views = new[]
            {
                new ToolViewDto
                {
                    Kind = "list",
                    Source = "files.entries",
                    RefreshOn = new[] { "FilesChanged" },
                },
                new ToolViewDto { Kind = "button", Label = "Open", Command = "files.open" },
                new ToolViewDto { Kind = "status", Label = "No project open" },
            },
        },
        new ToolManifestDto
        {
            Id = BuiltInToolIds.Console,
            Title = "Console",
            ApiVersion = 1,
            Surface = "declarative",
            Dock = "bottom",
            Permissions = new[] { "console:read" },
            Commands = new[] { "console.clear" },
            Events = new[] { EditorEventTypes.LogEntryReceived },
            DefaultVisible = true,
            Menu = "Window/Console",
            Views = new[]
            {
                new ToolViewDto
                {
                    Kind = "list",
                    Source = "console.entries",
                    RefreshOn = new[] { EditorEventTypes.LogEntryReceived },
                },
                new ToolViewDto { Kind = "button", Label = "Clear", Command = "console.clear" },
                new ToolViewDto { Kind = "status", Label = "Ready" },
            },
        },
    });
}
