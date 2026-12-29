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
    /// Files/ProjectFileCommands.cs, Builds/BuildJobCommands.cs,
    /// Spritesheets/SpritesheetCommands.cs, Graphs/AnimTreeCommands.cs,
    /// Timelines/TimelineCommands.cs, Input/InputActionCommands.cs,
    /// SceneGraph/SceneGraphCommands.cs, Scripts/ScriptCommands.cs,
    /// Scenes/SimulationCommands.cs, Scenes/LifecycleCommands.cs,
    /// Diagnostics/TestRunnerCommands.cs, Maps/TileRulesetCommands.cs,
    /// Projects/ProjectManifestCommands.cs, Audio/SongCommands.cs,
    /// Audio/MixerCommands.cs, Databases/DatabaseCommands.cs,
    /// PixelArt/PixelArtCommands.cs).
    /// </summary>
    public static readonly IReadOnlyList<ToolSpec> Curated =
    [
        // Bridge status probe: always registered (no backing-command filter) so
        // agents can check connectivity/state even when the startup catalog
        // probe failed (editor down or pipe busy). Zero side effects.
        new("editor_status", nameof(ToolBridge.EditorStatus), null,
            "Ping the Tesseract2D editor bridge: pipe state, catalog state, and (when the editor runs) project/simulation/dirty state. Read-only; call this first when other tools fail.",
            ReadOnly: true),
        new("scene_list", nameof(ToolBridge.SceneList), "scene.list",
            "List the scenes of the project open in the Tesseract2D editor. Read-only.",
            ReadOnly: true),
        new("scene_activate", nameof(ToolBridge.SceneActivate), "scene.activate",
            "Activate (open for editing) a scene by its project-relative path. Use scene_list to find paths.",
            ReadOnly: false),
        new("scene_save", nameof(ToolBridge.SceneSave), "scene.save",
            "Save the currently active scene to disk. Call after mutating edits to persist them.",
            ReadOnly: false),
        new("scene_reload", nameof(ToolBridge.SceneReload), "scene.reload",
            "Hard-reload the currently active scene from disk. Discards unsaved editor state — call scene_save first if edits must be kept.",
            ReadOnly: false),
        new("hierarchy_get", nameof(ToolBridge.HierarchyGet), "hierarchy.refresh",
            "Read the active scene's entity hierarchy (entity ids, names, parents, enabled state). Read-only.",
            ReadOnly: true),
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
            "Capture the editor viewport as an image (newer editor builds only). Optional options: { scale (0.1-1.0, default 1.0), includeThumbnail (default false) }.",
            ReadOnly: true),
        new("undo_execute", nameof(ToolBridge.UndoExecute), "undo.execute",
            "Undo the last editor operation (newer editor builds only).",
            ReadOnly: false),
        new("redo_execute", nameof(ToolBridge.RedoExecute), "redo.execute",
            "Redo the last undone editor operation (newer editor builds only).",
            ReadOnly: false),

        // Spritesheets (Editor.Backend/Spritesheets/SpritesheetCommands.cs).
        new("spritesheet_list", nameof(ToolBridge.SpritesheetList), "spritesheet.list",
            "List the spritesheet assets of the project (project-relative paths). Read-only.",
            ReadOnly: true),
        new("spritesheet_get", nameof(ToolBridge.SpritesheetGet), "spritesheet.get",
            "Read one spritesheet asset (name, texture, cell grid, slices) by project-relative path. Read-only.",
            ReadOnly: true),
        new("spritesheet_textures", nameof(ToolBridge.SpritesheetTextures), "spritesheet.textures",
            "List the texture assets that can be sliced into spritesheets. Read-only.",
            ReadOnly: true),
        new("spritesheet_save", nameof(ToolBridge.SpritesheetSave), "spritesheet.save",
            "Create or update a spritesheet asset: a uniform cell grid sliced from one texture (name, texturePath, cellWidth, cellHeight, spacing, margin). Returns the created asset path.",
            ReadOnly: false),

        // Animation trees (Editor.Backend/Graphs/AnimTreeCommands.cs).
        new("animtree_list", nameof(ToolBridge.AnimTreeList), "animtree.list",
            "List the animation tree (.animtree) assets of the project. Read-only.",
            ReadOnly: true),
        new("animtree_get", nameof(ToolBridge.AnimTreeGet), "animtree.get",
            "Read one animation tree (states, transitions, animation clips, cell events) by project-relative path; use as the shape template for animtree_save. Read-only.",
            ReadOnly: true),
        new("animtree_validate", nameof(ToolBridge.AnimTreeValidate), "animtree.validate",
            "Validate an animation tree and return its issues. Run after animtree_save. Read-only.",
            ReadOnly: true),
        new("animtree_save", nameof(ToolBridge.AnimTreeSave), "animtree.save",
            "Save (create or replace) an animation tree state machine: name, entryStateId, states[], transitions[], optional animations[] with per-cell GameEvents. See the tool's parameter descriptions for the object shapes (animtree_get output is the template).",
            ReadOnly: false),

        // Timelines (Editor.Backend/Timelines/TimelineCommands.cs).
        new("timeline_list", nameof(ToolBridge.TimelineList), "timeline.list",
            "List the timeline (.timeline) assets of the project. Read-only.",
            ReadOnly: true),
        new("timeline_get", nameof(ToolBridge.TimelineGet), "timeline.get",
            "Read one timeline (named chains of wait/event actions) by project-relative path; use as the shape template for timeline_save. Read-only.",
            ReadOnly: true),
        new("timeline_save", nameof(ToolBridge.TimelineSave), "timeline.save",
            "Save (create or replace) a timeline: name plus chains[] of ordered wait/event actions (event actions carry the targetId|component|method triple fields). See the tool's parameter descriptions.",
            ReadOnly: false),

        // Input actions (Editor.Backend/Input/InputActionCommands.cs).
        new("input_actions_list", nameof(ToolBridge.InputActionsList), "input.actions.list",
            "List the input actions defined in the project's input config (names, types, bindings). Read-only.",
            ReadOnly: true),
        new("input_action_add", nameof(ToolBridge.InputActionAdd), "input.action.add",
            "Add a new input action (name, optional type Button/Axis). Follow with input_binding_add.",
            ReadOnly: false),
        new("input_action_remove", nameof(ToolBridge.InputActionRemove), "input.action.remove",
            "Remove an input action (and its bindings) by name.",
            ReadOnly: false),
        new("input_action_rename", nameof(ToolBridge.InputActionRename), "input.action.rename",
            "Rename an input action from one name to another.",
            ReadOnly: false),
        new("input_action_set_type", nameof(ToolBridge.InputActionSetType), "input.action.setType",
            "Change an input action's type (Button or Axis).",
            ReadOnly: false),
        new("input_action_set_properties", nameof(ToolBridge.InputActionSetProperties), "input.action.setProperties",
            "Set optional axis tuning on an input action (deadzone, invert, sensitivity); omitted values keep their current setting.",
            ReadOnly: false),
        new("input_binding_add", nameof(ToolBridge.InputBindingAdd), "input.binding.add",
            "Bind a key/button/axis to an input action (device Keyboard/Mouse/Gamepad, code, optional sign and modifiers). Verify end-to-end with input_monitor_poll.",
            ReadOnly: false),
        new("input_binding_remove", nameof(ToolBridge.InputBindingRemove), "input.binding.remove",
            "Remove a binding from an input action (same device/code shape as input_binding_add).",
            ReadOnly: false),
        new("input_monitor_poll", nameof(ToolBridge.InputMonitorPoll), "input.monitor.poll",
            "Poll the editor's live input monitor (currently pressed keys/buttons/axes) to verify bindings end-to-end. Read-only.",
            ReadOnly: true),

        // Event wiring (Editor.Backend/SceneGraph/SceneGraphCommands.cs and
        // Editor.Backend/Scripts/ScriptCommands.cs; gameevent_set is a
        // CLI-side composite over property.get + property.set).
        new("scenegraph_list", nameof(ToolBridge.ScenegraphList), "scenegraph.list",
            "Read-only projection of the active scene's event graph: entity nodes, event pins, wired GameEvent edges.",
            ReadOnly: true),
        new("scenegraph_get", nameof(ToolBridge.ScenegraphGet), "scenegraph.get",
            "Read one scene graph node (entity) with its component event pins and outgoing GameEvent edges. Read-only.",
            ReadOnly: true),
        new("scenegraph_validate", nameof(ToolBridge.ScenegraphValidate), "scenegraph.validate",
            "Validate the active scene's event wiring (dangling targets, duplicate names, orphan entities). Run after gameevent_set. Read-only.",
            ReadOnly: true),
        new("scripts_reload_types", nameof(ToolBridge.ScriptsReloadTypes), "scripts.reloadTypes",
            "Reload gameplay script types after files_create_script; new methods are not callable as GameEvents until this runs.",
            ReadOnly: false),
        new("gameevent_set", nameof(ToolBridge.GameEventSet), "property.set",
            "Wire a GameEvent: validates the property is GameEvent-kind and the method is callable on the target component, then sets the 'targetId|targetComponentType|methodName' triple (CLI-side composite over property.get + property.set).",
            ReadOnly: false),

        // Verify loop (Editor.Backend/Scenes/SimulationCommands.cs and
        // Editor.Backend/Diagnostics/TestRunnerCommands.cs).
        new("simulation_play", nameof(ToolBridge.SimulationPlay), "simulation.play",
            "Start playing the active scene in the editor; scene mutation is blocked while playing. Pair with viewport_screenshot for visual verification.",
            ReadOnly: false),
        new("simulation_pause", nameof(ToolBridge.SimulationPause), "simulation.pause",
            "Pause the running simulation (state kept; play resumes or stop returns to edit mode).",
            ReadOnly: false),
        new("simulation_stop", nameof(ToolBridge.SimulationStop), "simulation.stop",
            "Stop the running simulation and return to edit mode (re-enables scene mutation).",
            ReadOnly: false),
        new("testrunner_list", nameof(ToolBridge.TestRunnerList), "testrunner.list",
            "List the test projects the editor's test runner knows about. Read-only.",
            ReadOnly: true),
        new("testrunner_run", nameof(ToolBridge.TestRunnerRun), "testrunner.run",
            "Start a test run for a test project (configuration defaults to 'Debug'); poll testrunner_status. Requires the Test Runner debug tool to be enabled.",
            ReadOnly: false),
        new("testrunner_status", nameof(ToolBridge.TestRunnerStatus), "testrunner.status",
            "Report the running or last test run (state, results, failures). Read-only.",
            ReadOnly: true),

        // Scene lifecycle (Editor.Backend/Scenes/LifecycleCommands.cs).
        new("lifecycle_add_system", nameof(ToolBridge.LifecycleAddSystem), "lifecycle.addSystem",
            "Add a scene system type (by name; see lifecycle_list) to the active scene.",
            ReadOnly: false),
        new("lifecycle_add_manager", nameof(ToolBridge.LifecycleAddManager), "lifecycle.addManager",
            "Add a scene manager type (by name; see lifecycle_list) to the active scene.",
            ReadOnly: false),
        new("lifecycle_remove_system", nameof(ToolBridge.LifecycleRemoveSystem), "lifecycle.removeSystem",
            "Remove a scene system type from the active scene.",
            ReadOnly: false),
        new("lifecycle_remove_manager", nameof(ToolBridge.LifecycleRemoveManager), "lifecycle.removeManager",
            "Remove a scene manager type from the active scene.",
            ReadOnly: false),

        // File operations (Editor.Backend/Files/ProjectFileCommands.cs).
        new("files_delete", nameof(ToolBridge.FilesDelete), "files.delete",
            "Delete a file or folder of the open project by project-relative path (folders recursively).",
            ReadOnly: false),
        new("files_rename", nameof(ToolBridge.FilesRename), "files.rename",
            "Rename a file or folder within its current directory (a single new name, not a path).",
            ReadOnly: false),
        new("files_import", nameof(ToolBridge.FilesImport), "files.import",
            "Create a binary file in the open project from base64 content (images, audio, …).",
            ReadOnly: false),
        new("files_preview", nameof(ToolBridge.FilesPreview), "files.preview",
            "Preview a project file by project-relative path (the editor returns a typed preview when it knows the format). Read-only.",
            ReadOnly: true),

        // Tilemap painting (Editor.Backend/Maps/MapCommands.cs). The viewport
        // paint primitive map.tile.paint is NOT a catalog command (removed in
        // the tilemap trim), so programmatic painting goes through
        // map.tile.value.set; the map_ruleset_* commands add smart tiling.
        new("map_list", nameof(ToolBridge.MapList), "map.list",
            "List the tilemaps of the open project (names, sizes, order). Read-only.",
            ReadOnly: true),
        new("map_set_active", nameof(ToolBridge.MapSetActive), "map.setActive",
            "Make a tilemap the active editing target; tile painting and map_ruleset_* apply to the active map.",
            ReadOnly: false),
        new("map_tile_value_set", nameof(ToolBridge.MapTileValueSet), "map.tile.value.set",
            "Paint one cell of the active tilemap: grid x/y plus the grid value (0 clears the cell).",
            ReadOnly: false),
        new("map_tile_type_set", nameof(ToolBridge.MapTileTypeSet), "map.tile.type.set",
            "Bind a spritesheet tile index of the active tilemap to a tile-database row id (empty string unbinds).",
            ReadOnly: false),
        new("map_tile_data_get", nameof(ToolBridge.MapTileDataGet), "map.tile.data.get",
            "Read per-cell tile data of one painted cell of the active tilemap (tile type, collider flag, tags, cell GameEvent). Read-only.",
            ReadOnly: true),
        new("map_tile_data_set", nameof(ToolBridge.MapTileDataSet), "map.tile.data.set",
            "Set per-cell tile data of one painted cell of the active tilemap (tile type, collider flag, tags, optional cell GameEvent); absent fields keep their current values.",
            ReadOnly: false),

        // Map rulesets — smart tiling + animated tiles
        // (Editor.Backend/Maps/TileRulesetCommands.cs). The Tilemap tool's
        // family-editing panel operation map.ruleset.family.update (rename,
        // re-key, UI-driven template placement) is left out.
        new("map_ruleset_get", nameof(ToolBridge.MapRulesetGet), "map.ruleset.get",
            "Read the active map's working tile ruleset (families, override masks, variants, animations); output is the shape template for every map_ruleset_* tool. Read-only.",
            ReadOnly: true),
        new("map_ruleset_create", nameof(ToolBridge.MapRulesetCreate), "map.ruleset.create",
            "Start a new empty working ruleset for the active map by name.",
            ReadOnly: false),
        new("map_ruleset_load", nameof(ToolBridge.MapRulesetLoad), "map.ruleset.load",
            "Load an existing .tilerules.yaml asset into the working ruleset for editing. Read-only on disk.",
            ReadOnly: true),
        new("map_ruleset_set", nameof(ToolBridge.MapRulesetSet), "map.ruleset.set",
            "Bind the active map to a .tilerules.yaml asset path — this makes the map render with the ruleset.",
            ReadOnly: false),
        new("map_ruleset_save", nameof(ToolBridge.MapRulesetSave), "map.ruleset.save",
            "Save the working ruleset to its bound .tilerules.yaml asset (mutations auto-save; this is the final flush).",
            ReadOnly: false),
        new("map_ruleset_family_add", nameof(ToolBridge.MapRulesetFamilyAdd), "map.ruleset.family.add",
            "Add a ruleset family: one terrain material keyed by the grid value painted into cells (matchMode Dir4/Dir8/Dual).",
            ReadOnly: false),
        new("map_ruleset_family_remove", nameof(ToolBridge.MapRulesetFamilyRemove), "map.ruleset.family.remove",
            "Remove a ruleset family (and its overrides/variants) by the grid value it was added with.",
            ReadOnly: false),
        new("map_ruleset_override_set", nameof(ToolBridge.MapRulesetOverrideSet), "map.ruleset.family.override.set",
            "Add or replace one autotile lookup row of a ruleset family (neighborMask → sheet tile index).",
            ReadOnly: false),
        new("map_ruleset_override_remove", nameof(ToolBridge.MapRulesetOverrideRemove), "map.ruleset.family.override.remove",
            "Remove one autotile lookup row of a ruleset family by its exact neighbor mask.",
            ReadOnly: false),
        new("map_ruleset_variant_set", nameof(ToolBridge.MapRulesetVariantSet), "map.ruleset.family.variant.set",
            "Add or replace one variant row of a ruleset family (a randomly picked sheet tile index, optional weight).",
            ReadOnly: false),
        new("map_ruleset_variant_remove", nameof(ToolBridge.MapRulesetVariantRemove), "map.ruleset.family.variant.remove",
            "Remove one variant row of a ruleset family by its sheet tile index.",
            ReadOnly: false),
        new("map_ruleset_animation_set", nameof(ToolBridge.MapRulesetAnimationSet), "map.ruleset.animation.set",
            "Animate one sheet tile index of the active map's ruleset (frame sequence, fps, loop) — ties tilemap rendering into the animation system.",
            ReadOnly: false),
        new("map_ruleset_animation_remove", nameof(ToolBridge.MapRulesetAnimationRemove), "map.ruleset.animation.remove",
            "Remove the animation of one sheet tile index (the tile renders statically again).",
            ReadOnly: false),

        // Databases (Editor.Backend/Databases/DatabaseCommands.cs). Row
        // mutations (add/set/remove) and create auto-save the bound .database
        // asset, so there is deliberately no database_save tool.
        new("database_list", nameof(ToolBridge.DatabaseList), "database.list",
            "List the databases of the open project (names, row data-component types, row counts, asset paths) plus the discoverable row types. Read-only.",
            ReadOnly: true),
        new("database_get", nameof(ToolBridge.DatabaseGet), "database.describe",
            "Read one database by name: the fields exposed by its row data-component type plus every row (AssetID, display name, field values). Use it as the field-name/value template for database_row_set. Read-only.",
            ReadOnly: true),
        new("database_create", nameof(ToolBridge.DatabaseCreate), "database.create",
            "Create a new (empty) database asset: name becomes '<name>.database' under the project's database root; typeName is a DataComponent type name (database_list lists them). Auto-saves; follow with database_row_add + database_row_set.",
            ReadOnly: false),
        new("database_row_add", nameof(ToolBridge.DatabaseRowAdd), "database.row.add",
            "Append a new row of the database's row type (fields get their defaults; display name starts as 'New <type> Entry' — find the new row's assetId by it; when several rows share the name, diff database_get from before the call; rows are sorted by display name). Auto-saves the bound .database asset.",
            ReadOnly: false),
        new("database_row_set", nameof(ToolBridge.DatabaseRowSet), "database.row.set",
            "Set one field of one database row (assetId from database_get) to a raw serialized value as text. Auto-saves the bound .database asset.",
            ReadOnly: false),
        new("database_row_remove", nameof(ToolBridge.DatabaseRowRemove), "database.row.remove",
            "Remove one database row by its AssetID. Auto-saves the bound .database asset.",
            ReadOnly: false),

        // Graphs (Editor.Backend/Graphs/GraphCommands.cs). Asset-file commands
        // like files.*: every command is MutatesScene: false, and only
        // graph.save writes the .graph asset (emitting ProjectFilesChanged) —
        // there is no scene-activation or playing-state interaction.
        new("graph_list", nameof(ToolBridge.GraphList), "graph.list",
            "List the node graph (.graph) assets of the open project (relative paths, names, node/edge counts, parse issues). Read-only.",
            ReadOnly: true),
        new("graph_get", nameof(ToolBridge.GraphGet), "graph.get",
            "Read one node graph by project-relative path (name, databaseName, nodes with properties + descriptor-stamped ports, edges as nodeId.portId keys). Use the output as the shape template for graph_save. Read-only.",
            ReadOnly: true),
        new("graph_node_types", nameof(ToolBridge.GraphNodeTypes), "graph.nodeTypes",
            "List every registered node type (id, ports, properties with types/defaults) — the palette graph_save nodes come from, including dialogue.line / dialogue.end. Read-only.",
            ReadOnly: true),
        new("graph_validate", nameof(ToolBridge.GraphValidate), "graph.validate",
            "Validate one .graph and return its issues (unknown node types, duplicate ids, dangling edges/ports, type mismatches). Run after graph_save. Read-only.",
            ReadOnly: true),
        new("graph_save", nameof(ToolBridge.GraphSave), "graph.save",
            "Save (create or replace) a node graph: nodes [{ id, type, x, y, properties }] + edges [{ from: 'nodeId.portId', to: 'nodeId.portId' }] — ports are stamped from the node-type descriptor (graph_node_types), so don't send inputs/outputs. Optional databaseName binds a database asset (required for dialogue graphs). Writes the .graph asset file; follow with graph_validate.",
            ReadOnly: false),

        // Dialogue graphs (Editor.Backend/Dialogue/DialogueCommands.cs). The
        // minimal hooked-surface subset: its save derives a line node's
        // per-choice flow outputs from the bound database rows and bakes them
        // into the file, which plain graph.save cannot do. Read-back is
        // graph_get/graph_validate; rows are the database_* tools.
        new("dialogue_list", nameof(ToolBridge.DialogueList), "dialogue.list",
            "List the project's dialogue graphs (.graph assets whose nodes use dialogue.* node types) with their bound database name. Read-only.",
            ReadOnly: true),
        new("dialogue_save", nameof(ToolBridge.DialogueSave), "dialogue.save",
            "Save (create or replace) a dialogue graph and bake each dialogue.line node's per-choice flow outputs (choice0..N, derived from the Choices list on its dataId row in databaseName) into the .graph file — the only save path that can author choice-branching flows; graph_validate/graph_get read it back. Writes the .graph asset file.",
            ReadOnly: false),

        // Project lifecycle + manifest (Editor.Backend/Projects/ProjectCommands.cs,
        // Editor.Backend/Projects/ProjectManifestCommands.cs).
        new("project_create", nameof(ToolBridge.ProjectCreate), "project.create",
            "Create a new Tesseract2D project folder (parent directory + project name) and open it.",
            ReadOnly: false),
        new("project_close", nameof(ToolBridge.ProjectClose), "project.close",
            "Close the project currently open in the editor (host tears down the session).",
            ReadOnly: false),
        new("project_manifest_get", nameof(ToolBridge.ProjectManifestGet), "project.manifest.get",
            "Read the open project's manifest settings (name, startup scene, target platforms, rendering, editor grid). Read-only.",
            ReadOnly: true),
        new("project_manifest_save", nameof(ToolBridge.ProjectManifestSave), "project.manifest.save",
            "Save edited manifest settings; the draft is a load-modify-save of the project_manifest_get output.",
            ReadOnly: false),

        // Audio — songs + mixer (Editor.Backend/Audio/SongCommands.cs,
        // Editor.Backend/Audio/MixerCommands.cs).
        new("song_list", nameof(ToolBridge.SongList), "song.list",
            "List the .song assets of the project (Audio assets root + entries). Read-only.",
            ReadOnly: true),
        new("song_create", nameof(ToolBridge.SongCreate), "song.create",
            "Start a new (empty) song document in the editor's song tool.",
            ReadOnly: false),
        new("song_save", nameof(ToolBridge.SongSave), "song.save",
            "Save a song document (inline JSON or the editor's working song) to a .song asset; follow with song_export to render a WAV.",
            ReadOnly: false),
        new("song_export", nameof(ToolBridge.SongExport), "song.export",
            "Render a song (inline or saved) to a .wav beside its .song asset; the dispatch blocks until the offline render finishes.",
            ReadOnly: false),
        new("mixer_load", nameof(ToolBridge.MixerLoad), "mixer.load",
            "Read the project's mixer document (buses, volumes). Read-only.",
            ReadOnly: true),
        new("mixer_save", nameof(ToolBridge.MixerSave), "mixer.save",
            "Save a mixer document (inline JSON or the editor's working mixer) to a .mixer asset.",
            ReadOnly: false),

        // Pixel art (Editor.Backend/PixelArt/PixelArtCommands.cs). The
        // pixelgrid.v1 asset family: everything works on asset files, never
        // the live scene. Note the path argument is 'relativePath' (not
        // 'path' like the other asset tools), and ASCII rows must use tokens
        // from the document's palette. The palette import/list helpers
        // (pixelart.listPalettes, pixelart.importPalette) stay uncurated.
        new("pixelart_list", nameof(ToolBridge.PixelArtList), "pixelart.list",
            "List the pixel-art (pixelgrid.v1) documents of the open project (paths, names, cell size, cell/tile counts, validation state). Read-only.",
            ReadOnly: true),
        new("pixelart_get", nameof(ToolBridge.PixelArtGet), "pixelart.get",
            "Read one pixel-art document by project-relative path: the full pixelgrid.v1 JSON (palette, tiles, cells, tilemap, animations) plus validation errors. Use as the shape template for pixelart_save. Read-only.",
            ReadOnly: true),
        new("pixelart_info", nameof(ToolBridge.PixelArtInfo), "pixelart.info",
            "Summarize one pixel-art document: palette tokens + hex, cell/tile ids and sizes, tilemap dimensions, animation clips, validation errors. Use it to look up tokens/cell ids for pixelart_patch_*. Read-only.",
            ReadOnly: true),
        new("pixelart_create", nameof(ToolBridge.PixelArtCreate), "pixelart.create",
            "Create a new pixel-art document: name, cellWidth/cellHeight in pixels, grid cols/rows in cells. Writes the asset file; the returned document is the shape template for pixelart_save.",
            ReadOnly: false),
        new("pixelart_save", nameof(ToolBridge.PixelArtSave), "pixelart.save",
            "Save (create or replace) a pixel-art document: relativePath plus the full pixelgrid.v1 JSON (document from pixelart_get). ASCII rows must use tokens from the document's palette ('.' is the reserved transparent token). Writes only when validation passes.",
            ReadOnly: false),
        new("pixelart_validate", nameof(ToolBridge.PixelArtValidate), "pixelart.validate",
            "Validate an unsaved pixelgrid.v1 document JSON and return its structured issues. Run before pixelart_save to pre-check edits. Read-only.",
            ReadOnly: true),
        new("pixelart_patch_cell", nameof(ToolBridge.PixelArtPatchCell), "pixelart.patchCell",
            "Patch one cell of a pixel-art document with new ASCII token rows (tokens from the document's palette; pixelart_info lists them). createIfMissing appends the cell. Auto-saves the asset; the response is the re-validated summary.",
            ReadOnly: false),
        new("pixelart_patch_tile", nameof(ToolBridge.PixelArtPatchTile), "pixelart.patchTile",
            "Patch one tile-bank entry of a pixel-art document with new ASCII token rows (palette tokens), optionally resizing (size [width, height] in pixels). createIfMissing appends the tile. Auto-saves the asset; the response is the re-validated summary.",
            ReadOnly: false),
        new("pixelart_patch_animation", nameof(ToolBridge.PixelArtPatchAnimation), "pixelart.patchAnimation",
            "Add or update one animation clip: range [startCellId, endCellId] OR frames of cell ids, fps OR frameMs timing, loop 'loop'/'ping_pong'/'once'. Omitted fields keep the existing clip's values. Auto-saves the asset; the response is the re-validated summary.",
            ReadOnly: false),
        new("pixelart_patch_palette", nameof(ToolBridge.PixelArtPatchPalette), "pixelart.patchPalette",
            "Patch the document's palette — exactly one of add (new token → hex), set (recolor a token) or removeToken. Tokens are the single characters used in ASCII rows. Auto-saves the asset; the response is the re-validated summary.",
            ReadOnly: false),
        new("pixelart_export_png", nameof(ToolBridge.PixelArtExportPng), "pixelart.exportPng",
            "Export a pixel-art selection to a project PNG: kind 'cell' (cellId), 'tilemap', or 'sheet' (strip horizontal/vertical/grid with gridColumns). Writes the PNG file.",
            ReadOnly: false),
        new("pixelart_render_preview", nameof(ToolBridge.PixelArtRenderPreview), "pixelart.renderPreview",
            "Render one selection of a pixel-art document to a PNG preview: exactly one of cellId, tileId, animation (name + optional frameIndex) or tilemap=true. Writes the PNG file.",
            ReadOnly: false),
        new("pixelart_save_palette", nameof(ToolBridge.PixelArtSavePalette), "pixelart.savePalette",
            "Save a palette as a Lospec-style .hex file in the project (name + colors array of hex strings); bind its colors into a document with pixelart_patch_palette afterwards.",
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
        // description when the editor did not answer at startup. The note is a
        // startup snapshot (descriptions are fixed at registration), but the
        // passthrough tools re-probe the catalog lazily at call time, so only
        // the curated list itself needs a server restart to appear.
        var offlineSuffix = bridge.IsEditorReachable
            ? string.Empty
            : " Note: the Tesseract2D editor was NOT reachable when this server started. These passthrough tools re-probe the editor's catalog automatically once the editor is up, but the curated tool list is fixed at startup — restart the MCP server to pick it up.";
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
