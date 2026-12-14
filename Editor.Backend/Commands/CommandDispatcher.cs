using System.Text.Json;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Tools;
using Editor.Backend.Transactions;

namespace Editor.Backend.Commands;

public sealed class CommandDispatcher
{
    private const string DescribeCommandId = "command.describe";

    /// <summary>
    /// Dispatches several sub-requests in one round-trip. Handled inside the
    /// dispatcher's dispatch path (not as an ordinary handler) so each
    /// sub-request goes through the same TryGet/validate/guard/execute core
    /// used for top-level requests, sequentially and without recursion into
    /// the public <see cref="DispatchAsync"/>.
    /// </summary>
    private const string BatchCommandId = "command.batch";

    /// <summary>Upper bound for <c>command.batch</c> sub-requests per call.</summary>
    public const int MaxBatchRequests = 100;

    private readonly CommandCatalog _catalog;
    private readonly EventBus _eventBus;
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack;
    private readonly ToolRegistry? _tools;
    private readonly EditorModeGuard _modeGuard;

    public CommandDispatcher(
        CommandCatalog catalog,
        EventBus eventBus,
        DirtyState dirtyState,
        UndoStack undoStack,
        ToolRegistry? tools = null,
        EditorModeGuard? modeGuard = null)
    {
        _catalog = catalog;
        _eventBus = eventBus;
        _dirtyState = dirtyState;
        _undoStack = undoStack;
        _tools = tools;
        _modeGuard = modeGuard ?? new EditorModeGuard(() => SimulationModes.Editor);
        RegisterCoreCommands(catalog);
    }

    /// <summary>
    /// Zero-side-effect status probe for the AI bridge: the dispatcher answers,
    /// so the command doubles as proof the bridge/editor process is alive and
    /// reports the trivially-available session state (project open, simulation
    /// mode, dirty, undo). Used by the MCP/CLI bridge as its ping; see
    /// T2D.Cli ToolBridge.EditorStatus, which merges bridge-side state around it.
    /// </summary>
    private void RegisterEditorStatus(CommandCatalog catalog)
    {
        catalog.Register(
            new CommandMetadata(
                Id: "editor.status",
                Title: "Editor Status",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "project:read" },
                Undoable: false,
                MutatesScene: false),
            (_, _) =>
            {
                var engineContext = Engine.Core.Runtime.EngineContext.Current;
                var commandCount = _catalog.DescribeAsync().GetAwaiter().GetResult().Count;
                return JsonSerializer.SerializeToElement(new
                {
                    editorRunning = true,
                    projectOpen = engineContext.IsProjectLoaded,
                    projectRoot = engineContext.CurrentProjectRoot,
                    projectName = engineContext.CurrentProjectName,
                    simulationMode = _modeGuard.CurrentMode,
                    sceneSwapInProgress = _modeGuard.IsSceneSwapInProgress,
                    dirty = _dirtyState.IsDirty,
                    canUndo = _undoStack.CanUndo,
                    canRedo = _undoStack.CanRedo,
                    registeredCommands = commandCount,
                });
            });
    }

    /// <summary>
    /// Core commands the dispatcher itself owns (they need the dispatcher's
    /// private undo stack, dirty state, and dispatch core). Registered into
    /// the shared catalog so command.describe lists them like every other
    /// command; the host derives RegisteredCommandIds from the catalog after
    /// the dispatcher is constructed.
    /// </summary>
    private void RegisterCoreCommands(CommandCatalog catalog)
    {
        RegisterEditorStatus(catalog);

        catalog.Register(
            new CommandMetadata(
                Id: "undo.execute",
                Title: "Undo",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "commands:execute" },
                Undoable: false,
                MutatesScene: false,
                RequiresEditorMode: true),
            (_, _) => JsonSerializer.SerializeToElement(new { performed = _undoStack.Undo() is not null }));

        catalog.Register(
            new CommandMetadata(
                Id: "redo.execute",
                Title: "Redo",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "commands:execute" },
                Undoable: false,
                MutatesScene: false,
                RequiresEditorMode: true),
            (_, _) => JsonSerializer.SerializeToElement(new { performed = _undoStack.Redo() is not null }));

        catalog.Register(
            new CommandMetadata(
                Id: "project.dirty.get",
                Title: "Get Dirty State",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "project:read" },
                Undoable: false,
                MutatesScene: false),
            (_, _) => JsonSerializer.SerializeToElement(new { dirty = _dirtyState.IsDirty }));

        // Metadata-only registration: the dispatch path special-cases
        // command.batch before the catalog lookup, so this handler is never
        // invoked. Registering it keeps the command discoverable through
        // command.describe and rejected as a nested sub-request.
        catalog.Register(
            new CommandMetadata(
                Id: BatchCommandId,
                Title: "Batch Commands",
                InputSchema: JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    required = new[] { "requests" },
                    properties = new
                    {
                        requests = new
                        {
                            type = "array",
                            items = new
                            {
                                type = "object",
                                properties = new
                                {
                                    command = new { type = "string" },
                                    input = new { type = "object" },
                                },
                            },
                        },
                    },
                }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "commands:execute" },
                Undoable: false,
                MutatesScene: false),
            (_, _) => throw new InvalidOperationException(
                "command.batch is handled by the dispatcher's dispatch path and cannot be invoked as an ordinary handler."));
    }

    public Task<CommandResult> DispatchAsync(CommandRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Id == BatchCommandId)
        {
            return DispatchBatchAsync(request, cancellationToken);
        }

        return DispatchCoreAsync(request, cancellationToken);
    }

    private async Task<CommandResult> DispatchCoreAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        using var transaction = TransactionScope.Begin(cancellationToken);
        var context = transaction.Context;

        if (request.Id == DescribeCommandId)
        {
            var descriptions = await _catalog.DescribeAsync();
            var describeOutput = BuildDescribePayload(descriptions, _tools);
            transaction.Commit();
            return new CommandResult(true, describeOutput, new List<EditorEvent>(), null);
        }

        if (!_catalog.TryGet(request.Id, out var metadata, out var handler))
        {
            transaction.Abort();
            return Fail(request.Id, CommandErrors.CommandNotFound, $"Unknown command id '{request.Id}'.");
        }

        if (_modeGuard.IsPlaying && (metadata.MutatesScene || metadata.RequiresEditorMode))
        {
            transaction.Abort();
            return Fail(
                request.Id,
                CommandErrors.EditorCommandBlocked,
                $"Command '{request.Id}' is unavailable while the simulation is playing.");
        }

        if (_modeGuard.IsSceneSwapInProgress && metadata.MutatesScene)
        {
            transaction.Abort();
            return Fail(
                request.Id,
                CommandErrors.EditorCommandBlocked,
                $"Command '{request.Id}' is unavailable while the scene is being reloaded; try again in a moment.");
        }

        if (!TryValidate(request.Input, metadata.InputSchema, out var errorCode))
        {
            transaction.Abort();
            return Fail(request.Id, errorCode!, $"Input validation failed for command '{request.Id}'.");
        }

        JsonElement output;
        try
        {
            output = metadata.RunsOnWorker
                ? await Task.Run(() => handler(request.Input, context), cancellationToken)
                : handler(request.Input, context);
        }
        catch (OperationCanceledException)
        {
            transaction.Abort();
            throw;
        }
        catch (CommandBlockedException ex)
        {
            transaction.Abort();
            return Fail(request.Id, ex.ErrorCode, ex.Message);
        }
        catch (Exception ex)
        {
            transaction.Abort();
            return Fail(request.Id, CommandErrors.CommandFailed, ex.Message);
        }

        var source = request.Source ?? request.Id;
        var events = new List<EditorEvent>(metadata.EmittedEvents.Count + 1);
        foreach (var eventType in context.SuppressEmittedEvents
                     ? Array.Empty<string>()
                     : metadata.EmittedEvents)
        {
            if (eventType == EditorEventTypes.DirtyStateChanged)
            {
                continue;
            }

            var editorEvent = new EditorEvent(eventType, output, source);
            events.Add(editorEvent);
            _eventBus.Publish(editorEvent);
        }

        if (metadata.MutatesScene)
        {
            events.Add(_dirtyState.MarkDirty(source));
        }

        if (metadata.Undoable)
        {
            var undoAction = new CommandUndoAction();
            transaction.AddUndo(undoAction);
            _undoStack.Push(source, undoAction);
        }

        transaction.Commit();

        return CommandResult.FromSuccess(output, events);
    }

    /// <summary>
    /// Runs each sub-request sequentially through the same core used for
    /// top-level dispatches (own transaction, guard check, validation, event
    /// fan-out, dirty marking, undo push per sub-request). A failing
    /// sub-request never aborts the batch; the response carries one entry per
    /// sub-request in order, and the top-level result is ok only when every
    /// sub-request succeeded (error code BatchPartialFailure otherwise).
    /// Sub-requests are NOT executed concurrently with each other, and
    /// nested command.batch entries are rejected per-entry instead of
    /// recursing.
    /// </summary>
    private async Task<CommandResult> DispatchBatchAsync(CommandRequest request, CancellationToken cancellationToken)
    {
        List<BatchSubRequest>? subRequests;
        try
        {
            subRequests = ParseBatchInput(request.Input);
        }
        catch (Exception ex)
        {
            return Fail(BatchCommandId, CommandErrors.InvalidInput, ex.Message);
        }

        var results = new List<JsonElement>(subRequests.Count);
        var allOk = true;
        var failures = 0;
        // Batch scope: handlers that defer heavy per-operation work register it
        // here; disposing flushes the coalesced work once after the loop.
        using var batchScope = CommandBatchScope.Begin();
        foreach (var subRequest in subRequests)
        {
            if (subRequest.Error is not null)
            {
                allOk = false;
                results.Add(BatchEntry(false, JsonSerializer.SerializeToElement(new { }), subRequest.Error, subRequest.Message));
                continue;
            }

            CommandResult subResult;
            try
            {
                subResult = await DispatchCoreAsync(
                    new CommandRequest(subRequest.Command!, subRequest.Input),
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                subResult = CommandResult.FromFailure(CommandErrors.CommandFailed, Array.Empty<EditorEvent>(), ex.Message);
            }

            if (subResult.Success)
            {
                results.Add(BatchEntry(true, subResult.Output, null, subResult.Message));
                continue;
            }

            allOk = false;
            failures++;
            results.Add(BatchEntry(false, subResult.Output, subResult.Error, subResult.Message));
        }

        var output = JsonSerializer.SerializeToElement(new { results });
        return new CommandResult(
            allOk,
            output,
            Array.Empty<EditorEvent>(),
            allOk ? null : "BatchPartialFailure",
            allOk ? null : $"{failures} of {subRequests.Count} batch sub-requests failed.");
    }

    private static JsonElement BatchEntry(bool ok, JsonElement output, string? error, string? message)
        => JsonSerializer.SerializeToElement(new { ok, output, error, message });

    private static List<BatchSubRequest> ParseBatchInput(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object
            || !input.TryGetProperty("requests", out var requests)
            || requests.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("command.batch requires a 'requests' array of { command, input } objects.");
        }

        var entries = new List<BatchSubRequest>();
        foreach (var entry in requests.EnumerateArray())
        {
            if (entries.Count >= MaxBatchRequests)
            {
                throw new ArgumentException(
                    $"command.batch accepts at most {MaxBatchRequests} sub-requests per call.");
            }

            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("command", out var command)
                || command.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(command.GetString()))
            {
                entries.Add(new BatchSubRequest(null, default, CommandErrors.InvalidInput, "Each batch entry requires a 'command' string."));
                continue;
            }

            var commandId = command.GetString()!;
            if (commandId == BatchCommandId)
            {
                entries.Add(new BatchSubRequest(null, default, CommandErrors.InvalidInput, "Nested command.batch entries are not supported."));
                continue;
            }

            var subInput = entry.TryGetProperty("input", out var inputElement) && inputElement.ValueKind == JsonValueKind.Object
                ? inputElement
                : JsonSerializer.SerializeToElement(new { });
            entries.Add(new BatchSubRequest(commandId, subInput, null, null));
        }

        if (entries.Count == 0)
        {
            throw new ArgumentException("command.batch requires at least one sub-request.");
        }

        return entries;
    }

    private sealed record BatchSubRequest(string? Command, JsonElement Input, string? Error, string? Message);

    private CommandResult Fail(string commandId, string errorCode, string message)
    {
        var commandFailed = new EditorEvent(EditorEventTypes.CommandFailed, JsonSerializer.SerializeToElement(new { code = errorCode, message }), commandId);
        _eventBus.Publish(commandFailed);
        // The message rides the result too so the bridge can surface the real
        // reason to the frontend instead of the generic code description.
        return CommandResult.FromFailure(errorCode, new List<EditorEvent> { commandFailed }, message);
    }

    private static bool TryValidate(JsonElement input, JsonElement schema, out string? errorCode)
    {
        try
        {
            errorCode = CommandValidator.IsValid(input, schema) ? null : CommandErrors.InvalidInput;
            return errorCode is null;
        }
        catch (Exception)
        {
            errorCode = CommandErrors.InvalidInput;
            return false;
        }
    }

    private static JsonElement BuildDescribePayload(
        IReadOnlyList<CommandMetadata> descriptions,
        ToolRegistry? tools)
    {
        var listedIds = descriptions.Select(metadata => metadata.Id).ToHashSet(StringComparer.Ordinal);
        var entries = new List<object>(descriptions.Count);
        foreach (var metadata in descriptions)
        {
            entries.Add(new
            {
                id = metadata.Id,
                title = metadata.Title,
                inputSchema = metadata.InputSchema.GetRawText(),
                outputShape = metadata.OutputShape.GetRawText(),
                emits = metadata.EmittedEvents.ToArray(),
                permissions = metadata.Permissions.ToArray(),
                undoable = metadata.Undoable,
                mutatesScene = metadata.MutatesScene,
                mutatesFiles = metadata.MutatesFiles,
                requiresEditorMode = metadata.RequiresEditorMode,
                available = true,
                unavailableReason = (string?)null,
                handler = (string?)null,
            });
        }

        // Tier-3 declarations stay metadata-only in Alpha: they are discoverable, but no
        // handler assembly is loaded and no executable catalog registration is created.
        if (tools is not null)
        {
            foreach (var contributed in tools.Manifests.SelectMany(manifest => manifest.ContributedCommands))
            {
                if (!listedIds.Add(contributed.Id))
                {
                    continue;
                }

                entries.Add(new
                {
                    id = contributed.Id,
                    title = contributed.Id,
                    inputSchema = contributed.Input.ValueKind == JsonValueKind.Undefined
                        ? "{\"type\":\"object\"}"
                        : contributed.Input.GetRawText(),
                    outputShape = "{\"type\":\"object\"}",
                    emits = contributed.Emits.ToArray(),
                    permissions = contributed.Permissions.ToArray(),
                    undoable = false,
                    mutatesScene = false,
                    requiresEditorMode = false,
                    available = false,
                    unavailableReason = "Tier3HandlerUnavailable",
                    handler = contributed.Handler,
                });
            }
        }

        return JsonSerializer.SerializeToElement(entries);
    }
}
