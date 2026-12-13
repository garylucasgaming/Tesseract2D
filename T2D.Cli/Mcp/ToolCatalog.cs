using System.Reflection;
using ModelContextProtocol.Server;
using T2D.Cli;

namespace T2D.Cli.Mcp;

/// <summary>
/// One entry of the curated MCP tool surface: the tool name agents see, the
/// <see cref="ToolBridge"/> method that implements it, the editor command it
/// maps onto, and whether it is read-only. Backing command ids are verified
/// against the Editor.Backend command registrations; tools whose command is
/// absent from the editor's catalog are filtered out (graceful degradation),
/// which keeps the surface stable across editor builds that gain commands.
/// </summary>
/// <param name="ToolName">MCP tool name (snake_case).</param>
/// <param name="MethodName">Public <see cref="ToolBridge"/> method implementing the tool.</param>
/// <param name="BackingCommandId">Editor command id, or null for always-registered tools.</param>
/// <param name="Description">Agent-facing one-paragraph description.</param>
/// <param name="ReadOnly">Whether the tool performs no scene/project mutation.</param>
internal sealed record ToolSpec(
    string ToolName,
    string MethodName,
    string? BackingCommandId,
    string Description,
    bool ReadOnly);

/// <summary>
/// The curated MCP tool surface plus the always-on passthrough tools, with the
/// graceful-degradation filter against the cached command catalog.
/// </summary>
internal static class ToolCatalog
{
    /// <summary>
    /// The curated everyday game-building loop. Command ids must match the
    /// strings registered in Editor.Backend (Scenes/EntityCommands.cs,
    /// Scenes/ComponentCommands.cs, Scenes/SceneCommands.cs,
    /// Scenes/PrefabCommands.cs, Maps/MapCommands.cs,
    /// Properties/PropertyCommands.cs, Projects/ProjectCommands.cs,
    /// Files/ProjectFileCommands.cs, Builds/BuildJobCommands.cs).
    /// </summary>
    public static readonly IReadOnlyList<ToolSpec> Curated =
    [
        new("scene_list", nameof(ToolBridge.SceneList), "scene.list",
            "List the scenes of the project open in the Tesseract2D editor. Read-only.",
            ReadOnly: true),
        new("scene_activate", nameof(ToolBridge.SceneActivate), "scene.activate",
            "Activate (open for editing) a scene by its project-relative path. Use scene_list to find paths.",
            ReadOnly: false),
        new("scene_save", nameof(ToolBridge.SceneSave), "scene.save",
            "Save the currently active scene to disk. Call after mutating edits to persist them.",
            ReadOnly: false),
        new("scene_create", nameof(ToolBridge.SceneCreate), "scene.create",
            "Create a new empty scene file in the open project (project-relative .scene path). Does not open it — follow with scene_activate.",
            ReadOnly: false),
        new("entity_add", nameof(ToolBridge.EntityAdd), "entity.add",
            "Add a new entity to the active scene hierarchy, optionally under a parent. Returns the created entity with its id.",
            ReadOnly: false),
        new("entity_delete", nameof(ToolBridge.EntityDelete), "entity.delete",
            "Delete an entity (and its subtree) from the active scene by id.",
            ReadOnly: false),
        new("entity_rename", nameof(ToolBridge.EntityRename), "entity.rename",
            "Rename an entity in the active scene.",
            ReadOnly: false),
        new("entity_reparent", nameof(ToolBridge.EntityReparent), "entity.reparent",
            "Move an entity under a new parent in the scene hierarchy.",
            ReadOnly: false),
        new("component_types_list", nameof(ToolBridge.ComponentTypesList), "component.types.list",
            "List the component types that can be attached to entities. Use with component_add.",
            ReadOnly: true),
        new("component_add", nameof(ToolBridge.ComponentAdd), "component.add",
            "Attach a component type to an entity. Use property_describe + property_set afterwards to configure it.",
            ReadOnly: false),
        new("component_remove", nameof(ToolBridge.ComponentRemove), "component.remove",
            "Remove a component type from an entity.",
            ReadOnly: false),
        new("property_describe", nameof(ToolBridge.PropertyDescribe), "property.describe",
            "Describe the editable property schema of a component type (names, types, defaults).",
            ReadOnly: true),
        new("property_get", nameof(ToolBridge.PropertyGet), "property.get",
            "Read one property value from a component on an entity.",
            ReadOnly: true),
        new("property_set", nameof(ToolBridge.PropertySet), "property.set",
            "Set one property value on a component of an entity (raw serialized value as text).",
            ReadOnly: false),
        new("map_create", nameof(ToolBridge.MapCreate), "map.create",
            "Create a new tilemap with a given tile width/height, optionally named.",
            ReadOnly: false),
        new("map_resize", nameof(ToolBridge.MapResize), "map.resize",
            "Resize an existing tilemap by name; existing tile data is preserved where it fits.",
            ReadOnly: false),
        new("prefab_list", nameof(ToolBridge.PrefabList), "prefab.list",
            "List the .prefab assets of the project (project-relative paths).",
            ReadOnly: true),
        new("prefab_create", nameof(ToolBridge.PrefabCreate), "prefab.create",
            "Turn an existing entity into a .prefab asset (requires editor mode).",
            ReadOnly: false),
        new("prefab_instantiate", nameof(ToolBridge.PrefabInstantiate), "prefab.instantiate",
            "Instantiate a .prefab asset into the active scene (requires editor mode), optionally under a parent.",
            ReadOnly: false),
        new("files_list", nameof(ToolBridge.FilesList), "files.list",
            "List files and folders of the open project, optionally under a relative path.",
            ReadOnly: true),
        new("files_create_file", nameof(ToolBridge.FilesCreateFile), "files.createFile",
            "Create or overwrite a text file in the open project.",
            ReadOnly: false),
        new("files_create_script", nameof(ToolBridge.FilesCreateScript), "files.createScript",
            "Create a script/asset from an editor template (Script, Component, DataComponent, SystemComponent, Manager, Font, Effect, LightingEffect, ShaderGraph, …).",
            ReadOnly: false),
        new("build_jobs_start", nameof(ToolBridge.BuildJobsStart), "build.jobs.start",
            "Start an asynchronous build job ('package' or 'scripts'); returns a job id.",
            ReadOnly: false),
        new("build_jobs_status", nameof(ToolBridge.BuildJobsStatus), "build.jobs.status",
            "Report the running or last build job (state, stage, errors).",
            ReadOnly: true),
        new("project_open", nameof(ToolBridge.ProjectOpen), "project.open",
            "Open a Tesseract2D project folder in the editor (absolute path).",
            ReadOnly: false),
        new("project_recent", nameof(ToolBridge.ProjectRecent), "project.recent",
            "List the editor's recently opened projects; handy to discover a rootPath for project_open.",
            ReadOnly: true),
        new("lifecycle_list", nameof(ToolBridge.LifecycleList), "lifecycle.list",
            "List the scene managers and systems registered on the active scene.",
            ReadOnly: true),
        new("project_dirty_get", nameof(ToolBridge.ProjectDirtyGet), "project.dirty.get",
            "Report whether the active scene has unsaved changes (newer editor builds only).",
            ReadOnly: true),
        new("viewport_screenshot", nameof(ToolBridge.ViewportScreenshot), "viewport.screenshot",
            "Capture the editor viewport as an image (newer editor builds only).",
            ReadOnly: true),
        new("undo_execute", nameof(ToolBridge.UndoExecute), "undo.execute",
            "Undo the last editor operation (newer editor builds only).",
            ReadOnly: false),
        new("redo_execute", nameof(ToolBridge.RedoExecute), "redo.execute",
            "Redo the last undone editor operation (newer editor builds only).",
            ReadOnly: false),
    ];

    /// <summary>
    /// Builds the tool list for the server: curated tools filtered against the
    /// cached catalog (dropped when the editor does not expose their backing
    /// command), plus the always-present generic passthrough tools.
    /// </summary>
    public static IReadOnlyList<McpServerTool> Build(ToolBridge bridge)
    {
        var bridgeType = typeof(ToolBridge);
        var tools = new List<McpServerTool>();

        foreach (var spec in Curated)
        {
            if (spec.BackingCommandId is not null && !bridge.IsCommandAvailable(spec.BackingCommandId))
            {
                continue;
            }

            var method = bridgeType.GetMethod(spec.MethodName, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"MCP tool spec '{spec.ToolName}' references missing ToolBridge method '{spec.MethodName}'.");
            tools.Add(CreateTool(method, bridge, spec.ToolName, spec.Description, spec.ReadOnly));
        }

        // Generic passthrough: always registered, with an offline caveat in the
        // description when the editor did not answer at startup.
        var offlineSuffix = bridge.IsEditorReachable
            ? string.Empty
            : " Note: the Tesseract2D editor is currently NOT reachable, so every call will fail until the editor is started.";
        tools.Add(CreateTool(
            typeof(ToolBridge).GetMethod(nameof(ToolBridge.CommandDescribeTool), BindingFlags.Public | BindingFlags.Instance)!,
            bridge, "command_describe",
            "List every command the connected Tesseract2D editor exposes (id, title, mutability, input schema), optionally filtered by prefix. Use this to discover ids and input shapes for t2d_dispatch." + offlineSuffix,
            readOnly: true));
        tools.Add(CreateTool(
            typeof(ToolBridge).GetMethod(nameof(ToolBridge.Dispatch), BindingFlags.Public | BindingFlags.Instance)!,
            bridge, "t2d_dispatch",
            "Dispatch any Tesseract2D editor command by id with a raw JSON input object; returns the command's raw output JSON. Validate the id and input shape with command_describe first." + offlineSuffix,
            readOnly: false));
        tools.Add(CreateTool(
            typeof(ToolBridge).GetMethod(nameof(ToolBridge.Batch), BindingFlags.Public | BindingFlags.Instance)!,
            bridge, "t2d_batch",
            "Run several editor commands in one call, either through the editor's native command.batch (when exposed) or sequential dispatches; stops at the first failure and reports how many succeeded." + offlineSuffix,
            readOnly: false));

        return tools;
    }

    private static McpServerTool CreateTool(
        MethodInfo method,
        ToolBridge bridge,
        string name,
        string description,
        bool readOnly)
        => McpServerTool.Create(method, bridge, new McpServerToolCreateOptions
        {
            Name = name,
            Description = description,
            ReadOnly = readOnly,
            Destructive = false,
            Idempotent = readOnly,
        });
}
