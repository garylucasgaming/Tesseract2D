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
    }

    public async Task<CommandResult> DispatchAsync(CommandRequest request, CancellationToken cancellationToken = default)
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
