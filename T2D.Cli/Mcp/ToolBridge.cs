using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using T2D.Cli;

namespace T2D.Cli.Mcp;

/// <summary>
/// The MCP-side bridge to the editor: one <see cref="PipeClient"/> plus the
/// cached <c>command.describe</c> catalog loaded at startup. Every curated tool
/// method below maps its typed arguments onto the exact input shape the backing
/// editor command expects (verified against the Editor.Backend command
/// registrations) and returns the command's raw output JSON.
///
/// Graceful degradation: curated tools are only registered when their backing
/// command id is present (and usable) in the catalog. If the catalog could not
/// be loaded (editor offline), only the generic passthrough tools remain.
/// </summary>
public sealed class ToolBridge
{
    private const string BatchCommandId = "command.batch";

    /// <summary>Diagnostic stream for server-side chatter (never stdout — that is MCP protocol space).</summary>
    private static readonly TextWriter Diagnostics = Console.Error;

    public ToolBridge(PipeClient client, CommandCatalogSnapshot? catalog)
    {
        Client = client;
        Catalog = catalog;
    }

    /// <summary>The live (or failing) pipe client.</summary>
    public PipeClient Client { get; }

    /// <summary>The cached command catalog, or null when the editor did not answer at startup.</summary>
    public CommandCatalogSnapshot? Catalog { get; }

    /// <summary>Whether the editor answered <c>command.describe</c> at startup.</summary>
    public bool IsEditorReachable => Catalog is not null;

    /// <summary>Whether a curated tool backed by the given command id should be registered.</summary>
    public bool IsCommandAvailable(string commandId)
        => Catalog is not null && Catalog.IsAvailable(commandId);

    /// <summary>
    /// Connects and loads the catalog once. Never throws: an offline editor is
    /// a supported state for the MCP server (it still serves the passthrough).
    ///
    /// The probe uses a SHORT connect timeout on purpose: the server must reach
    /// "listening on stdin" promptly, because the editor being offline is a
    /// normal state and a long blocking connect would stall the stdio handshake
    /// (a client that is faster than the probe can reach EOF before the server
    /// starts reading). Later requests use the default timeout so a slow-to-
    /// start editor still gets answered once it comes up.
    /// </summary>
    public static ToolBridge Connect(int probeConnectTimeoutMs = 500)
    {
        var probe = new PipeClient(PipeClient.DefaultPipeName, probeConnectTimeoutMs);
        try
        {
            var catalog = BridgeConnect.DescribeAsync(probe).GetAwaiter().GetResult();
            Diagnostics.WriteLine($"[t2d] editor bridge connected; {catalog.Commands.Count} commands in catalog.");
            return new ToolBridge(probe, catalog);
        }
        catch (BridgeException exception)
        {
            probe.Dispose();
            Diagnostics.WriteLine("[t2d] editor bridge not reachable: " + exception.Message);
            Diagnostics.WriteLine("[t2d] Serving only t2d_dispatch / t2d_batch until the editor is started (restart the MCP server afterwards to pick up curated tools).");
            return new ToolBridge(new PipeClient(PipeClient.DefaultPipeName, PipeClient.DefaultConnectTimeoutMs), catalog: null);
        }
    }

    // ---------------------------------------------------------------------
    // Generic passthrough tools (always registered)
    // ---------------------------------------------------------------------

    /// <summary>Raw passthrough: dispatches any editor command by id.</summary>
    [Description("Dispatch any Tesseract2D editor command by id. Use command_describe first to discover ids and input shapes; validates the id against the catalog and suggests close matches when unknown. Requires the Tesseract2D editor to be running.")]
    public async Task<CallToolResult> Dispatch(
        [Description("Editor command id, e.g. 'scene.list' or 'entity.add'")] string commandId,
        [Description("Input object for the command; omit or pass {} when the command takes no input")] JsonElement? input = null,
        CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            return Fail("InvalidRequest", "A command id is required (see the command_describe tool).");
        }

        if (Catalog is not null && !Catalog.IsAvailable(commandId))
        {
            var suggestions = Catalog.FindCloseMatches(commandId);
            return Fail(
                "CommandNotFound",
                $"Unknown command id '{commandId}'."
                + (suggestions.Count > 0 ? $" Close matches: {string.Join(", ", suggestions)}." : string.Empty)
                + " Run command_describe to list valid ids.");
        }

        try
        {
            var response = await Client.RequestAsync(
                commandId,
                input is { ValueKind: JsonValueKind.Object } ? input.Value : Json.SerializeToElement(new { }),
                cancellation).ConfigureAwait(false);
            return response.Ok ? Ok(response) : Fail(response.Error ?? "CommandFailed", response.Message);
        }
        catch (EditorNotRunningException)
        {
            return Fail("EditorOffline", "The Tesseract2D editor is not running; start it and retry (the tool list may be stale — restart the MCP server once the editor is up).");
        }
        catch (BridgeException exception)
        {
            return Fail("BridgeError", exception.Message);
        }
    }

    /// <summary>Batch dispatch: one editor-side command.batch when available, else sequential client-side.</summary>
    [Description("Run several editor commands in one call. requests is an array of {\"command\": \"<id>\", \"input\": {…}} objects. Uses the editor's native command.batch when the editor exposes it; otherwise executes the requests sequentially client-side, stopping at the first failure. Prefer this over repeated dispatch calls when building several entities or components at once.")]
    public async Task<CallToolResult> Batch(
        [Description("Array of request objects: [{ \"command\": \"entity.add\", \"input\": { \"name\": \"Enemy\" } }, …]")] JsonElement requests,
        CancellationToken cancellation)
    {
        if (requests.ValueKind != JsonValueKind.Array)
        {
            return Fail("InvalidRequest", "The 'requests' argument must be a JSON array of {\"command\": …, \"input\": {…}} objects.");
        }

        var items = requests.Clone();
        if (Catalog is not null && Catalog.IsAvailable(BatchCommandId))
        {
            try
            {
                var response = await Client.RequestAsync(BatchCommandId, Json.SerializeToElement(new { requests = items }), cancellation).ConfigureAwait(false);
                return response.Ok ? Ok(response) : Fail(response.Error ?? "CommandFailed", response.Message + " (command.batch failed; run the requests individually with t2d_dispatch to avoid double-applying a partially executed batch.)");
            }
            catch (BridgeException exception)
            {
                return Fail("BridgeError", exception.Message);
            }
        }

        var results = new List<object>();
        var index = 0;
        foreach (var request in items.EnumerateArray())
        {
            var requestId = request.ValueKind == JsonValueKind.Object && request.TryGetProperty("command", out var commandElement) && commandElement.ValueKind == JsonValueKind.String
                ? commandElement.GetString()
                : request.ValueKind == JsonValueKind.Object && request.TryGetProperty("commandId", out var commandIdElement) && commandIdElement.ValueKind == JsonValueKind.String
                    ? commandIdElement.GetString()
                    : null;
            if (string.IsNullOrWhiteSpace(requestId))
            {
                return Fail("InvalidRequest", $"Request #{index} has no 'command' string property.");
            }

            var input = request.ValueKind == JsonValueKind.Object && request.TryGetProperty("input", out var inputElement) && inputElement.ValueKind == JsonValueKind.Object
                ? inputElement.Clone()
                : Json.SerializeToElement(new { });

            try
            {
                var response = await Client.RequestAsync(requestId!, input, cancellation).ConfigureAwait(false);
                if (!response.Ok)
                {
                    return Fail(
                        response.Error ?? "CommandFailed",
                        $"Request #{index} ({requestId}) failed: {response.Message}. {results.Count} of {items.GetArrayLength()} requests completed before the failure.");
                }

                results.Add(new { command = requestId, ok = true, output = response.Output });
            }
            catch (BridgeException exception)
            {
                return Fail("BridgeError", $"Request #{index} ({requestId}) could not be dispatched: {exception.Message}");
            }

            index++;
        }

        return Text(JsonSerializer.Serialize(new { executed = results.Count, results }, Json.Indented));
    }

    /// <summary>Catalog dump for discovery inside MCP sessions.</summary>
    [Description("List every command the connected Tesseract2D editor exposes (id, title, mutability), optionally filtered by an id prefix such as 'scene.' or 'map.'. Use this to discover valid ids and input shapes for t2d_dispatch.")]
    public async Task<CallToolResult> CommandDescribeTool(
        [Description("Optional command-id prefix filter, e.g. 'entity.' or 'build.jobs.'")] string? prefix,
        CancellationToken cancellation)
    {
        try
        {
            var response = await Client.RequestAsync("command.describe", "{}", cancellation).ConfigureAwait(false);
            if (!response.Ok || response.Output is null)
            {
                return Fail(response.Error ?? "CommandFailed", response.Message);
            }

            var catalog = CommandCatalogSnapshot.Parse(response.Output.Value);
            var entries = catalog.Commands
                .Where(command => string.IsNullOrEmpty(prefix) || command.Id.StartsWith(prefix, StringComparison.Ordinal))
                .Select(command => new
                {
                    id = command.Id,
                    title = command.Title,
                    mutatesScene = command.MutatesScene,
                    undoable = command.Undoable,
                    requiresEditorMode = command.RequiresEditorMode,
                    inputSchema = ParseSchema(command.InputSchemaJson),
                });

            return Text(JsonSerializer.Serialize(entries, Json.Indented));
        }
        catch (BridgeException exception)
        {
            return Fail("EditorOffline", exception.Message);
        }
    }

    // ---------------------------------------------------------------------
    // Curated tools (each backing command id is verified against the
    // Editor.Backend registrations; graceful-degradation is applied by
    // ToolCatalog when the editor does not list a command).
    // ---------------------------------------------------------------------

    /// <summary>Lists the scenes in the open project.</summary>
    [Description("List the scenes of the project open in the Tesseract2D editor. Read-only; use scene_activate to switch scenes.")]
    public async Task<CallToolResult> SceneList(CancellationToken cancellation)
        => await Run("scene.list", cancellation).ConfigureAwait(false);

    /// <summary>Activates a scene by path.</summary>
    [Description("Activate (open for editing) the scene at the given project-relative path, e.g. 'Scenes/Level01.scene'. Use scene_list to find valid paths.")]
    public async Task<CallToolResult> SceneActivate(
        [Description("Project-relative scene path, e.g. 'Scenes/Level01.scene'")] string scenePath,
        CancellationToken cancellation)
        => await Run("scene.activate", new { scenePath }, cancellation).ConfigureAwait(false);

    /// <summary>Saves the active scene.</summary>
    [Description("Save the currently active scene to disk. Call after a series of entity/component/property edits to persist them.")]
    public async Task<CallToolResult> SceneSave(CancellationToken cancellation)
        => await Run("scene.save", cancellation).ConfigureAwait(false);

    /// <summary>Creates a new empty scene file (editor catalogs that list scene.create).</summary>
    [Description("Create a new empty scene file in the open project, e.g. 'Scenes/Level02.scene'. The new scene is NOT opened — follow with scene_activate. Only available when the editor's catalog lists 'scene.create'; otherwise the tool is hidden from the tool list.")]
    public async Task<CallToolResult> SceneCreate(
        [Description("Project-relative scene path ending in .scene, e.g. 'Scenes/Level02.scene'")] string path,
        [Description("Overwrite an existing scene file at the same path")] bool overwrite = false,
        CancellationToken cancellation = default)
        => await Run("scene.create", overwrite ? new { path, overwrite } : new { path }, cancellation).ConfigureAwait(false);

    /// <summary>Adds an entity to the scene hierarchy.</summary>
    [Description("Add a new entity to the active scene hierarchy, optionally under a parent. Returns the created entity (including its id, which you need for entity_rename/entity_delete/component_add/property_set).")]
    public async Task<CallToolResult> EntityAdd(
        [Description("Name of the new entity, e.g. 'Goblin'")] string name,
        [Description("Optional parent entity id; omit to add at the hierarchy root")] string? parentId,
        CancellationToken cancellation)
        => await Run("entity.add", parentId is null ? new { name } : new { name, parentId }, cancellation).ConfigureAwait(false);

    /// <summary>Deletes an entity.</summary>
    [Description("Delete an entity (and its subtree) from the active scene by id.")]
    public async Task<CallToolResult> EntityDelete(
        [Description("Id of the entity to delete")] string id,
        CancellationToken cancellation)
        => await Run("entity.delete", new { id }, cancellation).ConfigureAwait(false);

    /// <summary>Renames an entity.</summary>
    [Description("Rename an entity in the active scene.")]
    public async Task<CallToolResult> EntityRename(
        [Description("Id of the entity to rename")] string id,
        [Description("New entity name")] string name,
        CancellationToken cancellation)
        => await Run("entity.rename", new { id, name }, cancellation).ConfigureAwait(false);

    /// <summary>Reparents an entity.</summary>
    [Description("Move an entity under a new parent in the scene hierarchy. parentId is required by the editor; pass the target parent's entity id.")]
    public async Task<CallToolResult> EntityReparent(
        [Description("Id of the entity to move")] string id,
        [Description("Id of the new parent entity")] string parentId,
        CancellationToken cancellation)
        => await Run("entity.reparent", new { id, parentId }, cancellation).ConfigureAwait(false);

    /// <summary>Lists available component types.</summary>
    [Description("List the component types that can be attached to entities (the set registered in the project). Use with component_add.")]
    public async Task<CallToolResult> ComponentTypesList(CancellationToken cancellation)
        => await Run("component.types.list", cancellation).ConfigureAwait(false);

    /// <summary>Attaches a component.</summary>
    [Description("Attach a component type (from component_types_list) to an entity. After this, use property_describe + property_set to configure it.")]
    public async Task<CallToolResult> ComponentAdd(
        [Description("Target entity id")] string entityId,
        [Description("Component type name, e.g. 'Transform' or 'SpriteRenderer'")] string componentType,
        CancellationToken cancellation)
        => await Run("component.add", new { entityId, componentType }, cancellation).ConfigureAwait(false);

    /// <summary>Removes a component.</summary>
    [Description("Remove a component type from an entity.")]
    public async Task<CallToolResult> ComponentRemove(
        [Description("Target entity id")] string entityId,
        [Description("Component type name to remove")] string componentType,
        CancellationToken cancellation)
        => await Run("component.remove", new { entityId, componentType }, cancellation).ConfigureAwait(false);

    /// <summary>Describes a component's property schema.</summary>
    [Description("Describe the editable property schema of a component type (names, types, defaults). Call before property_get/property_set to learn valid property names.")]
    public async Task<CallToolResult> PropertyDescribe(
        [Description("Component type name, e.g. 'Transform'")] string typeName,
        CancellationToken cancellation)
        => await Run("property.describe", new { typeName }, cancellation).ConfigureAwait(false);

    /// <summary>Reads a property value.</summary>
    [Description("Read one property value from a component on an entity. Use property_describe first for valid names; the entity card's own properties live under the 'GameObject' component type.")]
    public async Task<CallToolResult> PropertyGet(
        [Description("Target entity id")] string entityId,
        [Description("Component type name owning the property")] string componentTypeName,
        [Description("Property name")] string propertyName,
        CancellationToken cancellation)
        => await Run("property.get", new { entityId, componentTypeName, propertyName }, cancellation).ConfigureAwait(false);

    /// <summary>Sets a property value.</summary>
    [Description("Set one property value on a component of an entity. rawValue is the raw serialized value as a string (e.g. \"0.5\", \"true\", \"Red\"). Marks the scene dirty.")]
    public async Task<CallToolResult> PropertySet(
        [Description("Target entity id")] string entityId,
        [Description("Component type name owning the property")] string componentTypeName,
        [Description("Property name")] string propertyName,
        [Description("New value as raw text, e.g. '0.5', 'true', 'A_RED'")] string rawValue,
        CancellationToken cancellation)
        => await Run("property.set", new { entityId, componentTypeName, propertyName, rawValue }, cancellation).ConfigureAwait(false);

    /// <summary>Creates a tilemap.</summary>
    [Description("Create a new tilemap in the project. Defaults to 25×19 tiles; pass mapName to control its name. Use map_resize to change size later.")]
    public async Task<CallToolResult> MapCreate(
        [Description("Map width in tiles")] int width,
        [Description("Map height in tiles")] int height,
        [Description("Optional map name")] string? mapName,
        CancellationToken cancellation)
        => await Run("map.create", mapName is null ? new { width, height } : new { mapName, width, height }, cancellation).ConfigureAwait(false);

    /// <summary>Resizes a tilemap.</summary>
    [Description("Resize an existing tilemap by name (map_list / map.list in the editor lists names). Existing tile data is preserved where it fits.")]
    public async Task<CallToolResult> MapResize(
        [Description("Name of the map to resize")] string mapName,
        [Description("New width in tiles")] int width,
        [Description("New height in tiles")] int height,
        CancellationToken cancellation)
        => await Run("map.resize", new { mapName, width, height }, cancellation).ConfigureAwait(false);

    /// <summary>Lists prefabs.</summary>
    [Description("List the .prefab assets of the project (project-relative paths). Use prefab_instantiate with one of the returned paths.")]
    public async Task<CallToolResult> PrefabList(CancellationToken cancellation)
        => await Run("prefab.list", cancellation).ConfigureAwait(false);

    /// <summary>Creates a prefab from an entity.</summary>
    [Description("Turn an existing entity in the active scene into a .prefab asset (requires editor mode). Returns the prefab path for later prefab_instantiate calls.")]
    public async Task<CallToolResult> PrefabCreate(
        [Description("Id of the entity to save as a prefab")] string entityId,
        [Description("Optional prefab name; defaults to the entity name")] string? name,
        CancellationToken cancellation)
        => await Run("prefab.create", name is null ? new { entityId } : new { entityId, name }, cancellation).ConfigureAwait(false);

    /// <summary>Instantiates a prefab.</summary>
    [Description("Instantiate a .prefab asset into the active scene (requires editor mode), optionally under a parent entity.")]
    public async Task<CallToolResult> PrefabInstantiate(
        [Description("Project-relative prefab path from prefab_list, e.g. 'Prefabs/Enemy.prefab'")] string path,
        [Description("Optional parent entity id; omit to instantiate at the hierarchy root")] string? parentId,
        CancellationToken cancellation)
        => await Run("prefab.instantiate", parentId is null ? new { path } : new { path, parentId }, cancellation).ConfigureAwait(false);

    /// <summary>Lists project files.</summary>
    [Description("List files and folders of the open project, optionally under a relative path ('' or omit for the project root). Read-only.")]
    public async Task<CallToolResult> FilesList(
        [Description("Optional project-relative directory to list; omit for the root")] string? relativePath,
        CancellationToken cancellation)
        => await Run("files.list", relativePath is null ? new { } : new { relativePath }, cancellation).ConfigureAwait(false);

    /// <summary>Creates or overwrites a project file.</summary>
    [Description("Create (or overwrite) a text file in the open project. For code scripts prefer files_create_script, which stamps the editor's templates.")]
    public async Task<CallToolResult> FilesCreateFile(
        [Description("Project-relative file path, e.g. 'Scenes/README.md'")] string relativePath,
        [Description("File contents as text; omit for an empty file")] string? contents,
        CancellationToken cancellation)
        => await Run("files.createFile", contents is null ? new { relativePath } : new { relativePath, contents }, cancellation).ConfigureAwait(false);

    /// <summary>Creates a script from an editor template.</summary>
    [Description("Create a script/asset from an editor template. kind is one of: Script, Component, DataComponent, SystemComponent, Manager, Font, Effect, LightingEffect, ShaderGraph, ShaderGraphLitDirectional, ShaderGraphLitLightMap. className is the type or asset name.")]
    public async Task<CallToolResult> FilesCreateScript(
        [Description("Project-relative destination directory, e.g. 'Scripts/Enemies'")] string relativePath,
        [Description("Template kind (see description)")] string kind,
        [Description("Class or asset name, e.g. 'GoblinChaser'")] string className,
        CancellationToken cancellation)
        => await Run("files.createScript", new { relativePath, kind, className }, cancellation).ConfigureAwait(false);

    /// <summary>Starts a build job.</summary>
    [Description("Start an asynchronous build job (requires editor mode). kind is 'package' (full build, optional build target such as 'desktopgl') or 'scripts' (script compilation). Returns a job id for build_jobs_status.")]
    public async Task<CallToolResult> BuildJobsStart(
        [Description("'package' or 'scripts'")] string kind,
        [Description("Optional build target for 'package' builds, e.g. 'desktopgl'")] string? target,
        CancellationToken cancellation)
        => await Run("build.jobs.start", target is null ? new { kind } : new { kind, target }, cancellation).ConfigureAwait(false);

    /// <summary>Reads build job status.</summary>
    [Description("Report the running or last build job (state, stage, errors). Pass the job id from build_jobs_start, or omit it for the current job.")]
    public async Task<CallToolResult> BuildJobsStatus(
        [Description("Optional job id from build_jobs_start; omit for the current/last job")] string? jobId,
        CancellationToken cancellation)
        => await Run("build.jobs.status", jobId is null ? new { } : new { jobId }, cancellation).ConfigureAwait(false);

    /// <summary>Opens a project.</summary>
    [Description("Open a Tesseract2D project folder in the editor (absolute path). Run this first when the editor has no project loaded.")]
    public async Task<CallToolResult> ProjectOpen(
        [Description("Absolute path of the project folder to open")] string rootPath,
        CancellationToken cancellation)
        => await Run("project.open", new { rootPath }, cancellation).ConfigureAwait(false);

    /// <summary>Lists recently opened projects.</summary>
    [Description("List the editor's recently opened projects (paths + metadata). Handy to discover a valid rootPath for project_open.")]
    public async Task<CallToolResult> ProjectRecent(CancellationToken cancellation)
        => await Run("project.recent", cancellation).ConfigureAwait(false);

    /// <summary>Lists managers and systems of the scene.</summary>
    [Description("List the scene managers and systems registered on the active scene (Managers & Systems panel data). Read-only.")]
    public async Task<CallToolResult> LifecycleList(CancellationToken cancellation)
        => await Run("lifecycle.list", cancellation).ConfigureAwait(false);

    /// <summary>Reports dirty state (newer editor builds).</summary>
    [Description("Report whether the active scene has unsaved changes. Only available when the editor's catalog lists 'project.dirty.get'; otherwise the tool is hidden.")]
    public async Task<CallToolResult> ProjectDirtyGet(CancellationToken cancellation)
        => await Run("project.dirty.get", cancellation).ConfigureAwait(false);

    /// <summary>Captures the viewport (newer editor builds).</summary>
    [Description("Capture the editor viewport as an image. Only available when the editor's catalog lists 'viewport.screenshot'; otherwise the tool is hidden.")]
    public async Task<CallToolResult> ViewportScreenshot(CancellationToken cancellation)
        => await Run("viewport.screenshot", cancellation).ConfigureAwait(false);

    /// <summary>Runs undo (newer editor builds).</summary>
    [Description("Undo the last editor operation. Only available when the editor's catalog lists 'undo.execute'; otherwise the tool is hidden.")]
    public async Task<CallToolResult> UndoExecute(CancellationToken cancellation)
        => await Run("undo.execute", cancellation).ConfigureAwait(false);

    /// <summary>Runs redo (newer editor builds).</summary>
    [Description("Redo the last undone editor operation. Only available when the editor's catalog lists 'redo.execute'; otherwise the tool is hidden.")]
    public async Task<CallToolResult> RedoExecute(CancellationToken cancellation)
        => await Run("redo.execute", cancellation).ConfigureAwait(false);

    // ---------------------------------------------------------------------
    // Shared plumbing
    // ---------------------------------------------------------------------

    /// <summary>Parses the editor's schema strings; falls back to the raw string when unparsable.</summary>
    private static object ParseSchema(string schemaJson)
    {
        try
        {
            return Json.Deserialize<JsonElement>(schemaJson) is { ValueKind: JsonValueKind.Object } schema ? schema : schemaJson;
        }
        catch (JsonException)
        {
            return schemaJson;
        }
    }

    /// <summary>Dispatches a curated command and maps the response (or transport failure) to a tool result.</summary>
    private async Task<CallToolResult> Run(string commandId, CancellationToken cancellation)
        => await Run(commandId, Json.SerializeToElement(new { }), cancellation).ConfigureAwait(false);

    private async Task<CallToolResult> Run(string commandId, object input, CancellationToken cancellation)
        => await Run(commandId, Json.SerializeToElement(input), cancellation).ConfigureAwait(false);

    private async Task<CallToolResult> Run(string commandId, JsonElement input, CancellationToken cancellation)
    {
        try
        {
            var response = await Client.RequestAsync(commandId, input, cancellation).ConfigureAwait(false);
            return response.Ok ? Ok(response) : Fail(response.Error ?? "CommandFailed", response.Message);
        }
        catch (EditorNotRunningException)
        {
            return Fail("EditorOffline", "The Tesseract2D editor is not running; start it and retry (the tool list may be stale — restart the MCP server once the editor is up).");
        }
        catch (BridgeException exception)
        {
            return Fail("BridgeError", exception.Message);
        }
    }

    /// <summary>Success result carrying the command's raw output JSON.</summary>
    private static CallToolResult Ok(PipeResponse response)
        => Text(response.Output is { } output ? JsonSerializer.Serialize(output, Json.Indented) : "{}");

    /// <summary>Plain text result.</summary>
    private static CallToolResult Text(string text)
        => new()
        {
            Content = [new TextContentBlock { Text = text }],
        };

    /// <summary>Failure result carrying a structured JSON error for the agent.</summary>
    private static CallToolResult Fail(string error, string? message)
        => new()
        {
            IsError = true,
            Content =
            [
                new TextContentBlock
                {
                    Text = JsonSerializer.Serialize(
                        new { ok = false, error, message = message ?? "Command failed." },
                        Json.Camel),
                },
            ],
        };
}
