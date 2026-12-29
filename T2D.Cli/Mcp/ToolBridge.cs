using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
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
///
/// Stale-catalog recovery: the passthrough tools re-probe the catalog lazily
/// (see <see cref="TryRefreshCatalogAsync"/>) when a dispatch is rejected as
/// an unknown command id, so a server started before the editor recovers the
/// passthrough without a restart. Curated tools are registered once at server
/// startup and cannot be re-registered mid-session — restart the MCP server
/// to pick them up.
/// </summary>
public sealed class ToolBridge
{
    private const string BatchCommandId = "command.batch";

    /// <summary>Editor error code for an unregistered command id (Editor.Backend CommandErrors).</summary>
    private const string CommandNotFoundCode = "CommandNotFound";

    /// <summary>
    /// Minimum time between catalog re-probes. Repeated failing calls within
    /// the window reuse the cached snapshot instead of hammering the pipe.
    /// </summary>
    private static readonly TimeSpan ReprobeCooldown = TimeSpan.FromSeconds(5);

    /// <summary>Diagnostic stream for server-side chatter (never stdout — that is MCP protocol space).</summary>
    private static readonly TextWriter Diagnostics = Console.Error;

    private volatile CommandCatalogSnapshot? _catalog;
    private DateTime _lastProbeUtc;
    private readonly object _probeGate = new();

    public ToolBridge(PipeClient client, CommandCatalogSnapshot? catalog)
    {
        Client = client;
        _catalog = catalog;
    }

    /// <summary>The live (or failing) pipe client.</summary>
    public PipeClient Client { get; }

    /// <summary>
    /// The cached command catalog, or null until the editor has answered
    /// <c>command.describe</c> (startup probe or a later re-probe).
    /// </summary>
    public CommandCatalogSnapshot? Catalog => _catalog;

    /// <summary>Whether the editor has answered <c>command.describe</c> at least once.</summary>
    public bool IsEditorReachable => _catalog is not null;

    /// <summary>Whether a curated tool backed by the given command id should be registered.</summary>
    public bool IsCommandAvailable(string commandId)
        => _catalog is not null && _catalog.IsAvailable(commandId);

    /// <summary>
    /// Connects and loads the catalog once. Never throws: an offline editor is
    /// a supported state for the MCP server (it still serves the passthrough).
    ///
    /// The probe uses a SHORT connect timeout and retries a few times with a
    /// short backoff (ISS-001/009): on a fresh MCP session the first connect
    /// can land while the editor-side single pipe instance is still recycling
    /// (the previous MCP client's connection just dropped) — a single failed
    /// probe used to leave the session without curated tools for its whole
    /// lifetime. Total worst case stays ~2–3 s so the stdio handshake is not
    /// stalled noticeably. No failure state is cached: on give-up a FRESH
    /// client is kept and later requests use the default timeout, so a
    /// slow-to-start editor still gets answered once it comes up.
    /// </summary>
    public static ToolBridge Connect(
        int probeConnectTimeoutMs = 500,
        int maxAttempts = 4,
        int retryDelayMs = 300)
    {
        string? lastError = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var probe = new PipeClient(PipeClient.ResolvePipeName(), probeConnectTimeoutMs);
            try
            {
                var catalog = BridgeConnect.DescribeAsync(probe).GetAwaiter().GetResult();
                Diagnostics.WriteLine($"[t2d] editor bridge connected on probe attempt {attempt}; {catalog.Commands.Count} commands in catalog.");
                return new ToolBridge(probe, catalog);
            }
            catch (BridgeException exception)
            {
                probe.Dispose();
                lastError = exception.Message;
                if (attempt < maxAttempts)
                {
                    Diagnostics.WriteLine($"[t2d] editor bridge probe attempt {attempt}/{maxAttempts} failed ({exception.Message}); retrying in {retryDelayMs} ms.");
                    Task.Delay(retryDelayMs).GetAwaiter().GetResult();
                }
            }
        }

        Diagnostics.WriteLine($"[t2d] editor bridge not reachable after {maxAttempts} probe attempts: {lastError}");
        Diagnostics.WriteLine("[t2d] Serving only t2d_dispatch / t2d_batch / editor_status until the editor is started (editor_status reports the live state; curated tools reappear after restarting the MCP server).");
        return new ToolBridge(new PipeClient(PipeClient.ResolvePipeName(), PipeClient.DefaultConnectTimeoutMs), catalog: null);
    }

    // ---------------------------------------------------------------------
    // Bridge status probe (always registered — see ToolCatalog)
    // ---------------------------------------------------------------------

    /// <summary>
    /// Reports the bridge's live state (ISS-001 fix support): whether a pipe
    /// client is connected, whether the command catalog was ever loaded, and —
    /// when the editor answers — the editor-side status (project open,
    /// simulation mode, dirty). Zero side effects on both sides; the editor
    /// command 'editor.status' is registered by the dispatcher itself. When the
    /// editor is unreachable the tool SUCCEEDS with editorRunning=false plus
    /// the connection-state hint, so agents get an actionable ping instead of
    /// an opaque invocation error.
    /// </summary>
    [Description("Ping the Tesseract2D editor bridge. Zero side effects. Reports the bridge/pipe state (pipe name, client connected, catalog loaded/size) and, when the editor is running, the editor state (project open, project root/name, simulation mode, dirty, undo). editorRunning=false means the editor process is not reachable on the pipe — start the editor and retry; the other tools only work when editorRunning is true.")]
    public async Task<CallToolResult> EditorStatus(CancellationToken cancellation = default)
    {
        var catalog = Catalog;
        var status = new Dictionary<string, object?>
        {
            ["pipe"] = Client.PipeName,
            ["clientConnected"] = Client.IsConnected,
            ["catalogLoaded"] = catalog is not null,
            ["catalogCommands"] = catalog?.Commands.Count,
            ["editorRunning"] = false,
        };
        try
        {
            var response = await Client.RequestAsync("editor.status", Json.SerializeToElement(new { }), cancellation).ConfigureAwait(false);
            if (response.Ok && response.Output is { } output && output.ValueKind == JsonValueKind.Object)
            {
                status["editorRunning"] = true;
                foreach (var property in output.EnumerateObject())
                {
                    status[property.Name] = property.Value.Clone();
                }
            }
            else
            {
                status["editorRunning"] = response.Ok;
                status["editorError"] = $"{response.Error ?? "CommandFailed"}: {response.Message} (the editor answered but does not expose 'editor.status' — it may be an older editor build).";
            }
        }
        catch (EditorNotRunningException exception)
        {
            status["hint"] = exception.Message;
        }
        catch (BridgeException exception)
        {
            status["hint"] = exception.Message;
        }

        // Read after the request attempt so it reflects the live pipe state.
        status["clientConnected"] = Client.IsConnected;
        status["catalogLoaded"] = Catalog is not null;
        status["catalogCommands"] = Catalog?.Commands.Count;
        return Text(JsonSerializer.Serialize(status, Json.Indented));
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

        // Local validation may run against a stale or missing snapshot: re-probe
        // once (cooldown-gated) before reporting the id as unknown. When the
        // snapshot is still unavailable after the probe, skip local validation
        // and let the editor decide (it is the authority on valid ids).
        if (!IsCommandAvailable(commandId)
            && !(await TryRefreshCatalogAsync(cancellation).ConfigureAwait(false)
                && IsCommandAvailable(commandId))
            && Catalog is not null)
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
            var response = await RequestAsync(commandId, input, cancellation).ConfigureAwait(false);
            if (IsUnknownCommand(response))
            {
                // The editor rejected an id the local snapshot accepted (or the
                // snapshot was unavailable): re-probe once (cooldown-gated — it
                // may have just run for pre-validation) and retry a single time.
                await TryRefreshCatalogAsync(cancellation).ConfigureAwait(false);
                response = await RequestAsync(commandId, input, cancellation).ConfigureAwait(false);
            }
            return response.Ok ? Ok(response) : Fail(response.Error ?? "CommandFailed", response.Message);
        }
        catch (EditorNotRunningException)
        {
            return Fail("EditorOffline", "The Tesseract2D editor is not running; start it and retry (the catalog re-probes automatically on the next call; curated tools reappear after restarting the MCP server).");
        }
        catch (BridgeException exception)
        {
            return Fail("BridgeError", exception.Message);
        }
    }

    /// <summary>Requests one command; factored out so the stale-catalog retry reuses the exact input.</summary>
    private Task<PipeResponse> RequestAsync(string commandId, JsonElement? input, CancellationToken cancellation)
        => Client.RequestAsync(
            commandId,
            input is { ValueKind: JsonValueKind.Object } ? input.Value : Json.SerializeToElement(new { }),
            cancellation);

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
        var batchAvailable = Catalog is not null && Catalog.IsAvailable(BatchCommandId);
        if (!batchAvailable && await TryRefreshCatalogAsync(cancellation).ConfigureAwait(false))
        {
            batchAvailable = Catalog is not null && Catalog.IsAvailable(BatchCommandId);
        }
        if (batchAvailable)
        {
            try
            {
                var response = await Client.RequestAsync(BatchCommandId, Json.SerializeToElement(new { requests = items }), cancellation).ConfigureAwait(false);
                return response.Ok ? Ok(response) : Fail(response.Error ?? "CommandFailed", response.Message + " (command.batch failed; run the requests individually with t2d_dispatch to avoid double-applying a partially executed batch.)");
            }
            catch (EditorNotRunningException)
            {
                return Fail("EditorOffline", "The Tesseract2D editor is not running; start it and retry (nothing was executed — the batch never reached the editor).");
            }
            catch (BridgeException exception)
            {
                return Fail("BridgeError", exception.Message);
            }
        }

        // No re-probe/retry inside this sequential fallback: a mid-batch retry
        // could double-apply requests the editor already executed.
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
            catch (EditorNotRunningException)
            {
                return Fail("EditorOffline", $"Request #{index} ({requestId}) could not be dispatched: the editor is not running; start it and retry ({results.Count} of {items.GetArrayLength()} requests completed before the failure).");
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
        [Description("Optional command-id prefix filter, e.g. 'entity.' or 'build.jobs.'")] string? prefix = null,
        CancellationToken cancellation = default)
    {
        try
        {
            var response = await Client.RequestAsync("command.describe", "{}", cancellation).ConfigureAwait(false);
            if (!response.Ok || response.Output is null)
            {
                return Fail(response.Error ?? "CommandFailed", response.Message);
            }

            var catalog = CommandCatalogSnapshot.Parse(response.Output.Value);
            // This tool re-reads the live catalog on every call anyway; sync the
            // cached snapshot so IsCommandAvailable/IsEditorReachable follow it.
            _catalog = catalog;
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

    /// <summary>Hard-reloads the active scene from disk.</summary>
    [Description("Hard-reload the currently active scene from disk (re-activates the active scene path). Discards unsaved editor state — call scene_save first if unsaved edits must be kept.")]
    public async Task<CallToolResult> SceneReload(CancellationToken cancellation)
        => await Run("scene.reload", cancellation).ConfigureAwait(false);

    /// <summary>Reads the active scene's entity hierarchy.</summary>
    [Description("Read the active scene's entity hierarchy (entity ids, names, parents, enabled state). Read-only; use entity ids with property_get / gameevent_set.")]
    public async Task<CallToolResult> HierarchyGet(CancellationToken cancellation)
        => await Run("hierarchy.refresh", cancellation).ConfigureAwait(false);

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
        [Description("Optional parent entity id; omit to add at the hierarchy root")] string? parentId = null,
        CancellationToken cancellation = default)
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
        [Description("Optional map name")] string? mapName = null,
        CancellationToken cancellation = default)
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
        [Description("Optional prefab name; defaults to the entity name")] string? name = null,
        CancellationToken cancellation = default)
        => await Run("prefab.create", name is null ? new { entityId } : new { entityId, name }, cancellation).ConfigureAwait(false);

    /// <summary>Instantiates a prefab.</summary>
    [Description("Instantiate a .prefab asset into the active scene (requires editor mode), optionally under a parent entity.")]
    public async Task<CallToolResult> PrefabInstantiate(
        [Description("Project-relative prefab path from prefab_list, e.g. 'Prefabs/Enemy.prefab'")] string path,
        [Description("Optional parent entity id; omit to instantiate at the hierarchy root")] string? parentId = null,
        CancellationToken cancellation = default)
        => await Run("prefab.instantiate", parentId is null ? new { path } : new { path, parentId }, cancellation).ConfigureAwait(false);

    /// <summary>Lists project files.</summary>
    [Description("List files and folders of the open project, optionally under a relative path ('' or omit for the project root). Read-only.")]
    public async Task<CallToolResult> FilesList(
        [Description("Optional project-relative directory to list; omit for the root")] string? relativePath = null,
        CancellationToken cancellation = default)
        => await Run("files.list", relativePath is null ? new { } : new { relativePath }, cancellation).ConfigureAwait(false);

    /// <summary>Creates or overwrites a project file.</summary>
    [Description("Create (or overwrite) a text file in the open project. For code scripts prefer files_create_script, which stamps the editor's templates.")]
    public async Task<CallToolResult> FilesCreateFile(
        [Description("Project-relative file path, e.g. 'Scenes/README.md'")] string relativePath,
        [Description("File contents as text; omit for an empty file")] string? contents = null,
        CancellationToken cancellation = default)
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
        [Description("Optional build target for 'package' builds, e.g. 'desktopgl'")] string? target = null,
        CancellationToken cancellation = default)
        => await Run("build.jobs.start", target is null ? new { kind } : new { kind, target }, cancellation).ConfigureAwait(false);

    /// <summary>Reads build job status.</summary>
    [Description("Report the running or last build job (state, stage, errors). Pass the job id from build_jobs_start, or omit it for the current job.")]
    public async Task<CallToolResult> BuildJobsStatus(
        [Description("Optional job id from build_jobs_start; omit for the current/last job")] string? jobId = null,
        CancellationToken cancellation = default)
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
    [Description("Capture the editor viewport as an image and write it to a scratch PNG file. Optional 'options' object: scale (number, 0.1-1.0, default 1.0) downsizes the saved file; includeThumbnail (default false) additionally embeds a small base64 PNG thumbnail (max 256px long side) in the result. Only available when the editor's catalog lists 'viewport.screenshot'; otherwise the tool is hidden.")]
    public async Task<CallToolResult> ViewportScreenshot(
        [Description("Downscale/thumbnail options; omit for the default behavior (full-resolution file, no thumbnail).")]
        ViewportScreenshotOptions? options = null,
        CancellationToken cancellation = default)
    {
        var requested = options ?? new ViewportScreenshotOptions();

        // Exact default shape: an options-less call sends the same bare {} the
        // parameterless wrapper sent before scale/thumbnail existed.
        object input = requested.Scale == 1.0 && !requested.IncludeThumbnail
            ? new { }
            : new { scale = requested.Scale, includeThumbnail = requested.IncludeThumbnail };

        return await Run("viewport.screenshot", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Runs undo (newer editor builds).</summary>
    [Description("Undo the last editor operation. Only available when the editor's catalog lists 'undo.execute'; otherwise the tool is hidden.")]
    public async Task<CallToolResult> UndoExecute(CancellationToken cancellation)
        => await Run("undo.execute", cancellation).ConfigureAwait(false);

    /// <summary>Runs redo (newer editor builds).</summary>
    [Description("Redo the last undone editor operation. Only available when the editor's catalog lists 'redo.execute'; otherwise the tool is hidden.")]
    public async Task<CallToolResult> RedoExecute(CancellationToken cancellation)
        => await Run("redo.execute", cancellation).ConfigureAwait(false);

    // ---------------------------------------------------------------------
    // Curated tools — spritesheets (Editor.Backend/Spritesheets/SpritesheetCommands.cs)
    // ---------------------------------------------------------------------

    /// <summary>Lists the project's spritesheet assets.</summary>
    [Description("List the spritesheet assets of the open project (project-relative paths + metadata). Read-only.")]
    public async Task<CallToolResult> SpritesheetList(CancellationToken cancellation)
        => await Run("spritesheet.list", cancellation).ConfigureAwait(false);

    /// <summary>Reads one spritesheet asset.</summary>
    [Description("Read one spritesheet asset (name, texture, cell grid, slices) by its project-relative path from spritesheet_list. Read-only.")]
    public async Task<CallToolResult> SpritesheetGet(
        [Description("Project-relative spritesheet path, e.g. 'Sprites/Hero.spritesheet'")] string path,
        CancellationToken cancellation)
        => await Run("spritesheet.get", new { path }, cancellation).ConfigureAwait(false);

    /// <summary>Lists texture keys usable for spritesheets.</summary>
    [Description("List the texture assets that can be sliced into spritesheets (project-relative paths). Use a returned path as spritesheet_save's texturePath. Read-only.")]
    public async Task<CallToolResult> SpritesheetTextures(CancellationToken cancellation)
        => await Run("spritesheet.textures", cancellation).ConfigureAwait(false);

    /// <summary>Saves a spritesheet asset.</summary>
    [Description("Create or update a spritesheet asset: a uniform cell grid sliced from one texture. cellWidth/cellHeight are the cell size in pixels; spacing is the gap between cells; margin is the border padding (all in pixels). Returns the created asset path. Wire playback afterwards with animtree_save + animtree_validate.")]
    public async Task<CallToolResult> SpritesheetSave(
        [Description("Spritesheet name, e.g. 'Hero'")] string name,
        [Description("Project-relative texture path from spritesheet_textures")] string texturePath,
        [Description("Cell width in pixels")] int cellWidth,
        [Description("Cell height in pixels")] int cellHeight,
        [Description("Gap between cells in pixels; defaults to 0")] int? spacing = null,
        [Description("Border padding in pixels; defaults to 0")] int? margin = null,
        CancellationToken cancellation = default)
        => await Run("spritesheet.save", new { name, texturePath, cellWidth, cellHeight, spacing = spacing ?? 0, margin = margin ?? 0 }, cancellation).ConfigureAwait(false);

    // ---------------------------------------------------------------------
    // Curated tools — animation trees (Editor.Backend/Graphs/AnimTreeCommands.cs)
    // ---------------------------------------------------------------------

    /// <summary>Lists animation tree assets.</summary>
    [Description("List the animation tree (.animtree) assets of the open project. Read-only.")]
    public async Task<CallToolResult> AnimTreeList(CancellationToken cancellation)
        => await Run("animtree.list", cancellation).ConfigureAwait(false);

    /// <summary>Reads one animation tree.</summary>
    [Description("Read one animation tree (states, transitions, animation clips, cell events) by project-relative path. Use this output as the shape template for animtree_save. Read-only.")]
    public async Task<CallToolResult> AnimTreeGet(
        [Description("Project-relative .animtree path from animtree_list")] string path,
        CancellationToken cancellation)
        => await Run("animtree.get", new { path }, cancellation).ConfigureAwait(false);

    /// <summary>Validates one animation tree.</summary>
    [Description("Validate an animation tree and return its issues (dangling bindings, unreachable states, …). Run right after animtree_save. Read-only.")]
    public async Task<CallToolResult> AnimTreeValidate(
        [Description("Project-relative .animtree path from animtree_list")] string path,
        CancellationToken cancellation)
        => await Run("animtree.validate", new { path }, cancellation).ConfigureAwait(false);

    /// <summary>Saves (creates or replaces) an animation tree.</summary>
    [Description("Save (create or replace) an animation tree state machine. states is an array of { \"id\", \"displayName\"?, \"animationId\"?, \"fps\"?, \"loop\"?, \"speed\"?, \"x\"?, \"y\" }. transitions is an array of { \"fromStateId\", \"toStateId\", \"trigger\"?, \"conditions\"?: [{ \"componentType\", \"propertyName\", \"operator\", \"value\" }], \"exitTimeFraction\"?, \"timerSeconds\"?, \"priority\" }. animations is an optional array of reusable clips: { \"id\", \"sheetPath\", \"frames\": [0,1,2], \"fps\", \"loop\", \"speed\"?, \"cellEvents\"?: [{ \"cellIndex\", \"targetGameObjectId\", \"targetComponentTypeName\", \"methodName\" }], \"x\"?, \"y\"?, \"exposeCellPorts\"? }. Use the JSON returned by animtree_get as the shape template. Follow with animtree_validate; cell-event methods must exist (run scripts_reload_types after creating new scripts).")]
    public async Task<CallToolResult> AnimTreeSave(
        [Description("Animation tree name (saved as '<name>.animtree' unless relativePath is given)")] string name,
        [Description("Id of the state to enter first")] string entryStateId,
        [Description("Array of state objects (see description)")] JsonElement? states = null,
        [Description("Array of transition objects (see description)")] JsonElement? transitions = null,
        [Description("Optional array of reusable animation clip objects (see description)")] JsonElement? animations = null,
        [Description("Optional project-relative .animtree path; omit to let the editor place it by name")] string? relativePath = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["name"] = name,
            ["entryStateId"] = entryStateId,
        };
        JsonNode? statesNode = states is { ValueKind: JsonValueKind.Array } ? JsonNode.Parse(states.Value.GetRawText()) : new JsonArray();
        input["states"] = statesNode;
        JsonNode? transitionsNode = transitions is { ValueKind: JsonValueKind.Array } ? JsonNode.Parse(transitions.Value.GetRawText()) : new JsonArray();
        input["transitions"] = transitionsNode;
        if (animations is { ValueKind: JsonValueKind.Array })
        {
            input["animations"] = JsonNode.Parse(animations.Value.GetRawText());
        }

        if (relativePath is not null)
        {
            input["relativePath"] = relativePath;
        }

        return await Run("animtree.save", input, cancellation).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Curated tools — timelines (Editor.Backend/Timelines/TimelineCommands.cs)
    // ---------------------------------------------------------------------

    /// <summary>Lists timeline assets.</summary>
    [Description("List the timeline (.timeline) assets of the open project. Read-only.")]
    public async Task<CallToolResult> TimelineList(CancellationToken cancellation)
        => await Run("timeline.list", cancellation).ConfigureAwait(false);

    /// <summary>Reads one timeline.</summary>
    [Description("Read one timeline (named chains of wait/event actions) by project-relative path. Use this output as the shape template for timeline_save. Read-only.")]
    public async Task<CallToolResult> TimelineGet(
        [Description("Project-relative .timeline path from timeline_list")] string path,
        CancellationToken cancellation)
        => await Run("timeline.get", new { path }, cancellation).ConfigureAwait(false);

    /// <summary>Saves (creates or replaces) a timeline.</summary>
    [Description("Save (create or replace) a timeline. chains is an array of { \"name\", \"actions\": [...] }; each action is { \"type\": \"wait\" or \"event\", \"seconds\": 0.5 } for waits, or { \"type\": \"event\", \"targetGameObjectId\": \"<entity id>\", \"targetComponentTypeName\": \"<component>\", \"methodName\": \"<void method>\" } for events. Use the JSON returned by timeline_get as the shape template; event methods must exist (run scripts_reload_types after creating new scripts).")]
    public async Task<CallToolResult> TimelineSave(
        [Description("Timeline name (saved as '<name>.timeline' unless relativePath is given)")] string name,
        [Description("Array of chain objects (see description)")] JsonElement? chains = null,
        [Description("Optional project-relative .timeline path; omit to let the editor place it by name")] string? relativePath = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["name"] = name,
        };
        JsonNode? chainsNode = chains is { ValueKind: JsonValueKind.Array } ? JsonNode.Parse(chains.Value.GetRawText()) : new JsonArray();
        input["chains"] = chainsNode;
        if (relativePath is not null)
        {
            input["relativePath"] = relativePath;
        }

        return await Run("timeline.save", input, cancellation).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Curated tools — graphs (Editor.Backend/Graphs/GraphCommands.cs). All
    // graph.* commands mutate .graph asset files, never the scene; only
    // graph.save writes (and emits ProjectFilesChanged).
    // ---------------------------------------------------------------------

    /// <summary>Lists the project's .graph assets.</summary>
    [Description("List the node graph (.graph) assets of the open project (relative paths, names, node/edge counts, parse issues). Includes dialogue and other graphs. Read-only.")]
    public async Task<CallToolResult> GraphList(CancellationToken cancellation)
        => await Run("graph.list", cancellation).ConfigureAwait(false);

    /// <summary>Reads one graph document.</summary>
    [Description("Read one node graph by project-relative path (from graph_list): name, databaseName, nodes with id/type/position/properties plus the ports stamped from their node-type descriptor, and edges as 'nodeId.portId' endpoint keys. Use this output as the shape template for graph_save. Read-only.")]
    public async Task<CallToolResult> GraphGet(
        [Description("Project-relative .graph path from graph_list")] string path,
        CancellationToken cancellation)
        => await Run("graph.get", new { path }, cancellation).ConfigureAwait(false);

    /// <summary>Lists the registered node types.</summary>
    [Description("List every registered node type (id, display name, category, description, input/output ports, properties with types and defaults) — the palette graph_save's node types come from, including 'dialogue.line' and 'dialogue.end'. Use a type's properties array as the template for its properties object in graph_save. Read-only.")]
    public async Task<CallToolResult> GraphNodeTypes(CancellationToken cancellation)
        => await Run("graph.nodeTypes", cancellation).ConfigureAwait(false);

    /// <summary>Validates one .graph.</summary>
    [Description("Validate one .graph by project-relative path and return its issues (unknown node types, duplicate node ids, dangling edges/ports, port type mismatches) with severity/code/message/nodeId. Run after graph_save. Read-only.")]
    public async Task<CallToolResult> GraphValidate(
        [Description("Project-relative .graph path from graph_list")] string path,
        CancellationToken cancellation)
        => await Run("graph.validate", new { path }, cancellation).ConfigureAwait(false);

    /// <summary>Saves (creates or replaces) a node graph.</summary>
    [Description("Save (create or replace) a node graph. nodes is an array of { \"id\", \"type\", \"x\", \"y\", \"properties\": { ... } } — ports are stamped automatically from the node-type descriptor (graph_node_types), so never send inputs/outputs; edges is an array of { \"from\": \"nodeId.portId\", \"to\": \"nodeId.portId\" }. Optional databaseName binds the graph to a database asset (dialogue graphs need this; line nodes read rows by their 'dataId' property). Omit relativePath to create '<name>.graph' under the project's Graphs folder, or pass a path from graph_list to overwrite it. Dialogue authoring: use 'dialogue.line' (properties dataId = a row id in the bound database, onEnter) and 'dialogue.end' nodes; a line's per-choice flow outputs (choice0, choice1, …) derive from the Choices list on its bound row, so author choices as database rows, not nodes — the legacy 'dialogue.choice' node type is migrated away on open. Follow with graph_validate.")]
    public async Task<CallToolResult> GraphSave(
        [Description("Graph name (saved as '<name>.graph' unless relativePath is given)")] string name,
        [Description("Array of node objects (see description); the editor requires the field, so pass an empty array to create a shell graph with no nodes")] JsonElement? nodes = null,
        [Description("Array of edge objects (see description); the editor requires the field, so pass an empty array when there are no edges yet")] JsonElement? edges = null,
        [Description("Optional database asset name the graph binds to (required for dialogue graphs)")] string? databaseName = null,
        [Description("Optional project-relative .graph path; omit to let the editor place it by name")] string? relativePath = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["name"] = name,
        };
        JsonNode? nodesNode = nodes is { ValueKind: JsonValueKind.Array } ? JsonNode.Parse(nodes.Value.GetRawText()) : new JsonArray();
        input["nodes"] = nodesNode;
        JsonNode? edgesNode = edges is { ValueKind: JsonValueKind.Array } ? JsonNode.Parse(edges.Value.GetRawText()) : new JsonArray();
        input["edges"] = edgesNode;
        if (!string.IsNullOrWhiteSpace(databaseName))
        {
            input["databaseName"] = databaseName;
        }
        if (relativePath is not null)
        {
            input["relativePath"] = relativePath;
        }

        return await Run("graph.save", input, cancellation).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Curated tools — dialogue graphs (Editor.Backend/Dialogue/DialogueCommands.cs).
    // The dialogue family is the hooked graph surface: its save derives a line
    // node's per-choice flow outputs from the bound database rows and bakes
    // them into the .graph file, which plain graph.save cannot do.
    // ---------------------------------------------------------------------

    /// <summary>Lists the project's dialogue graphs.</summary>
    [Description("List the dialogue graphs (.graph files whose nodes use dialogue.* node types) of the open project (relative paths, names, node/edge counts, bound database name, parse issues). Read-only.")]
    public async Task<CallToolResult> DialogueList(CancellationToken cancellation)
        => await Run("dialogue.list", cancellation).ConfigureAwait(false);

    /// <summary>Saves (creates or replaces) a dialogue graph with baked choice ports.</summary>
    [Description("Save (create or replace) a dialogue graph through the dialogue tool: this is the graph_save variant whose save derives each 'dialogue.line' node's per-choice flow outputs (choice0, choice1, …) from the Choices list on the row its 'dataId' property binds to, and bakes them into the .graph file — required for authoring choice-branching flows (plain graph_save would leave the choice edges dangling). nodes is an array of { \"id\", \"type\", \"x\", \"y\", \"properties } with 'dialogue.line'/'dialogue.end' types; dataId must be a row AssetID (GUID) that exists in databaseName (stale ids silently render no choice ports); edges is an array of { \"from\": \"nodeId.portId\", \"to\": \"nodeId.portId\" }; a line row with N Choices offers choice0..choiceN-1. databaseName is required (ports derive from its rows; author rows first with database_create + database_row_add + database_row_set). Omit relativePath to create '<name>.graph' under the project's Graphs folder, or pass a path to overwrite it. Follow with graph_validate (ports are baked, so choice edges validate) and graph_get for read-back.")]
    public async Task<CallToolResult> DialogueSave(
        [Description("Graph name (saved as '<name>.graph' unless relativePath is given)")] string name,
        [Description("Bound database asset name; its rows supply the line texts and Choices (required — choice ports derive from its rows)")] string databaseName,
        [Description("Array of node objects (see description)")] JsonElement? nodes = null,
        [Description("Array of edge objects (see description)")] JsonElement? edges = null,
        [Description("Optional project-relative .graph path; omit to let the editor place it by name")] string? relativePath = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["name"] = name,
            ["databaseName"] = databaseName,
        };
        JsonNode? nodesNode = nodes is { ValueKind: JsonValueKind.Array } ? JsonNode.Parse(nodes.Value.GetRawText()) : new JsonArray();
        input["nodes"] = nodesNode;
        JsonNode? edgesNode = edges is { ValueKind: JsonValueKind.Array } ? JsonNode.Parse(edges.Value.GetRawText()) : new JsonArray();
        input["edges"] = edgesNode;
        if (relativePath is not null)
        {
            input["relativePath"] = relativePath;
        }

        return await Run("dialogue.save", input, cancellation).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Curated tools — input actions (Editor.Backend/Input/InputActionCommands.cs)
    // ---------------------------------------------------------------------

    /// <summary>Lists input actions.</summary>
    [Description("List the input actions defined in the project's input config (names, types, bindings, tuning). Read-only.")]
    public async Task<CallToolResult> InputActionsList(
        [Description("Optional alternate input config path; omit for the project default")] string? configPath = null,
        CancellationToken cancellation = default)
        => await Run("input.actions.list", configPath is null ? new { } : new { configPath }, cancellation).ConfigureAwait(false);

    /// <summary>Adds an input action.</summary>
    [Description("Add a new input action. type is 'Button' or 'Axis'; omit for the editor default. Follow with input_binding_add to bind keys/buttons.")]
    public async Task<CallToolResult> InputActionAdd(
        [Description("New action name, e.g. 'Jump'")] string name,
        [Description("'Button' or 'Axis'; omit for the editor default")] string? type = null,
        [Description("Optional alternate input config path; omit for the project default")] string? configPath = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["name"] = name,
        };
        if (type is not null)
        {
            input["type"] = type;
        }

        if (configPath is not null)
        {
            input["configPath"] = configPath;
        }

        return await Run("input.action.add", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Removes an input action.</summary>
    [Description("Remove an input action (and its bindings) by name.")]
    public async Task<CallToolResult> InputActionRemove(
        [Description("Action name to remove")] string name,
        [Description("Optional alternate input config path; omit for the project default")] string? configPath = null,
        CancellationToken cancellation = default)
        => await Run("input.action.remove", configPath is null ? new { name } : new { name, configPath }, cancellation).ConfigureAwait(false);

    /// <summary>Renames an input action.</summary>
    [Description("Rename an input action from one name to another.")]
    public async Task<CallToolResult> InputActionRename(
        [Description("Current action name")] string from,
        [Description("New action name")] string to,
        [Description("Optional alternate input config path; omit for the project default")] string? configPath = null,
        CancellationToken cancellation = default)
        => await Run("input.action.rename", configPath is null ? new { from, to } : new { from, to, configPath }, cancellation).ConfigureAwait(false);

    /// <summary>Changes an input action's type.</summary>
    [Description("Change an input action's type; type is 'Button' or 'Axis'.")]
    public async Task<CallToolResult> InputActionSetType(
        [Description("Action name")] string name,
        [Description("'Button' or 'Axis'")] string type,
        [Description("Optional alternate input config path; omit for the project default")] string? configPath = null,
        CancellationToken cancellation = default)
        => await Run("input.action.setType", configPath is null ? new { name, type } : new { name, type, configPath }, cancellation).ConfigureAwait(false);

    /// <summary>Sets optional tuning on an input action.</summary>
    [Description("Set optional axis tuning on an input action: deadzone (0..1), invert (true/false), sensitivity (multiplier). Omitted values keep their current setting.")]
    public async Task<CallToolResult> InputActionSetProperties(
        [Description("Action name")] string name,
        [Description("Deadzone in the 0..1 range; omit to keep the current value")] float? deadzone = null,
        [Description("Invert the axis; omit to keep the current value")] bool? invert = null,
        [Description("Sensitivity multiplier; omit to keep the current value")] float? sensitivity = null,
        [Description("Optional alternate input config path; omit for the project default")] string? configPath = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["name"] = name,
        };
        if (deadzone is { } deadzoneValue)
        {
            input["deadzone"] = deadzoneValue;
        }

        if (invert is { } invertValue)
        {
            input["invert"] = invertValue;
        }

        if (sensitivity is { } sensitivityValue)
        {
            input["sensitivity"] = sensitivityValue;
        }

        if (configPath is not null)
        {
            input["configPath"] = configPath;
        }

        return await Run("input.action.setProperties", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Adds a binding to an input action.</summary>
    [Description("Bind a key/button/axis to an input action. device is 'Keyboard', 'Mouse' or 'Gamepad'; code is the key/button/axis code (e.g. 'Space', 'MouseButtonLeft', 'A'); sign flips an axis direction (+1/-1, default 1); modifiers are optional key codes held down as a JSON array, e.g. [\"LeftControl\"]. Verify end-to-end with input_monitor_poll.")]
    public async Task<CallToolResult> InputBindingAdd(
        [Description("Action name to bind, e.g. 'Jump'")] string actionName,
        [Description("'Keyboard', 'Mouse' or 'Gamepad'")] string device,
        [Description("Key/button/axis code, e.g. 'Space'")] string code,
        [Description("Axis sign +1/-1; omit for 1")] float? sign = null,
        [Description("Optional JSON array of modifier key codes, e.g. [\"LeftControl\"]")] JsonElement? modifiers = null,
        [Description("Optional alternate input config path; omit for the project default")] string? configPath = null,
        CancellationToken cancellation = default)
    {
        var binding = new JsonObject
        {
            ["device"] = device,
            ["code"] = code,
        };
        if (sign is { } signValue)
        {
            binding["sign"] = signValue;
        }

        if (modifiers is { ValueKind: JsonValueKind.Array })
        {
            binding["modifiers"] = JsonNode.Parse(modifiers.Value.GetRawText());
        }

        var input = new JsonObject
        {
            ["actionName"] = actionName,
            ["binding"] = binding,
        };
        if (configPath is not null)
        {
            input["configPath"] = configPath;
        }

        return await Run("input.binding.add", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Removes a binding from an input action.</summary>
    [Description("Remove a binding from an input action. Pass the same device/code (plus sign/modifiers when used) that input_binding_add set.")]
    public async Task<CallToolResult> InputBindingRemove(
        [Description("Action name to unbind")] string actionName,
        [Description("'Keyboard', 'Mouse' or 'Gamepad'")] string device,
        [Description("Key/button/axis code, e.g. 'Space'")] string code,
        [Description("Axis sign +1/-1; omit for 1")] float? sign = null,
        [Description("Optional JSON array of modifier key codes, e.g. [\"LeftControl\"]")] JsonElement? modifiers = null,
        [Description("Optional alternate input config path; omit for the project default")] string? configPath = null,
        CancellationToken cancellation = default)
    {
        var binding = new JsonObject
        {
            ["device"] = device,
            ["code"] = code,
        };
        if (sign is { } signValue)
        {
            binding["sign"] = signValue;
        }

        if (modifiers is { ValueKind: JsonValueKind.Array })
        {
            binding["modifiers"] = JsonNode.Parse(modifiers.Value.GetRawText());
        }

        var input = new JsonObject
        {
            ["actionName"] = actionName,
            ["binding"] = binding,
        };
        if (configPath is not null)
        {
            input["configPath"] = configPath;
        }

        return await Run("input.binding.remove", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Polls the live input monitor.</summary>
    [Description("Poll the editor's live input monitor to see currently pressed keys/buttons/axes end-to-end (verify bindings while playing). Read-only.")]
    public async Task<CallToolResult> InputMonitorPoll(CancellationToken cancellation)
        => await Run("input.monitor.poll", cancellation).ConfigureAwait(false);

    // ---------------------------------------------------------------------
    // Curated tools — event wiring (Editor.Backend/SceneGraph/SceneGraphCommands.cs,
    // Editor.Backend/Scripts/ScriptCommands.cs; gameevent_set is a CLI-side
    // composite over property.get + property.set)
    // ---------------------------------------------------------------------

    /// <summary>Lists the scene graph projection.</summary>
    [Description("Read-only projection of the active scene's event graph: entity nodes, their components' event pins, and wired GameEvent edges.")]
    public async Task<CallToolResult> ScenegraphList(CancellationToken cancellation)
        => await Run("scenegraph.list", cancellation).ConfigureAwait(false);

    /// <summary>Reads one scene graph node.</summary>
    [Description("Read one scene graph node (entity) with its component event pins and outgoing GameEvent edges by entity id. Read-only.")]
    public async Task<CallToolResult> ScenegraphGet(
        [Description("Entity id")] string id,
        CancellationToken cancellation)
        => await Run("scenegraph.get", new { id }, cancellation).ConfigureAwait(false);

    /// <summary>Validates the scene graph.</summary>
    [Description("Validate the active scene's event wiring (dangling GameEvent targets, duplicate names, orphan entities). Run after gameevent_set. Read-only.")]
    public async Task<CallToolResult> ScenegraphValidate(CancellationToken cancellation)
        => await Run("scenegraph.validate", cancellation).ConfigureAwait(false);

    /// <summary>Reloads gameplay script types.</summary>
    [Description("Reload gameplay script types after creating or changing scripts with files_create_script. New component methods are NOT callable as GameEvents (gameevent_set) until types are reloaded.")]
    public async Task<CallToolResult> ScriptsReloadTypes(CancellationToken cancellation)
        => await Run("scripts.reloadTypes", cancellation).ConfigureAwait(false);

    /// <summary>Wires a GameEvent triple (CLI-side composite over property.get + property.set).</summary>
    [Description("Wire a GameEvent: when the GameEvent-kind property componentTypeName.propertyName fires, methodName (a public parameterless void method) is called on targetComponentType of entity targetId. Validates the property kind and the method against the target component's callable methods, then sets the 'targetId|targetComponentType|methodName' triple. Run scripts_reload_types first after creating new scripts. Example: entityId of the button, componentTypeName 'InputActionComponent', propertyName 'OnPressed', targetId of the enemy, targetComponentType 'Enemy', methodName 'OnSpotted'.")]
    public async Task<CallToolResult> GameEventSet(
        [Description("Id of the entity that owns the GameEvent property")] string entityId,
        [Description("Component type name owning the GameEvent property, e.g. 'InputActionComponent'")] string componentTypeName,
        [Description("GameEvent-kind property name, e.g. 'OnPressed'")] string propertyName,
        [Description("Id of the target entity the event calls into")] string targetId,
        [Description("Component type on the target entity that declares the method")] string targetComponentType,
        [Description("Public parameterless void method name on the target component")] string methodName,
        CancellationToken cancellation)
    {
        try
        {
            // property.get with a GameEvent context returns the property's kind
            // plus the method choices of the chosen target component type
            // (Editor.Backend/Properties/PropertySchemaService.cs GetValue).
            var read = await Client.RequestAsync(
                "property.get",
                Json.SerializeToElement(new { entityId, componentTypeName, propertyName, gameEventComponentTypeName = targetComponentType }),
                cancellation).ConfigureAwait(false);
            if (!read.Ok)
            {
                return Fail(read.Error ?? "CommandFailed", $"Cannot validate '{componentTypeName}.{propertyName}': {read.Message}");
            }

            if (read.Output is not { } schema
                || !schema.TryGetProperty("kind", out var kindElement)
                || kindElement.ValueKind != JsonValueKind.String)
            {
                return Fail("InvalidResponse", "property.get returned no property kind; cannot validate the GameEvent wiring.");
            }

            if (!string.Equals(kindElement.GetString(), "gameEvent", StringComparison.Ordinal))
            {
                return Fail(
                    "NotGameEvent",
                    $"'{componentTypeName}.{propertyName}' is a '{kindElement.GetString()}' property, not a gameEvent; gameevent_set only wires GameEvent-kind properties (check property_describe).");
            }

            var choices = schema.TryGetProperty("methodChoices", out var choicesElement) && choicesElement.ValueKind == JsonValueKind.Array
                ? choicesElement.EnumerateArray()
                    .Where(choice => choice.ValueKind == JsonValueKind.String)
                    .Select(choice => choice.GetString()!)
                    .ToList()
                : new List<string>();
            if (!choices.Contains(methodName, StringComparer.Ordinal))
            {
                var validMethods = choices.Count > 0 ? string.Join(", ", choices) : "(none)";
                return Fail(
                    "UnknownMethod",
                    $"Method '{methodName}' is not a callable GameEvent method of '{targetComponentType}'. Callable methods are public parameterless void methods; valid choices: {validMethods}. If a new script is missing here, run scripts_reload_types first.");
            }

            var response = await Client.RequestAsync(
                "property.set",
                Json.SerializeToElement(new { entityId, componentTypeName, propertyName, rawValue = $"{targetId}|{targetComponentType}|{methodName}" }),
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

    // ---------------------------------------------------------------------
    // Curated tools — verify loop (Editor.Backend/Scenes/SimulationCommands.cs,
    // Editor.Backend/Diagnostics/TestRunnerCommands.cs)
    // ---------------------------------------------------------------------

    /// <summary>Starts the simulation.</summary>
    [Description("Start playing the active scene in the editor. Pair with viewport_screenshot for visual verification. Note: scene mutation is blocked while playing — simulation_stop first, edit, then play again.")]
    public async Task<CallToolResult> SimulationPlay(CancellationToken cancellation)
        => await Run("simulation.play", cancellation).ConfigureAwait(false);

    /// <summary>Pauses the simulation.</summary>
    [Description("Pause the running simulation (keeps state; simulation_play resumes or simulation_stop returns to edit mode).")]
    public async Task<CallToolResult> SimulationPause(CancellationToken cancellation)
        => await Run("simulation.pause", cancellation).ConfigureAwait(false);

    /// <summary>Stops the simulation.</summary>
    [Description("Stop the running simulation and return the editor to edit mode (re-enables scene mutation).")]
    public async Task<CallToolResult> SimulationStop(CancellationToken cancellation)
        => await Run("simulation.stop", cancellation).ConfigureAwait(false);

    /// <summary>Lists the test runner's test projects.</summary>
    [Description("List the test projects the editor's test runner knows about (names for testrunner_run). Read-only.")]
    public async Task<CallToolResult> TestRunnerList(CancellationToken cancellation)
        => await Run("testrunner.list", cancellation).ConfigureAwait(false);

    /// <summary>Starts a test run.</summary>
    [Description("Start a test run for a test project from testrunner_list; configuration defaults to 'Debug'. Poll testrunner_status for progress. Requires the Test Runner debug tool to be enabled in the editor.")]
    public async Task<CallToolResult> TestRunnerRun(
        [Description("Test project name from testrunner_list")] string project,
        [Description("Optional build configuration; defaults to 'Debug'")] string? configuration = null,
        CancellationToken cancellation = default)
        => await Run("testrunner.run", configuration is null ? new { project } : new { project, configuration }, cancellation).ConfigureAwait(false);

    /// <summary>Reads test run status.</summary>
    [Description("Report the running or last test run (state, results, failures). Read-only.")]
    public async Task<CallToolResult> TestRunnerStatus(CancellationToken cancellation)
        => await Run("testrunner.status", cancellation).ConfigureAwait(false);

    // ---------------------------------------------------------------------
    // Curated tools — scene lifecycle (Editor.Backend/Scenes/LifecycleCommands.cs)
    // ---------------------------------------------------------------------

    /// <summary>Adds a scene system.</summary>
    [Description("Add a scene system type (by name; see lifecycle_list for the registered set) to the active scene. Systems run every update.")]
    public async Task<CallToolResult> LifecycleAddSystem(
        [Description("System type name")] string typeName,
        CancellationToken cancellation)
        => await Run("lifecycle.addSystem", new { typeName }, cancellation).ConfigureAwait(false);

    /// <summary>Adds a scene manager.</summary>
    [Description("Add a scene manager type (by name; see lifecycle_list) to the active scene. Managers coordinate systems and persist across scenes.")]
    public async Task<CallToolResult> LifecycleAddManager(
        [Description("Manager type name")] string typeName,
        CancellationToken cancellation)
        => await Run("lifecycle.addManager", new { typeName }, cancellation).ConfigureAwait(false);

    /// <summary>Removes a scene system.</summary>
    [Description("Remove a scene system type from the active scene.")]
    public async Task<CallToolResult> LifecycleRemoveSystem(
        [Description("System type name to remove")] string typeName,
        CancellationToken cancellation)
        => await Run("lifecycle.removeSystem", new { typeName }, cancellation).ConfigureAwait(false);

    /// <summary>Removes a scene manager.</summary>
    [Description("Remove a scene manager type from the active scene.")]
    public async Task<CallToolResult> LifecycleRemoveManager(
        [Description("Manager type name to remove")] string typeName,
        CancellationToken cancellation)
        => await Run("lifecycle.removeManager", new { typeName }, cancellation).ConfigureAwait(false);

    // ---------------------------------------------------------------------
    // Curated tools — file operations (Editor.Backend/Files/ProjectFileCommands.cs)
    // ---------------------------------------------------------------------

    /// <summary>Deletes a project file or folder.</summary>
    [Description("Delete a file or folder of the open project (project-relative path; folders are removed recursively).")]
    public async Task<CallToolResult> FilesDelete(
        [Description("Project-relative path to delete, e.g. 'Sprites/Old.png'")] string relativePath,
        CancellationToken cancellation)
        => await Run("files.delete", new { relativePath }, cancellation).ConfigureAwait(false);

    /// <summary>Renames a project file or folder.</summary>
    [Description("Rename a file or folder within its current directory. newName is a single file/folder name, not a path; a file keeps its extension when only a stem is given. Verify with files_list.")]
    public async Task<CallToolResult> FilesRename(
        [Description("Project-relative path of the file or folder to rename")] string relativePath,
        [Description("New single name, e.g. 'Hero.png'")] string newName,
        CancellationToken cancellation)
        => await Run("files.rename", new { relativePath, newName }, cancellation).ConfigureAwait(false);

    /// <summary>Imports a binary file (base64) into the project.</summary>
    [Description("Create a binary file in the open project from base64 content (project-relative path) — e.g. an image or audio asset. Use files_create_file for text files instead.")]
    public async Task<CallToolResult> FilesImport(
        [Description("Project-relative destination path, e.g. 'Sprites/Hero.png'")] string relativePath,
        [Description("File bytes encoded as base64")] string contentBase64,
        CancellationToken cancellation)
        => await Run("files.import", new { relativePath, contentBase64 }, cancellation).ConfigureAwait(false);

    /// <summary>Previews a project file.</summary>
    [Description("Preview a project file by project-relative path (the editor returns a typed preview when it knows the format). Read-only.")]
    public async Task<CallToolResult> FilesPreview(
        [Description("Project-relative path to preview, e.g. 'Scenes/Level01.scene'")] string relativePath,
        CancellationToken cancellation)
        => await Run("files.preview", new { relativePath }, cancellation).ConfigureAwait(false);

    // ---------------------------------------------------------------------
    // Curated tools — tilemap painting (Editor.Backend/Maps/MapCommands.cs).
    // The viewport paint primitive map.tile.paint is NOT a catalog command
    // (removed in the tilemap trim; the native viewport calls the service
    // directly), so programmatic painting goes through map.tile.value.set.
    // ---------------------------------------------------------------------

    /// <summary>Lists the project's tilemaps.</summary>
    [Description("List the tilemaps of the open project (names, sizes, order, enabled state). Read-only; use map_set_active to switch the editing target.")]
    public async Task<CallToolResult> MapList(CancellationToken cancellation)
        => await Run("map.list", cancellation).ConfigureAwait(false);

    /// <summary>Sets the active map.</summary>
    [Description("Make a tilemap (from map_list) the active editing target. Tile painting and the map_ruleset_* tools apply to the active map.")]
    public async Task<CallToolResult> MapSetActive(
        [Description("Map name from map_list")] string mapName,
        CancellationToken cancellation)
        => await Run("map.setActive", new { mapName }, cancellation).ConfigureAwait(false);

    /// <summary>Paints one cell's grid value.</summary>
    [Description("Paint one cell of the active tilemap: x/y are grid coordinates, value is the grid value (0 = empty; a ruleset family's customValue for autotiled terrain). Undo with undo_execute.")]
    public async Task<CallToolResult> MapTileValueSet(
        [Description("Grid x coordinate")] int x,
        [Description("Grid y coordinate")] int y,
        [Description("Grid value; 0 clears the cell")] int value,
        CancellationToken cancellation)
        => await Run("map.tile.value.set", new { x, y, value }, cancellation).ConfigureAwait(false);

    /// <summary>Binds or unbinds a tile index's tile type.</summary>
    [Description("Bind a spritesheet tile index of the active tilemap to a tile-database row id — this sets the tile type used when the tile is painted. Pass an empty rowId to unbind.")]
    public async Task<CallToolResult> MapTileTypeSet(
        [Description("Spritesheet tile index to bind")] int tileIndex,
        [Description("Tile-database row id; '' unbinds the tile index")] string? rowId = null,
        CancellationToken cancellation = default)
        => await Run("map.tile.type.set", new { tileIndex, rowId = rowId ?? string.Empty }, cancellation).ConfigureAwait(false);

    /// <summary>Reads one painted cell's tile data fields.</summary>
    [Description("Read per-cell tile data of one painted cell of the active tilemap: grid x/y plus the current tile type, collider flag, tags and optional cell GameEvent. Use with map_tile_data_set. Read-only.")]
    public async Task<CallToolResult> MapTileDataGet(
        [Description("Grid x coordinate")] int x,
        [Description("Grid y coordinate")] int y,
        CancellationToken cancellation)
        => await Run("map.tile.data.get", new { x, y }, cancellation).ConfigureAwait(false);

    /// <summary>Sets one painted cell's tile data fields.</summary>
    [Description("Set per-cell tile data of one painted cell of the active tilemap; absent fields keep their current values (read them first with map_tile_data_get). tileEvent* wires a cell GameEvent using the same entity/component/method halves as gameevent_set.")]
    public async Task<CallToolResult> MapTileDataSet(
        [Description("Grid x coordinate")] int x,
        [Description("Grid y coordinate")] int y,
        [Description("Tile type (tile-database row id); omit to keep the current type")] string? tileType = null,
        [Description("Whether the cell is solid for the tilemap collider; omit to keep the current value")] bool? hasCollider = null,
        [Description("JSON array of tag strings, e.g. [\"grass\"]; omit to keep current tags")] JsonElement? tags = null,
        [Description("Optional cell GameEvent: target entity id")] string? tileEventTargetId = null,
        [Description("Optional cell GameEvent: component type on the target entity")] string? tileEventComponentType = null,
        [Description("Optional cell GameEvent: public parameterless void method name")] string? tileEventMethod = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["x"] = x,
            ["y"] = y,
        };
        if (tileType is not null)
        {
            input["tileType"] = tileType;
        }

        if (hasCollider is { } hasColliderValue)
        {
            input["hasCollider"] = hasColliderValue;
        }

        if (tags is { ValueKind: JsonValueKind.Array })
        {
            input["tags"] = JsonNode.Parse(tags.Value.GetRawText());
        }

        if (tileEventTargetId is not null)
        {
            input["tileEventTargetId"] = tileEventTargetId;
        }

        if (tileEventComponentType is not null)
        {
            input["tileEventComponentType"] = tileEventComponentType;
        }

        if (tileEventMethod is not null)
        {
            input["tileEventMethod"] = tileEventMethod;
        }

        return await Run("map.tile.data.set", input, cancellation).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Curated tools — map rulesets: smart tiling + animated tiles
    // (Editor.Backend/Maps/TileRulesetCommands.cs; the working ruleset
    // belongs to the active map and auto-saves to its bound .tilerules.yaml
    // asset on every mutation). The Tilemap tool's family-editing panel
    // operation map.ruleset.family.update (rename/re-key plus UI-driven
    // template placement) is deliberately left out.
    // ---------------------------------------------------------------------

    /// <summary>Reads the active map's working ruleset.</summary>
    [Description("Read the active map's working tile ruleset: name, families (customValue, matchMode, overrides, variants) and per-sheet-tile animations. Run this first — its output is the shape template for every map_ruleset_* tool. Read-only.")]
    public async Task<CallToolResult> MapRulesetGet(CancellationToken cancellation)
        => await Run("map.ruleset.get", cancellation).ConfigureAwait(false);

    /// <summary>Creates a new working ruleset.</summary>
    [Description("Start a new empty working ruleset for the active map by name, replacing the working ruleset in memory. Follow with map_ruleset_family_add / map_ruleset_animation_set, then map_ruleset_set + map_ruleset_save.")]
    public async Task<CallToolResult> MapRulesetCreate(
        [Description("Ruleset name, e.g. 'Terrain'")] string name,
        CancellationToken cancellation)
        => await Run("map.ruleset.create", new { name }, cancellation).ConfigureAwait(false);

    /// <summary>Loads an existing ruleset asset for editing.</summary>
    [Description("Load a .tilerules.yaml asset (project-relative path) into the working ruleset for editing. Nothing is written until the next mutation auto-saves or map_ruleset_save runs. See map_ruleset_get for the shape. Read-only on disk.")]
    public async Task<CallToolResult> MapRulesetLoad(
        [Description("Project-relative .tilerules.yaml path")] string path,
        CancellationToken cancellation)
        => await Run("map.ruleset.load", new { path }, cancellation).ConfigureAwait(false);

    /// <summary>Binds a ruleset asset to the active map.</summary>
    [Description("Bind the active map's TileRulesetPath to a .tilerules.yaml asset path (the extension is appended when missing) — this is what makes a map render with the ruleset. An existing file is loaded for editing; a missing path starts an empty ruleset that materializes on the first mutation.")]
    public async Task<CallToolResult> MapRulesetSet(
        [Description("Project-relative .tilerules.yaml path to bind")] string path,
        CancellationToken cancellation)
        => await Run("map.ruleset.set", new { path }, cancellation).ConfigureAwait(false);

    /// <summary>Saves the working ruleset.</summary>
    [Description("Save the working ruleset to its bound .tilerules.yaml asset. Mutations auto-save, so this is mainly a final flush — call it before finishing to be safe.")]
    public async Task<CallToolResult> MapRulesetSave(CancellationToken cancellation)
        => await Run("map.ruleset.save", cancellation).ConfigureAwait(false);

    /// <summary>Adds a ruleset family.</summary>
    [Description("Add a ruleset family: one terrain 'material' keyed by the grid value painted into cells (customValue must be > 0; 0 means empty cell). matchMode is 'Dir4', 'Dir8' or 'Dual' (neighbor mask width 4/8/4 bits); omit for the editor default. Use map_ruleset_get to see families and their masks.")]
    public async Task<CallToolResult> MapRulesetFamilyAdd(
        [Description("Family name, e.g. 'Grass'")] string name,
        [Description("Grid value painted into cells of this family (> 0)")] int customValue,
        [Description("'Dir4', 'Dir8' or 'Dual'; omit for the editor default")] string? matchMode = null,
        CancellationToken cancellation = default)
        => await Run("map.ruleset.family.add", matchMode is null ? new { name, customValue } : new { name, customValue, matchMode }, cancellation).ConfigureAwait(false);

    /// <summary>Removes a ruleset family.</summary>
    [Description("Remove a ruleset family (and its overrides/variants) by the grid value it was added with.")]
    public async Task<CallToolResult> MapRulesetFamilyRemove(
        [Description("Grid value of the family to remove")] int customValue,
        CancellationToken cancellation)
        => await Run("map.ruleset.family.remove", new { customValue }, cancellation).ConfigureAwait(false);

    /// <summary>Adds or replaces an override row.</summary>
    [Description("Add or replace one override of a ruleset family: which sheet tile index is used when a painted cell has the exact neighborMask (a bit mask of present same-family neighbors — read existing masks from map_ruleset_get). Overrides are the autotile lookup rows.")]
    public async Task<CallToolResult> MapRulesetOverrideSet(
        [Description("Grid value of the family")] int customValue,
        [Description("Neighbor bit mask of the lookup row")] int neighborMask,
        [Description("Sheet tile index used for that mask")] int sheetTileIndex,
        CancellationToken cancellation)
        => await Run("map.ruleset.family.override.set", new { customValue, neighborMask, sheetTileIndex }, cancellation).ConfigureAwait(false);

    /// <summary>Removes an override row.</summary>
    [Description("Remove one override row of a ruleset family by its exact neighborMask (as listed in map_ruleset_get).")]
    public async Task<CallToolResult> MapRulesetOverrideRemove(
        [Description("Grid value of the family")] int customValue,
        [Description("Neighbor bit mask of the row to remove")] int neighborMask,
        CancellationToken cancellation)
        => await Run("map.ruleset.family.override.remove", new { customValue, neighborMask }, cancellation).ConfigureAwait(false);

    /// <summary>Adds or replaces a variant row.</summary>
    [Description("Add or replace one variant of a ruleset family: a sheet tile index randomly picked among the family's variants when no override matches. weight biases the pick (must be > 0; omit for equal weighting).")]
    public async Task<CallToolResult> MapRulesetVariantSet(
        [Description("Grid value of the family")] int customValue,
        [Description("Sheet tile index used as a variant")] int sheetTileIndex,
        [Description("Relative pick weight > 0; omit for equal weighting")] int? weight = null,
        CancellationToken cancellation = default)
        => await Run("map.ruleset.family.variant.set", weight is null ? new { customValue, sheetTileIndex } : new { customValue, sheetTileIndex, weight }, cancellation).ConfigureAwait(false);

    /// <summary>Removes a variant row.</summary>
    [Description("Remove one variant row of a ruleset family by its sheet tile index.")]
    public async Task<CallToolResult> MapRulesetVariantRemove(
        [Description("Grid value of the family")] int customValue,
        [Description("Sheet tile index of the variant to remove")] int sheetTileIndex,
        CancellationToken cancellation)
        => await Run("map.ruleset.family.variant.remove", new { customValue, sheetTileIndex }, cancellation).ConfigureAwait(false);

    /// <summary>Sets an animated tile.</summary>
    [Description("Animate one sheet tile index of the active map's ruleset: frames is a non-empty JSON array of sheet tile indices played in order; fps defaults to 8 (must be > 0 and ≤ 60) and loop defaults to true. Read current animations with map_ruleset_get — this ties tilemap rendering into the animation system.")]
    public async Task<CallToolResult> MapRulesetAnimationSet(
        [Description("Sheet tile index to animate")] int sheetTileIndex,
        [Description("JSON array of frame sheet tile indices, e.g. [10, 11, 12]")] JsonElement frames,
        [Description("Frames per second; omit for 8")] float? fps = null,
        [Description("Loop the animation; omit for true")] bool? loop = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["sheetTileIndex"] = sheetTileIndex,
            ["frames"] = JsonNode.Parse(frames.GetRawText()),
        };
        if (fps is { } fpsValue)
        {
            input["fps"] = fpsValue;
        }

        if (loop is { } loopValue)
        {
            input["loop"] = loopValue;
        }

        return await Run("map.ruleset.animation.set", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Removes an animated tile.</summary>
    [Description("Remove the animation of one sheet tile index (the tile renders statically again).")]
    public async Task<CallToolResult> MapRulesetAnimationRemove(
        [Description("Animated sheet tile index to remove")] int sheetTileIndex,
        CancellationToken cancellation)
        => await Run("map.ruleset.animation.remove", new { sheetTileIndex }, cancellation).ConfigureAwait(false);

    // ---------------------------------------------------------------------
    // Curated tools — databases (Editor.Backend/Databases/DatabaseCommands.cs).
    // create + row add/set/remove auto-save the bound .database asset (same
    // verified save the editor commands always ran), so there is deliberately
    // no database_save tool.
    // ---------------------------------------------------------------------

    /// <summary>Lists the project's databases.</summary>
    [Description("List the databases of the open project (name, id, row data-component type, row count, asset path) plus the discoverable DataComponent row types. Read-only.")]
    public async Task<CallToolResult> DatabaseList(CancellationToken cancellation)
        => await Run("database.list", cancellation).ConfigureAwait(false);

    /// <summary>Reads one database with all rows.</summary>
    [Description("Read one database by name (from database_list): the fields exposed by its row data-component type (name, kind, allowed values) plus every row's AssetID, display name, and field values. Field names and allowed values here are the template for database_row_set. Read-only.")]
    public async Task<CallToolResult> DatabaseGet(
        [Description("Database name from database_list, e.g. 'EnemyTypes'")] string databaseName,
        CancellationToken cancellation)
        => await Run("database.describe", new { databaseName }, cancellation).ConfigureAwait(false);

    /// <summary>Creates an empty database.</summary>
    [Description("Create a new (empty) database: name becomes '<name>.database' under the project's database root; typeName is a DataComponent type name from database_list's discoverable types (every row field must exist on that type). Auto-saves the new asset. Follow with database_row_add + database_row_set to fill it.")]
    public async Task<CallToolResult> DatabaseCreate(
        [Description("Database name, e.g. 'EnemyTypes'")] string name,
        [Description("DataComponent row type name, e.g. 'TileDataComponent'")] string typeName,
        CancellationToken cancellation = default)
        => await Run("database.create", new { name, typeName }, cancellation).ConfigureAwait(false);

    /// <summary>Appends a defaulted row and auto-saves.</summary>
    [Description("Append a new row of the database's row data-component type (fields get their defaults; display name starts as 'New <type> Entry'). Returns the full database with rows sorted by display name, so find the new row's assetId by its 'New <type> Entry' display name (or by diffing database_get from before the call when several rows share it), then set its fields with database_row_set. Auto-saves the bound .database asset.")]
    public async Task<CallToolResult> DatabaseRowAdd(
        [Description("Database name from database_list")] string databaseName,
        CancellationToken cancellation = default)
        => await Run("database.row.add", new { databaseName }, cancellation).ConfigureAwait(false);

    /// <summary>Sets one row field and auto-saves.</summary>
    [Description("Set one field of one database row (assetId from database_get) to a raw serialized value as text (e.g. '3' for an int, 'true' for a bool, a bare filename asset key like 'hero' — the runtime rebuilds Textures/<name>). Field names and allowed values come from database_get's fields array. Auto-saves the bound .database asset.")]
    public async Task<CallToolResult> DatabaseRowSet(
        [Description("Database name from database_list")] string databaseName,
        [Description("Row AssetID (GUID) from database_get")] string assetId,
        [Description("Field name from database_get's fields array")] string fieldName,
        [Description("Raw serialized value as text")] string rawValue,
        CancellationToken cancellation = default)
        => await Run("database.row.set", new { databaseName, assetId, fieldName, rawValue }, cancellation).ConfigureAwait(false);

    /// <summary>Removes a row and auto-saves.</summary>
    [Description("Remove one database row by its AssetID (from database_get). Auto-saves the bound .database asset.")]
    public async Task<CallToolResult> DatabaseRowRemove(
        [Description("Database name from database_list")] string databaseName,
        [Description("Row AssetID (GUID) from database_get")] string assetId,
        CancellationToken cancellation = default)
        => await Run("database.row.remove", new { databaseName, assetId }, cancellation).ConfigureAwait(false);

    // ---------------------------------------------------------------------
    // Curated tools — project lifecycle + manifest
    // (Editor.Backend/Projects/ProjectCommands.cs and
    // Editor.Backend/Projects/ProjectManifestCommands.cs)
    // ---------------------------------------------------------------------

    /// <summary>Creates a project and opens it.</summary>
    [Description("Create a new Tesseract2D project folder under parentDirectory and open it in the editor. targetPlatforms is an optional JSON array of build targets, e.g. [\"Desktop\"] or [\"desktopgl\"]; omit for the default.")]
    public async Task<CallToolResult> ProjectCreate(
        [Description("Directory the new project folder is created in (absolute path)")] string parentDirectory,
        [Description("New project name (becomes the folder name)")] string projectName,
        [Description("Optional JSON array of build targets, e.g. [\"Desktop\"]")] JsonElement? targetPlatforms = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["parentDirectory"] = parentDirectory,
            ["projectName"] = projectName,
        };
        if (targetPlatforms is { ValueKind: JsonValueKind.Array })
        {
            input["targetPlatforms"] = JsonNode.Parse(targetPlatforms.Value.GetRawText());
        }

        return await Run("project.create", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Closes the open project.</summary>
    [Description("Close the project currently open in the editor (the host tears down the session: scene host, watchers, gameplay assembly). Fails when no project is open.")]
    public async Task<CallToolResult> ProjectClose(CancellationToken cancellation)
        => await Run("project.close", cancellation).ConfigureAwait(false);

    /// <summary>Reads the project manifest settings.</summary>
    [Description("Read the open project's manifest settings (project name, startup scene, target platforms, rendering size/backend, editor grid, audio). Use the output as the shape template for project_manifest_save. Read-only.")]
    public async Task<CallToolResult> ProjectManifestGet(CancellationToken cancellation)
        => await Run("project.manifest.get", cancellation).ConfigureAwait(false);

    /// <summary>Saves the project manifest settings.</summary>
    [Description("Save edited manifest settings. project is a JSON object built from the project_manifest_get output (load-modify-save): projectName, startupScene, targetPlatforms[], rendering { graphicsBackend, targetWidth, targetHeight }, editor { gridSizeX, gridSizeY, showGrid, gizmoMode }, audioMixer, audioSoftwareMixing, content. Absent fields keep their current values; unknown platform spellings are normalized and empty target lists fall back to the default.")]
    public async Task<CallToolResult> ProjectManifestSave(
        [Description("Manifest draft JSON (see description), from project_manifest_get")] JsonElement project,
        CancellationToken cancellation)
        => await Run("project.manifest.save", new { project = JsonNode.Parse(project.GetRawText()) }, cancellation).ConfigureAwait(false);

    // ---------------------------------------------------------------------
    // Curated tools — audio: songs + mixer (Editor.Backend/Audio/SongCommands.cs,
    // Editor.Backend/Audio/MixerCommands.cs)
    // ---------------------------------------------------------------------

    /// <summary>Lists the project's song assets.</summary>
    [Description("List the .song assets of the open project (Audio assets root + one entry per song). Read-only.")]
    public async Task<CallToolResult> SongList(CancellationToken cancellation)
        => await Run("song.list", cancellation).ConfigureAwait(false);

    /// <summary>Starts a new song document.</summary>
    [Description("Start a new (empty) song document in the editor's song tool (not yet saved to disk). Configure and persist it with song_save.")]
    public async Task<CallToolResult> SongCreate(CancellationToken cancellation)
        => await Run("song.create", cancellation).ConfigureAwait(false);

    /// <summary>Saves a song asset.</summary>
    [Description("Save a song document to a .song asset. song is the song JSON (build it from a song_list entry read via t2d_dispatch, or the editor's working song) with tempoBpm, stepsPerBeat, channels[], patterns[]. Omit path to let the editor place '<name>.song' under the Audio assets root; pass a project-relative .song path to target a location.")]
    public async Task<CallToolResult> SongSave(
        [Description("Song document JSON (see description)")] JsonElement song,
        [Description("Optional project-relative target path ending in .song")] string? path = null,
        [Description("New-asset name; used only when path is omitted")] string? name = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["song"] = JsonNode.Parse(song.GetRawText()),
        };
        if (path is not null)
        {
            input["path"] = path;
        }

        if (name is not null)
        {
            input["name"] = name;
        }

        return await Run("song.save", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Renders a song to WAV.</summary>
    [Description("Render a song to a .wav written beside its .song asset. song is the inline song JSON, or omit it (plus pass path) to render a saved song; path/name behave like song_save. channelIndex renders one channel instead of the full mixdown; loopCount is whole-arrangement repeats (1..100); sampleRate is the output rate (8000..192000, default 48000). The dispatch runs on a worker and BLOCKS until the offline render finishes — not a job id, so it can take a while for long arrangements.")]
    public async Task<CallToolResult> SongExport(
        [Description("Inline song document JSON, or omit to render the saved song at path")] JsonElement? song = null,
        [Description("Project-relative .song save path (the WAV lands beside it)")] string? path = null,
        [Description("New-asset name; used only when path is omitted")] string? name = null,
        [Description("Render one channel instead of the full mixdown")] int? channelIndex = null,
        [Description("Whole-arrangement repeats 1..100; omit for 1")] int? loopCount = null,
        [Description("Output sample rate 8000..192000; omit for 48000")] int? sampleRate = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject();
        if (song is { ValueKind: JsonValueKind.Object })
        {
            input["song"] = JsonNode.Parse(song.Value.GetRawText());
        }

        if (path is not null)
        {
            input["path"] = path;
        }

        if (name is not null)
        {
            input["name"] = name;
        }

        if (channelIndex is { } channelIndexValue)
        {
            input["channelIndex"] = channelIndexValue;
        }

        if (loopCount is { } loopCountValue)
        {
            input["loopCount"] = loopCountValue;
        }

        if (sampleRate is { } sampleRateValue)
        {
            input["sampleRate"] = sampleRateValue;
        }

        return await Run("song.export", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Reads the project mixer.</summary>
    [Description("Read the project's mixer document (buses, volumes). Use the output as the shape template for mixer_save. Read-only.")]
    public async Task<CallToolResult> MixerLoad(CancellationToken cancellation)
        => await Run("mixer.load", cancellation).ConfigureAwait(false);

    /// <summary>Saves the project mixer.</summary>
    [Description("Save a mixer document to a .mixer asset. mixer is the mixer JSON from mixer_load; omit path to save to the loaded/manifest/default location.")]
    public async Task<CallToolResult> MixerSave(
        [Description("Mixer document JSON (from mixer_load)")] JsonElement mixer,
        [Description("Optional project-relative target path; omit for the default location")] string? path = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["mixer"] = JsonNode.Parse(mixer.GetRawText()),
        };
        if (path is not null)
        {
            input["path"] = path;
        }

        return await Run("mixer.save", input, cancellation).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------
    // Curated tools — pixel art (Editor.Backend/PixelArt/PixelArtCommands.cs).
    // The pixelgrid.v1 asset family: everything works on asset files, never
    // the live scene. Note the path argument is 'relativePath' everywhere
    // (the command DTO field), and ASCII rows must use tokens from the
    // document's palette ('.' is the reserved transparent token).
    // ---------------------------------------------------------------------

    /// <summary>Lists the project's pixel-art documents.</summary>
    [Description("List the pixel-art (pixelgrid.v1) documents of the open project: paths, names, cell size, cell/tile counts, validation state. Read-only.")]
    public async Task<CallToolResult> PixelArtList(CancellationToken cancellation)
        => await Run("pixelart.list", cancellation).ConfigureAwait(false);

    /// <summary>Reads one pixel-art document.</summary>
    [Description("Read one pixel-art document by project-relative path from pixelart_list: the full pixelgrid.v1 document JSON (palette, tiles, cells, tilemap, animations) plus its validation errors. Use this output as the shape template for pixelart_save. Read-only.")]
    public async Task<CallToolResult> PixelArtGet(
        [Description("Project-relative pixel-art document path from pixelart_list, e.g. 'Content/Assets/PixelArt/Slime.pxgrid.yaml'")] string relativePath,
        CancellationToken cancellation)
        => await Run("pixelart.get", new { relativePath }, cancellation).ConfigureAwait(false);

    /// <summary>Summarizes one pixel-art document.</summary>
    [Description("Summarize one pixel-art document by project-relative path: palette tokens + hex colors, cell/tile ids with sizes, tilemap dimensions, animation clips (mode, frame count, timing, loop), and validation errors. Use this as the reference for which tokens/cell ids exist. Read-only.")]
    public async Task<CallToolResult> PixelArtInfo(
        [Description("Project-relative pixel-art document path from pixelart_list")] string relativePath,
        CancellationToken cancellation)
        => await Run("pixelart.info", new { relativePath }, cancellation).ConfigureAwait(false);

    /// <summary>Creates a new pixel-art document.</summary>
    [Description("Create a new pixel-art (pixelgrid.v1) document: name, cellWidth/cellHeight in pixels, and the grid dimensions cols/rows in cells. Writes the asset file and returns the full document (shape template for pixelart_save) plus its validation errors.")]
    public async Task<CallToolResult> PixelArtCreate(
        [Description("Document name (becomes the asset file name)")] string name,
        [Description("Cell width in pixels")] int cellWidth,
        [Description("Cell height in pixels")] int cellHeight,
        [Description("Grid columns (cells)")] int cols,
        [Description("Grid rows (cells)")] int rows,
        CancellationToken cancellation = default)
        => await Run("pixelart.create", new { name, cellWidth, cellHeight, cols, rows }, cancellation).ConfigureAwait(false);

    /// <summary>Saves (creates or replaces) a pixel-art document.</summary>
    [Description("Save (create or replace) a pixel-art document at project-relative relativePath. document is the full pixelgrid.v1 JSON — palette (token → #RRGGBB hex or null for transparent), tiles, cells (ASCII token rows), tilemap placements, animations. Use the JSON returned by pixelart_get as the shape template; every ASCII row token must exist in the document's palette ('.' is the reserved transparent token). Writes the asset file only when validation passes.")]
    public async Task<CallToolResult> PixelArtSave(
        [Description("Project-relative pixel-art document path to write, e.g. 'Content/Assets/PixelArt/Slime.pxgrid.yaml'")] string relativePath,
        [Description("Full pixelgrid.v1 document JSON (pixelart_get output is the template)")] JsonElement document,
        CancellationToken cancellation)
        => await Run("pixelart.save", new { relativePath, document = JsonNode.Parse(document.GetRawText()) }, cancellation).ConfigureAwait(false);

    /// <summary>Validates an unsaved pixel-art document.</summary>
    [Description("Validate a pixelgrid.v1 document JSON without saving it and return its structured issues. Run before pixelart_save to pre-check edits. Read-only.")]
    public async Task<CallToolResult> PixelArtValidate(
        [Description("Full pixelgrid.v1 document JSON to validate")] JsonElement document,
        CancellationToken cancellation)
        => await Run("pixelart.validate", new { document = JsonNode.Parse(document.GetRawText()) }, cancellation).ConfigureAwait(false);

    /// <summary>Patches one cell of a pixel-art document.</summary>
    [Description("Patch one cell of a pixel-art document: replace its ASCII token rows with tokens from the document's palette ('.' is the reserved transparent token; pixelart_info lists tokens). createIfMissing appends a new cell with the given id instead of failing. Writes the asset file; the response is the re-validated summary (pixelart_info shape).")]
    public async Task<CallToolResult> PixelArtPatchCell(
        [Description("Project-relative pixel-art document path from pixelart_list")] string relativePath,
        [Description("Id of the cell to patch")] int cellId,
        [Description("ASCII rows as a JSON array of strings, e.g. [\"..#\", \".#.\"]")] JsonElement rows,
        [Description("Create the cell when it does not exist yet; omit for false")] bool? createIfMissing = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["relativePath"] = relativePath,
            ["cellId"] = cellId,
            ["rows"] = JsonNode.Parse(rows.GetRawText()),
        };
        if (createIfMissing is { } createValue)
        {
            input["createIfMissing"] = createValue;
        }

        return await Run("pixelart.patchCell", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Patches one tile-bank entry of a pixel-art document.</summary>
    [Description("Patch one tile-bank entry of a pixel-art document: replace its ASCII token rows (tokens from the document's palette; pixelart_info lists them), optionally resizing it with size [width, height] in pixels. tileId is a string id (e.g. 'moss_top'); createIfMissing appends the tile instead of failing. Writes the asset file; the response is the re-validated summary.")]
    public async Task<CallToolResult> PixelArtPatchTile(
        [Description("Project-relative pixel-art document path from pixelart_list")] string relativePath,
        [Description("Tile-bank id, e.g. 'moss_top'")] string tileId,
        [Description("ASCII rows as a JSON array of strings")] JsonElement rows,
        [Description("Optional tile size [width, height] in pixels; omit to keep cell_size")] JsonElement? size = null,
        [Description("Create the tile when it does not exist yet; omit for false")] bool? createIfMissing = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["relativePath"] = relativePath,
            ["tileId"] = tileId,
            ["rows"] = JsonNode.Parse(rows.GetRawText()),
        };
        if (size is { ValueKind: JsonValueKind.Array })
        {
            input["size"] = JsonNode.Parse(size.Value.GetRawText());
        }

        if (createIfMissing is { } createValue)
        {
            input["createIfMissing"] = createValue;
        }

        return await Run("pixelart.patchTile", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Patches (adds or updates) one animation clip.</summary>
    [Description("Add or update one animation clip of a pixel-art document: name plus timing/frames. range is [startCellId, endCellId] inclusive OR frames is a JSON array of cell ids; fps is frames per second OR frameMs per-frame duration (omit both to keep the existing timing); loop is 'loop', 'ping_pong' or 'once'. Omitted fields keep the existing clip's values, so a name-only call re-reads for changes. Writes the asset file; the response is the re-validated summary.")]
    public async Task<CallToolResult> PixelArtPatchAnimation(
        [Description("Project-relative pixel-art document path from pixelart_list")] string relativePath,
        [Description("Animation clip name to add or update")] string name,
        [Description("Optional frame range [startCellId, endCellId] inclusive")] JsonElement? range = null,
        [Description("Optional JSON array of cell ids to play")] JsonElement? frames = null,
        [Description("Optional frames per second")] double? fps = null,
        [Description("Optional per-frame duration in milliseconds")] int? frameMs = null,
        [Description("'loop', 'ping_pong' or 'once'; omit to keep the current mode")] string? loop = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["relativePath"] = relativePath,
            ["name"] = name,
        };
        if (range is { ValueKind: JsonValueKind.Array })
        {
            input["range"] = JsonNode.Parse(range.Value.GetRawText());
        }

        if (frames is { ValueKind: JsonValueKind.Array })
        {
            input["frames"] = JsonNode.Parse(frames.Value.GetRawText());
        }

        if (fps is { } fpsValue)
        {
            input["fps"] = fpsValue;
        }

        if (frameMs is { } frameMsValue)
        {
            input["frameMs"] = frameMsValue;
        }

        if (loop is not null)
        {
            input["loop"] = loop;
        }

        return await Run("pixelart.patchAnimation", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Patches the document's palette.</summary>
    [Description("Patch the palette of a pixel-art document: exactly one of add (new token: 'a' → '#RRGGBB'), set (recolor/re-token an existing token) or removeToken (delete a token). Tokens are the single characters used in ASCII rows. Writes the asset file; the response is the re-validated summary (pixelart_info shape).")]
    public async Task<CallToolResult> PixelArtPatchPalette(
        [Description("Project-relative pixel-art document path from pixelart_list")] string relativePath,
        [Description("New token to add, e.g. 'r'; pair with addHex")] string? addToken = null,
        [Description("Hex color for addToken, e.g. '#FF0000' (null means transparent)")] string? addHex = null,
        [Description("Existing token to recolor, e.g. 'r'; pair with setHex")] string? setToken = null,
        [Description("Hex color for setToken, e.g. '#00FF00' (null means transparent)")] string? setHex = null,
        [Description("Existing token to remove")] string? removeToken = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["relativePath"] = relativePath,
        };
        if (addToken is not null)
        {
            input["add"] = new JsonObject
            {
                ["token"] = addToken,
                ["hex"] = addHex,
            };
        }

        if (setToken is not null)
        {
            input["set"] = new JsonObject
            {
                ["token"] = setToken,
                ["hex"] = setHex,
            };
        }

        if (removeToken is not null)
        {
            input["remove"] = removeToken;
        }

        return await Run("pixelart.patchPalette", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Exports one pixel-art selection to PNG.</summary>
    [Description("Export a pixel-art selection to a PNG in the project: kind is 'cell' (needs cellId), 'tilemap' (the full tilemap) or 'sheet' (cells rendered into a strip/grid: strip is 'horizontal' (default), 'vertical' or 'grid' with gridColumns). targetRelativePath is the project-relative PNG path to write. Writes the PNG file.")]
    public async Task<CallToolResult> PixelArtExportPng(
        [Description("Project-relative pixel-art document path from pixelart_list")] string sourceRelativePath,
        [Description("'cell', 'tilemap' or 'sheet'")] string kind,
        [Description("Project-relative PNG path to write, e.g. 'Content/Textures/Slime.png'")] string targetRelativePath,
        [Description("Cell id for kind 'cell'")] int? cellId = null,
        [Description("Strip layout for kind 'sheet': 'horizontal', 'vertical' or 'grid'; omit for horizontal")] string? strip = null,
        [Description("Columns for kind 'sheet' strip 'grid'")] int? gridColumns = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["sourceRelativePath"] = sourceRelativePath,
            ["kind"] = kind,
            ["targetRelativePath"] = targetRelativePath,
        };
        if (cellId is { } cellIdValue)
        {
            input["cellId"] = cellIdValue;
        }

        if (strip is not null)
        {
            input["strip"] = strip;
        }

        if (gridColumns is { } gridColumnsValue)
        {
            input["gridColumns"] = gridColumnsValue;
        }

        return await Run("pixelart.exportPng", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Renders a pixel-art selection to a PNG preview file.</summary>
    [Description("Render one selection of a pixel-art document to a preview PNG: exactly one of cellId, tileId, animation (name + optional frameIndex, 0-based), or tilemap=true for the whole tilemap. targetRelativePath is the project-relative PNG path to write (omit to let the editor place a scratch preview file). Writes the PNG file.")]
    public async Task<CallToolResult> PixelArtRenderPreview(
        [Description("Project-relative pixel-art document path from pixelart_list")] string relativePath,
        [Description("Cell id to render; omit when another selector is used")] int? cellId = null,
        [Description("Tile-bank id to render, e.g. 'moss_top'; omit when another selector is used")] string? tileId = null,
        [Description("Animation clip name to render a frame of; pair with animationFrameIndex")] string? animationName = null,
        [Description("0-based frame index within the animation; omit for frame 0")] int? animationFrameIndex = null,
        [Description("Render the whole tilemap; omit when another selector is used")] bool? tilemap = null,
        [Description("Optional project-relative PNG path to write; omit to let the editor place the preview file")] string? targetRelativePath = null,
        CancellationToken cancellation = default)
    {
        var input = new JsonObject
        {
            ["relativePath"] = relativePath,
        };
        if (cellId is { } cellIdValue)
        {
            input["cellId"] = cellIdValue;
        }

        if (tileId is not null)
        {
            input["tileId"] = tileId;
        }

        if (animationName is not null)
        {
            var animation = new JsonObject
            {
                ["name"] = animationName,
            };
            if (animationFrameIndex is { } frameIndexValue)
            {
                animation["frameIndex"] = frameIndexValue;
            }

            input["animation"] = animation;
        }

        if (tilemap is { } tilemapValue)
        {
            input["tilemap"] = tilemapValue;
        }

        if (targetRelativePath is not null)
        {
            input["targetRelativePath"] = targetRelativePath;
        }

        return await Run("pixelart.renderPreview", input, cancellation).ConfigureAwait(false);
    }

    /// <summary>Saves a Lospec-style palette file.</summary>
    [Description("Save a palette as a Lospec-style .hex file in the project's palette folder: name becomes the file name; colors is a JSON array of hex strings like [\"#FF0000\", \"#00FF00\"]. Useful to author palettes before binding them into a document with pixelart_patch_palette. Writes the .hex file.")]
    public async Task<CallToolResult> PixelArtSavePalette(
        [Description("Palette name (becomes '<name>.hex')")] string name,
        [Description("JSON array of hex color strings, e.g. [\"#1A1C2C\", \"#5D275D\"]")] JsonElement colors,
        CancellationToken cancellation)
        => await Run("pixelart.savePalette", new { name, colors = JsonNode.Parse(colors.GetRawText()) }, cancellation).ConfigureAwait(false);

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
            if (IsUnknownCommand(response))
            {
                // Stale or missing startup catalog: re-probe once
                // (cooldown-gated) and retry a single time.
                await TryRefreshCatalogAsync(cancellation).ConfigureAwait(false);
                response = await Client.RequestAsync(commandId, input, cancellation).ConfigureAwait(false);
            }
            return response.Ok ? Ok(response) : Fail(response.Error ?? "CommandFailed", response.Message);
        }
        catch (EditorNotRunningException)
        {
            return Fail("EditorOffline", "The Tesseract2D editor is not running; start it and retry (the catalog re-probes automatically on the next call; curated tools reappear after restarting the MCP server).");
        }
        catch (BridgeException exception)
        {
            return Fail("BridgeError", exception.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            // The MCP SDK reports any exception escaping a tool as the opaque
            // "An error occurred invoking '<tool>'" (ISS-001/009): map every
            // failure to an actionable result instead.
            return Fail("BridgeError", $"Tool '{commandId}' failed unexpectedly: [{exception.GetType().Name}] {exception.Message}");
        }
    }

    /// <summary>Whether the editor rejected the request's command id itself (not the command's own input).</summary>
    private static bool IsUnknownCommand(PipeResponse response)
        => !response.Ok && string.Equals(response.Error, CommandNotFoundCode, StringComparison.Ordinal);

    // ---------------------------------------------------------------------
    // Lazy catalog re-probe
    // ---------------------------------------------------------------------

    /// <summary>
    /// Re-fetches the command catalog from the editor, subject to the re-probe
    /// policy. Triggered only by evidence the cached snapshot is stale or
    /// missing: a dispatch rejected as an unknown command id (locally or by
    /// the editor), or t2d_batch finding <c>command.batch</c> absent.
    ///
    /// Policy: the first trigger in a session probes immediately (one-shot —
    /// an MCP server started before the editor recovers the passthrough as
    /// soon as it is first used); after that, at most one probe per
    /// <see cref="ReprobeCooldown"/>, so repeated failing calls cannot thrash
    /// the pipe. The cooldown slot is reserved under <see cref="_probeGate"/>
    /// before any I/O, so concurrent tool calls share a single probe.
    ///
    /// Known limitation: MCP tools are registered once at server startup
    /// (ToolCatalog.Build), so a re-probe cannot re-register curated tools
    /// mid-session — it only refreshes the snapshot behind
    /// <see cref="IsCommandAvailable"/> and the passthrough validation.
    /// </summary>
    private async Task<bool> TryRefreshCatalogAsync(CancellationToken cancellation)
    {
        lock (_probeGate)
        {
            var now = DateTime.UtcNow;
            if (_lastProbeUtc != DateTime.MinValue && now - _lastProbeUtc < ReprobeCooldown)
            {
                return false;
            }

            _lastProbeUtc = now;
        }

        try
        {
            var catalog = await BridgeConnect.DescribeAsync(Client, cancellation).ConfigureAwait(false);
            _catalog = catalog;
            Diagnostics.WriteLine($"[t2d] catalog re-probed: {catalog.Commands.Count} commands in catalog.");
            return true;
        }
        catch (BridgeException exception)
        {
            Diagnostics.WriteLine("[t2d] catalog re-probe failed: " + exception.Message);
            return false;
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

/// <summary>
/// Options for <c>viewport_screenshot</c>. Both fields are optional; the
/// defaults (scale 1.0, no thumbnail) preserve the original behavior: a
/// full-resolution scratch file and no image data in the result.
/// </summary>
/// <param name="Scale">
/// Downscale factor for the saved PNG (0.1–1.0, default 1.0). The capture stays
/// full-res on the viewport thread; only the written file is resampled.
/// </param>
/// <param name="IncludeThumbnail">
/// When true the result additionally carries a base64 PNG thumbnail (at most
/// 256px on the long side) within the bridge's line-cap budget; an oversized
/// thumbnail is omitted and the result's issue field says so.
/// </param>
public sealed record ViewportScreenshotOptions(double Scale = 1.0, bool IncludeThumbnail = false);
