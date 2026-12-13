using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Xunit;

namespace Editor.Backend.Tests;

public class CommandDispatcherTests
{
    private const string SuccessCommandId = "success.command";
    private const string FailingCommandId = "failing.command";
    private const string DescribeCommandId = "command.describe";

    [Fact]
    public async Task SuccessCommandReturnsSuccessOutputCommandEventAndDirtyStateChanged()
    {
        var catalog = new CommandCatalog();
        catalog.Register(CreateSuccessMetadata(), CreateSuccessHandler());
        var (dispatcher, dirtyState, undoStack) = CreateDispatcher(catalog);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest(SuccessCommandId, JsonSerializer.SerializeToElement(new { value = 7 })));

        Assert.True(result.Success);
        Assert.True(result.Output.TryGetProperty("applied", out var applied));
        Assert.True(applied.ValueKind == JsonValueKind.True);

        var commandEvents = result.Events.Where(e => e.Type == "SuccessCommandApplied").ToList();
        Assert.Single(commandEvents);
        Assert.Equal(SuccessCommandId, commandEvents[0].Source);

        var dirtyEvents = result.Events.Where(e => e.Type == "DirtyStateChanged").ToList();
        Assert.Single(dirtyEvents);
        Assert.Equal(SuccessCommandId, dirtyEvents[0].Source);

        Assert.Equal(2, result.Events.Count);
        Assert.True(dirtyState.IsDirty);
        Assert.True(undoStack.CanUndo);
    }

    [Fact]
    public async Task FailingCommandWithMutationThenThrowRollsBackAndEmitsCommandFailed()
    {
        var mutated = false;
        var catalog = new CommandCatalog();
        catalog.Register(CreateFailingMetadata(), (input, context) =>
        {
            context.AddUndo(new TestUndoAction(() => mutated = false, () => { }));
            mutated = true;
            throw new InvalidOperationException("mutation failed");
        });
        var (dispatcher, dirtyState, undoStack) = CreateDispatcher(catalog);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest(FailingCommandId, JsonSerializer.SerializeToElement(new { value = 7 })));

        Assert.False(result.Success);
        Assert.Equal("CommandFailed", result.Error);
        Assert.Single(result.Events);
        var commandFailed = result.Events[0];
        Assert.Equal("CommandFailed", commandFailed.Type);
        Assert.Equal(FailingCommandId, commandFailed.Source);
        Assert.True(commandFailed.Payload.TryGetProperty("code", out var code));
        Assert.Equal("CommandFailed", code.GetString());
        Assert.True(commandFailed.Payload.TryGetProperty("message", out var message));
        Assert.Equal("mutation failed", message.GetString());
        Assert.Equal(0, result.Events.Count(e => e.Type == "DirtyStateChanged"));
        Assert.False(dirtyState.IsDirty);
        Assert.False(mutated);
        Assert.False(undoStack.CanUndo);
    }

    [Fact]
    public async Task CommandDescribeDispatchReturnsAllRegisteredMetadata()
    {
        var catalog = new CommandCatalog();
        catalog.Register(CreateSuccessMetadata(), CreateSuccessHandler());
        catalog.Register(CreateFailingMetadata(), CreateFailingHandler());
        var (dispatcher, dirtyState, undoStack) = CreateDispatcher(catalog);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest(DescribeCommandId, JsonSerializer.SerializeToElement(new { })));

        Assert.True(result.Success);
        Assert.Empty(result.Events);
        Assert.False(dirtyState.IsDirty);
        Assert.False(undoStack.CanUndo);

        using var document = JsonDocument.Parse(result.Output.GetRawText());
        Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
        Assert.True(document.RootElement.GetArrayLength() >= 2);
        var ids = new List<string>();
        for (var index = 0; index < document.RootElement.GetArrayLength(); index++)
        {
            var id = document.RootElement[index].GetProperty("id").GetString()!;
            // The dispatcher also self-registers its core commands (undo.execute,
            // redo.execute, project.dirty.get, command.batch); this test only
            // asserts the catalog entries it registered itself.
            if (!DispatcherCoreCommands.IsCoreCommandId(id))
            {
                ids.Add(id);
            }
        }
        Assert.Equal(2, ids.Count);
        Assert.Contains(SuccessCommandId, ids);
        Assert.Contains(FailingCommandId, ids);
    }

    [Fact]
    public async Task DescribeReturnsMetadataForEveryRegisteredCommand()
    {
        var catalog = new CommandCatalog();
        catalog.Register(CreateSuccessMetadata(), CreateSuccessHandler());
        catalog.Register(CreateFailingMetadata(), CreateFailingHandler());

        var descriptions = await catalog.DescribeAsync();

        Assert.Equal(2, descriptions.Count);
        var success = descriptions.FirstOrDefault(d => d.Id == SuccessCommandId);
        Assert.NotNull(success);
        Assert.Equal("Success Command", success.Title);
        Assert.True(success.InputSchema.ValueKind == JsonValueKind.Object);
        Assert.True(success.OutputShape.ValueKind == JsonValueKind.Object);
        Assert.Equal(new[] { "SuccessCommandApplied" }, success.EmittedEvents.ToArray());
        Assert.Equal(new[] { "commands:execute" }, success.Permissions.ToArray());
        Assert.True(success.Undoable);

        var failing = descriptions.FirstOrDefault(d => d.Id == FailingCommandId);
        Assert.NotNull(failing);
        Assert.False(failing.Undoable);
    }

    [Fact]
    public async Task MetadataDeclaringDirtyStateChangedEmitsDirtyStateChangedOnce()
    {
        var catalog = new CommandCatalog();
        catalog.Register(CreateDirtyEmittingMetadata(), CreateSuccessHandler());
        var (dispatcher, dirtyState, undoStack) = CreateDispatcher(catalog);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest(SuccessCommandId, JsonSerializer.SerializeToElement(new { value = 7 })));

        Assert.True(result.Success);
        var eventTypes = result.Events.Select(e => e.Type).ToList();
        Assert.Contains("SomethingChanged", eventTypes);
        Assert.Equal(2, result.Events.Count);
        Assert.Equal(1, result.Events.Count(e => e.Type == "DirtyStateChanged"));
        Assert.True(dirtyState.IsDirty);
    }

    [Fact]
    public async Task InvalidInputDoesNotInvokeMutationDelegate()
    {
        var invoked = false;
        var catalog = new CommandCatalog();
        catalog.Register(CreateValidatedMetadata(), (input, context) =>
        {
            invoked = true;
            return JsonSerializer.SerializeToElement(new { ok = true });
        });
        var (dispatcher, dirtyState, undoStack) = CreateDispatcher(catalog);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest("validate.command", JsonSerializer.SerializeToElement(new { })));

        Assert.False(result.Success);
        Assert.Equal("InvalidInput", result.Error);
        Assert.False(invoked);
        Assert.Single(result.Events);
        var commandFailed = result.Events[0];
        Assert.Equal("CommandFailed", commandFailed.Type);
        Assert.Equal("validate.command", commandFailed.Source);
        Assert.True(commandFailed.Payload.TryGetProperty("code", out var code));
        Assert.Equal("InvalidInput", code.GetString());
        Assert.True(commandFailed.Payload.TryGetProperty("message", out var message));
        Assert.False(string.IsNullOrWhiteSpace(message.GetString()));
        Assert.False(dirtyState.IsDirty);
    }

    [Fact]
    public async Task InvalidSchemaKindReturnsInvalidInputInsteadOfThrowing()
    {
        var invoked = false;
        var catalog = new CommandCatalog();
        catalog.Register(CreateDefaultSchemaMetadata(), (input, context) =>
        {
            invoked = true;
            return JsonSerializer.SerializeToElement(new { ok = true });
        });
        var (dispatcher, dirtyState, undoStack) = CreateDispatcher(catalog);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest("default-schema.command", JsonSerializer.SerializeToElement(new { value = 1 })));

        Assert.False(result.Success);
        Assert.Equal("InvalidInput", result.Error);
        Assert.False(invoked);
        Assert.Single(result.Events);
        var commandFailed = result.Events[0];
        Assert.Equal("CommandFailed", commandFailed.Type);
        Assert.Equal("default-schema.command", commandFailed.Source);
        Assert.True(commandFailed.Payload.TryGetProperty("code", out var code));
        Assert.Equal("InvalidInput", code.GetString());
        Assert.True(commandFailed.Payload.TryGetProperty("message", out var message));
        Assert.False(string.IsNullOrWhiteSpace(message.GetString()));
        Assert.False(dirtyState.IsDirty);
    }

    [Fact]
    public async Task UnknownCommandPublishesCommandFailedWithCommandNotFoundCode()
    {
        var catalog = new CommandCatalog();
        var (dispatcher, dirtyState, undoStack) = CreateDispatcher(catalog);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest("missing.command", JsonSerializer.SerializeToElement(new { })));

        Assert.False(result.Success);
        Assert.Equal("CommandNotFound", result.Error);
        Assert.Single(result.Events);
        var commandFailed = result.Events[0];
        Assert.Equal("CommandFailed", commandFailed.Type);
        Assert.Equal("missing.command", commandFailed.Source);
        Assert.True(commandFailed.Payload.TryGetProperty("code", out var code));
        Assert.Equal("CommandNotFound", code.GetString());
        Assert.True(commandFailed.Payload.TryGetProperty("message", out var message));
        Assert.Contains("missing.command", message.GetString());
        Assert.Equal(0, result.Events.Count(e => e.Type == "DirtyStateChanged"));
        Assert.False(dirtyState.IsDirty);
    }

    [Fact]
    public void RegisterDuplicateCommandIdWithoutOverrideThrows()
    {
        var catalog = new CommandCatalog();
        catalog.Register(CreateSuccessMetadata(), CreateSuccessHandler());
        Assert.Throws<InvalidOperationException>(
            () => catalog.Register(CreateSuccessMetadata(), CreateSuccessHandler()));
    }

    [Fact]
    public async Task RegisterDuplicateCommandIdWithOverrideReplaces()
    {
        var catalog = new CommandCatalog();
        catalog.Register(CreateSuccessMetadata(), CreateSuccessHandler());
        catalog.Register(CreateSuccessMetadata(), CreateSuccessHandler(), allowOverride: true);

        var descriptions = await catalog.DescribeAsync();

        Assert.Single(descriptions);
    }

    [Fact]
    public async Task WorkerFlaggedCommandRunsHandlerOnAThreadPoolThread()
    {
        var onThreadPool = false;
        const string workerId = "worker.command";
        var catalog = new CommandCatalog();
        catalog.Register(CreateWorkerMetadata(workerId), (input, context) =>
        {
            onThreadPool = Thread.CurrentThread.IsThreadPoolThread;
            return JsonSerializer.SerializeToElement(new { applied = true });
        });
        var (dispatcher, _, _) = CreateDispatcher(catalog);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest(workerId, JsonSerializer.SerializeToElement(new { })));

        Assert.True(result.Success);
        Assert.True(result.Output.TryGetProperty("applied", out var applied));
        Assert.True(applied.ValueKind == JsonValueKind.True);
        Assert.True(onThreadPool);
    }

    [Fact]
    public async Task NonFlaggedCommandRunsHandlerInlineOnTheCallingThread()
    {
        var handlerThreadId = 0;
        var catalog = new CommandCatalog();
        catalog.Register(CreateReadOnlyMetadata("read.only.command"), (input, context) =>
        {
            handlerThreadId = Environment.CurrentManagedThreadId;
            return JsonSerializer.SerializeToElement(new { ok = true });
        });
        var (dispatcher, _, _) = CreateDispatcher(catalog);

        var callerThreadId = Environment.CurrentManagedThreadId;
        var result = await dispatcher.DispatchAsync(
            new CommandRequest("read.only.command", JsonSerializer.SerializeToElement(new { })));

        Assert.True(result.Success);
        Assert.Equal(callerThreadId, handlerThreadId);
    }

    [Fact]
    public void PushClearsRedoStack()
    {
        var undoStack = new UndoStack();
        var first = new TestUndoAction(() => { }, () => { });
        undoStack.Push("command.a", first);
        undoStack.Undo();
        Assert.True(undoStack.CanRedo);

        var second = new TestUndoAction(() => { }, () => { });
        undoStack.Push("command.b", second);

        Assert.False(undoStack.CanRedo);
        Assert.Null(undoStack.Redo());
    }

    [Fact]
    public void UndoStackUndoesAndRedoesRegisteredActions()
    {
        var undoStack = new UndoStack();
        var undoInvoked = false;
        var redoInvoked = false;
        var action = new RecordingUndoAction(() => undoInvoked = true, () => redoInvoked = true);
        undoStack.Push("sample.command", action);

        Assert.True(undoStack.CanUndo);
        undoStack.Undo();
        Assert.True(undoInvoked);
        Assert.True(undoStack.CanRedo);
        undoStack.Redo();
        Assert.True(redoInvoked);
        Assert.False(undoStack.CanRedo);
        Assert.True(undoStack.CanUndo);
    }

    [Fact]
    public void DirtyStateMarkCleanClearsDirtyFlag()
    {
        var eventBus = new EventBus();
        var dirtyState = new DirtyState(eventBus);

        Assert.False(dirtyState.IsDirty);
        dirtyState.MarkDirty("success.command");
        Assert.True(dirtyState.IsDirty);

        var cleanEvent = dirtyState.MarkClean("success.command");
        Assert.False(dirtyState.IsDirty);
        Assert.Equal("DirtyStateChanged", cleanEvent.Type);
    }

    [Fact]
    public void EventBusDeliversPublishedEventsToSubscribers()
    {
        var eventBus = new EventBus();
        EditorEvent? received = null;
        using var subscription = eventBus.Subscribe(e => received = e);
        eventBus.Publish(new EditorEvent("SomethingHappened", JsonSerializer.SerializeToElement(new { }), "success.command"));

        Assert.NotNull(received);
        Assert.Equal("SomethingHappened", received.Type);
    }

    [Fact]
    public void EditorModeGuardReportsPlayingOnlyForPlayingMode()
    {
        var mode = SimulationModes.Editor;
        var guard = new EditorModeGuard(() => mode);

        Assert.False(guard.IsPlaying);

        mode = SimulationModes.Playing;
        Assert.True(guard.IsPlaying);

        mode = SimulationModes.Paused;
        Assert.False(guard.IsPlaying);
    }

    [Fact]
    public async Task DispatcherBlocksMutatingCommandsWhilePlaying()
    {
        var invoked = false;
        var catalog = new CommandCatalog();
        catalog.Register(CreateSuccessMetadata(), (input, context) =>
        {
            invoked = true;
            return JsonSerializer.SerializeToElement(new { applied = true });
        });
        var (dispatcher, dirtyState, eventBus) = CreateGuardedDispatcher(catalog, () => SimulationModes.Playing);
        var published = new List<EditorEvent>();
        using var subscription = eventBus.Subscribe(published.Add);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest(SuccessCommandId, JsonSerializer.SerializeToElement(new { value = 7 })));

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, result.Error);
        Assert.False(invoked);
        Assert.False(dirtyState.IsDirty);
        var failed = Assert.Single(result.Events);
        Assert.Equal(EditorEventTypes.CommandFailed, failed.Type);
        Assert.Equal(CommandErrors.EditorCommandBlocked, failed.Payload.GetProperty("code").GetString());
        Assert.Equal(EditorEventTypes.CommandFailed, Assert.Single(published).Type);
    }

    [Fact]
    public async Task DispatcherBlocksEditorOnlyCommandsWhilePlaying()
    {
        var invoked = false;
        const string editorOnlyId = "editor.only.command";
        var catalog = new CommandCatalog();
        catalog.Register(CreateEditorOnlyMetadata(editorOnlyId), (input, context) =>
        {
            invoked = true;
            return JsonSerializer.SerializeToElement(new { applied = true });
        });
        var (dispatcher, _, _) = CreateGuardedDispatcher(catalog, () => SimulationModes.Playing);

        var result = await dispatcher.DispatchAsync(
            new CommandRequest(editorOnlyId, JsonSerializer.SerializeToElement(new { })));

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, result.Error);
        Assert.False(invoked);
    }

    [Fact]
    public async Task DispatcherRejectsMutatingCommandsWhileASceneSwapIsInProgress()
    {
        var invoked = false;
        const string mutatingId = "mutating.command";
        const string readOnlyId = "read.only.command";
        var catalog = new CommandCatalog();
        var mutatingMetadata = new CommandMetadata(
            Id: mutatingId,
            Title: mutatingId,
            InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
            OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
            EmittedEvents: Array.Empty<string>(),
            Permissions: new[] { "commands:execute" },
            Undoable: false,
            MutatesScene: true);
        catalog.Register(mutatingMetadata, (input, context) =>
        {
            invoked = true;
            return JsonSerializer.SerializeToElement(new { applied = true });
        });
        catalog.Register(CreateReadOnlyMetadata(readOnlyId), (input, context) =>
            JsonSerializer.SerializeToElement(new { ok = true }));

        var swapping = false;
        var eventBus = new EventBus();
        var (dispatcher, dirtyState, _) = (
            new CommandDispatcher(
                catalog,
                eventBus,
                new DirtyState(eventBus),
                new UndoStack(),
                modeGuard: new EditorModeGuard(
                    () => SimulationModes.Editor,
                    () => swapping)),
            new DirtyState(eventBus),
            eventBus);

        swapping = true;
        var mutating = await dispatcher.DispatchAsync(
            new CommandRequest(mutatingId, JsonSerializer.SerializeToElement(new { })));

        Assert.False(mutating.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, mutating.Error);
        Assert.False(invoked);

        var readOnly = await dispatcher.DispatchAsync(
            new CommandRequest(readOnlyId, JsonSerializer.SerializeToElement(new { })));

        // Read-only commands keep working during the swap window.
        Assert.True(readOnly.Success);

        swapping = false;
        var afterSwap = await dispatcher.DispatchAsync(
            new CommandRequest(mutatingId, JsonSerializer.SerializeToElement(new { })));

        Assert.True(afterSwap.Success);
        Assert.True(invoked);
    }

    [Fact]
    public async Task DispatcherAllowsReadOnlyCommandsWhilePlayingAndEditorOnlyCommandsWhilePaused()
    {
        const string readOnlyId = "read.only.command";
        const string editorOnlyId = "editor.only.command";
        var catalog = new CommandCatalog();
        catalog.Register(CreateReadOnlyMetadata(readOnlyId), (input, context) => JsonSerializer.SerializeToElement(new { ok = true }));
        catalog.Register(CreateEditorOnlyMetadata(editorOnlyId), (input, context) => JsonSerializer.SerializeToElement(new { ok = true }));
        var mode = SimulationModes.Playing;
        var (dispatcher, dirtyState, _) = CreateGuardedDispatcher(catalog, () => mode);

        var readOnly = await dispatcher.DispatchAsync(
            new CommandRequest(readOnlyId, JsonSerializer.SerializeToElement(new { })));
        var blocked = await dispatcher.DispatchAsync(
            new CommandRequest(editorOnlyId, JsonSerializer.SerializeToElement(new { })));

        Assert.True(readOnly.Success);
        Assert.False(blocked.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, blocked.Error);

        mode = SimulationModes.Paused;
        var editorOnly = await dispatcher.DispatchAsync(
            new CommandRequest(editorOnlyId, JsonSerializer.SerializeToElement(new { })));

        Assert.True(editorOnly.Success);
        Assert.False(dirtyState.IsDirty);
    }

    private static (CommandDispatcher Dispatcher, DirtyState DirtyState, EventBus EventBus) CreateGuardedDispatcher(
        CommandCatalog catalog,
        Func<string> simulationModeProvider)
    {
        var eventBus = new EventBus();
        var dirtyState = new DirtyState(eventBus);
        return (
            new CommandDispatcher(
                catalog,
                eventBus,
                dirtyState,
                new UndoStack(),
                modeGuard: new EditorModeGuard(simulationModeProvider)),
            dirtyState,
            eventBus);
    }

    private static CommandMetadata CreateReadOnlyMetadata(string id) => new(
        Id: id,
        Title: id,
        InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
        OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
        EmittedEvents: Array.Empty<string>(),
        Permissions: new[] { "commands:read" },
        Undoable: false,
        MutatesScene: false);

    private static CommandMetadata CreateEditorOnlyMetadata(string id) => new(
        Id: id,
        Title: id,
        InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
        OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
        EmittedEvents: Array.Empty<string>(),
        Permissions: new[] { "commands:execute" },
        Undoable: false,
        MutatesScene: false,
        RequiresEditorMode: true);

    private static CommandMetadata CreateWorkerMetadata(string id) => new(
        Id: id,
        Title: id,
        InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
        OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
        EmittedEvents: Array.Empty<string>(),
        Permissions: new[] { "commands:execute" },
        Undoable: false,
        MutatesScene: false,
        RunsOnWorker: true);

    private static (CommandDispatcher Dispatcher, DirtyState DirtyState, UndoStack UndoStack) CreateDispatcher(CommandCatalog catalog)
    {
        var eventBus = new EventBus();
        var dirtyState = new DirtyState(eventBus);
        var undoStack = new UndoStack();
        return (new CommandDispatcher(catalog, eventBus, dirtyState, undoStack), dirtyState, undoStack);
    }

    private static CommandHandler CreateSuccessHandler()
        => (input, context) => JsonSerializer.SerializeToElement(new { applied = true });

    private static CommandHandler CreateFailingHandler()
        => (input, context) => throw new InvalidOperationException("mutation failed");

    private static CommandMetadata CreateSuccessMetadata() => new(
        Id: SuccessCommandId,
        Title: "Success Command",
        InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
        OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
        EmittedEvents: new[] { "SuccessCommandApplied" },
        Permissions: new[] { "commands:execute" },
        Undoable: true);

    private static CommandMetadata CreateFailingMetadata() => new(
        Id: FailingCommandId,
        Title: "Failing Command",
        InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
        OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
        EmittedEvents: Array.Empty<string>(),
        Permissions: new[] { "commands:execute" },
        Undoable: false);

    private static CommandMetadata CreateValidatedMetadata() => new(
        Id: "validate.command",
        Title: "Validate Command",
        InputSchema: JsonSerializer.SerializeToElement(new { type = "object", required = new[] { "value" } }),
        OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
        EmittedEvents: Array.Empty<string>(),
        Permissions: new[] { "commands:execute" },
        Undoable: true);

    private static CommandMetadata CreateDefaultSchemaMetadata() => new(
        Id: "default-schema.command",
        Title: "Default Schema Command",
        InputSchema: default,
        OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
        EmittedEvents: Array.Empty<string>(),
        Permissions: new[] { "commands:execute" },
        Undoable: true);

    private static CommandMetadata CreateDirtyEmittingMetadata() => new(
        Id: SuccessCommandId,
        Title: "Dirty Emitting Command",
        InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
        OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
        EmittedEvents: new[] { "DirtyStateChanged", "SomethingChanged" },
        Permissions: new[] { "commands:execute" },
        Undoable: false);

    private sealed class TestUndoAction : IUndoAction
    {
        private readonly Action _undo;
        private readonly Action _redo;

        public TestUndoAction(Action undo, Action redo)
        {
            _undo = undo;
            _redo = redo;
        }

        public void Undo() => _undo();
        public void Redo() => _redo();
    }

    private sealed class RecordingUndoAction : IUndoAction
    {
        private readonly Action _undo;
        private readonly Action _redo;
        public bool UndoInvoked { get; private set; }
        public bool RedoInvoked { get; private set; }

        public RecordingUndoAction(Action undo, Action redo)
        {
            _undo = undo;
            _redo = redo;
        }

        public void Undo()
        {
            UndoInvoked = true;
            _undo();
        }

        public void Redo()
        {
            RedoInvoked = true;
            _redo();
        }
    }
}
