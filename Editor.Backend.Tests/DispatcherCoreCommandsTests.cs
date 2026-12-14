using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// The dispatcher self-registers these core commands into every catalog it is
/// constructed with; describe-based tests filter them out when asserting
/// their own registrations.
/// </summary>
internal static class DispatcherCoreCommands
{
    public static readonly string[] CoreIds =
    {
        "undo.execute",
        "redo.execute",
        "project.dirty.get",
        "editor.status",
        "command.batch",
    };

    public static bool IsCoreCommandId(string id)
        => CoreIds.Contains(id, StringComparer.Ordinal);
}

/// <summary>
/// Contract tests for the dispatcher-owned core commands: <c>undo.execute</c>,
/// <c>redo.execute</c>, <c>project.dirty.get</c>, and <c>command.batch</c>.
/// The batch composes with the same per-dispatch machinery (guards,
/// validation, event fan-out, dirty marking, undo pushes) without recursion
/// into the public dispatch path.
/// </summary>
public sealed class DispatcherCoreCommandsTests
{
    private static readonly string OkCommandId = "batch.test.ok";

    private readonly EventBus _eventBus = new();
    private readonly DirtyState _dirtyState;
    private readonly UndoStack _undoStack = new();
    private readonly CommandCatalog _catalog = new();

    public DispatcherCoreCommandsTests()
    {
        _dirtyState = new DirtyState(_eventBus);
        _catalog.Register(
            new CommandMetadata(
                Id: OkCommandId,
                Title: OkCommandId,
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "commands:execute" },
                Undoable: false,
                MutatesScene: false),
            (input, _) => JsonSerializer.SerializeToElement(new { applied = true, value = input.ToString() }));
        _catalog.Register(
            new CommandMetadata(
                Id: "batch.test.mutating",
                Title: "batch.test.mutating",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "commands:execute" },
                Undoable: true,
                MutatesScene: true),
            (input, _) => JsonSerializer.SerializeToElement(new { applied = true }));
        _catalog.Register(
            new CommandMetadata(
                Id: "batch.test.throwing",
                Title: "batch.test.throwing",
                InputSchema: JsonSerializer.SerializeToElement(new { type = "object" }),
                OutputShape: JsonSerializer.SerializeToElement(new { type = "object" }),
                EmittedEvents: Array.Empty<string>(),
                Permissions: new[] { "commands:execute" },
                Undoable: false,
                MutatesScene: false),
            (_, _) => throw new InvalidOperationException("handler exploded"));
    }

    private CommandDispatcher Build(Func<string>? mode = null)
    {
        var modeProvider = mode ?? (() => SimulationModes.Editor);
        return new(
            _catalog,
            _eventBus,
            _dirtyState,
            _undoStack,
            modeGuard: new EditorModeGuard(modeProvider));
    }

    private static Task<CommandResult> Dispatch(CommandDispatcher dispatcher, string id, object input)
        => dispatcher.DispatchAsync(new CommandRequest(id, JsonSerializer.SerializeToElement(input)));

    private static JsonElement BatchInput(params object[] requests)
        => JsonSerializer.SerializeToElement(new { requests });

    [Fact]
    public async Task DescribeListsTheCoreCommands()
    {
        var dispatcher = Build();

        var result = await Dispatch(dispatcher, "command.describe", new { });

        Assert.True(result.Success);
        var ids = result.Output.EnumerateArray()
            .Select(entry => entry.GetProperty("id").GetString())
            .ToHashSet(StringComparer.Ordinal);
        Assert.Subset(ids, new HashSet<string>
        {
            "undo.execute",
            "redo.execute",
            "project.dirty.get",
            "editor.status",
            "command.batch",
        });
    }

    /// <summary>
    /// editor.status is the AI bridge's zero-side-effect ping (ISS-001 fix
    /// support): it must answer without events, dirty marking, or undo pushes.
    /// </summary>
    [Fact]
    public async Task EditorStatusReportsStateWithoutSideEffects()
    {
        var dispatcher = Build();

        var result = await Dispatch(dispatcher, "editor.status", new { });

        Assert.True(result.Success);
        Assert.Empty(result.Events);
        Assert.False(_dirtyState.IsDirty);
        Assert.False(_undoStack.CanUndo);

        var status = result.Output;
        Assert.True(status.GetProperty("editorRunning").GetBoolean());
        Assert.Equal(SimulationModes.Editor, status.GetProperty("simulationMode").GetString());
        Assert.False(status.GetProperty("dirty").GetBoolean());
        Assert.False(status.GetProperty("sceneSwapInProgress").GetBoolean());
        Assert.True(status.GetProperty("projectOpen").ValueKind is JsonValueKind.True or JsonValueKind.False);
        Assert.True(status.GetProperty("registeredCommands").GetInt32() > 0);
    }

    [Fact]
    public async Task UndoAndRedoNoOpCleanlyOnAnEmptyStack()
    {
        var dispatcher = Build();

        var undo = await Dispatch(dispatcher, "undo.execute", new { });
        var redo = await Dispatch(dispatcher, "redo.execute", new { });

        Assert.True(undo.Success);
        Assert.False(undo.Output.GetProperty("performed").GetBoolean());
        Assert.True(redo.Success);
        Assert.False(redo.Output.GetProperty("performed").GetBoolean());
    }

    [Fact]
    public async Task UndoAndRedoApplyStackEntriesOnceEach()
    {
        var dispatcher = Build();
        var action = new FakeUndoAction();
        _undoStack.Push("batch.test.mutating", action);

        var undo = await Dispatch(dispatcher, "undo.execute", new { });

        Assert.True(undo.Success);
        Assert.True(undo.Output.GetProperty("performed").GetBoolean());
        Assert.Equal(1, action.Undos);
        Assert.Equal(0, action.Redos);
        Assert.True(_undoStack.CanRedo);

        var redo = await Dispatch(dispatcher, "redo.execute", new { });

        Assert.True(redo.Success);
        Assert.True(redo.Output.GetProperty("performed").GetBoolean());
        Assert.Equal(1, action.Undos);
        Assert.Equal(1, action.Redos);
    }

    [Fact]
    public async Task UndoAndRedoAreBlockedWhilePlaying()
    {
        var dispatcher = Build(() => SimulationModes.Playing);
        _undoStack.Push("batch.test.mutating", new FakeUndoAction());

        var undo = await Dispatch(dispatcher, "undo.execute", new { });

        Assert.False(undo.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, undo.Error);
        Assert.True(_undoStack.CanUndo);
        var redo = await Dispatch(dispatcher, "redo.execute", new { });

        Assert.False(redo.Success);
        Assert.Equal(CommandErrors.EditorCommandBlocked, redo.Error);
    }

    [Fact]
    public async Task DirtyGetReportsCleanThenDirtyAfterAMutatingCommand()
    {
        var dispatcher = Build();

        var clean = await Dispatch(dispatcher, "project.dirty.get", new { });

        Assert.True(clean.Success);
        Assert.False(clean.Output.GetProperty("dirty").GetBoolean());

        var mutate = await Dispatch(dispatcher, "batch.test.mutating", new { });
        Assert.True(mutate.Success);
        Assert.True(_dirtyState.IsDirty);

        var dirty = await Dispatch(dispatcher, "project.dirty.get", new { });

        Assert.True(dirty.Success);
        Assert.True(dirty.Output.GetProperty("dirty").GetBoolean());
    }

    [Fact]
    public async Task BatchReturnsOrderedResultsAndNeverAbortsOnFailure()
    {
        var dispatcher = Build();

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "command.batch",
            BatchInput(
                new { command = OkCommandId, input = (object)new { value = 7 } },
                new { command = "batch.test.unknown", input = (object)new { } },
                new { command = "batch.test.throwing", input = (object)new { } },
                new { command = OkCommandId, input = (object)new { value = 9 } })));

        Assert.False(result.Success);
        Assert.Equal("BatchPartialFailure", result.Error);
        Assert.Contains("of 4 batch sub-requests failed", result.Message);

        var entries = result.Output.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(4, entries.Length);
        Assert.True(entries[0].GetProperty("ok").GetBoolean());
        Assert.True(entries[0].GetProperty("output").GetProperty("applied").GetBoolean());
        Assert.False(entries[1].GetProperty("ok").GetBoolean());
        Assert.Equal(CommandErrors.CommandNotFound, entries[1].GetProperty("error").GetString());
        Assert.False(entries[2].GetProperty("ok").GetBoolean());
        Assert.Contains("handler exploded", entries[2].GetProperty("message").GetString());
        Assert.True(entries[3].GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task BatchTopLevelIsOkWhenEverySubRequestSucceeds()
    {
        var dispatcher = Build();

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "command.batch",
            BatchInput(
                new { command = OkCommandId, input = (object)new { } },
                new { command = OkCommandId, input = (object)new { } })));

        Assert.True(result.Success);
        Assert.Equal(2, result.Output.GetProperty("results").EnumerateArray().Count());
    }

    [Fact]
    public async Task BatchRejectsNestedBatchesAndBadEntriesPerSubRequest()
    {
        var dispatcher = Build();

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "command.batch",
            BatchInput(
                new { command = "command.batch", input = (object)new { } },
                new { input = (object)new { } },
                new { command = OkCommandId, input = (object)new { } })));

        var entries = result.Output.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(3, entries.Length);
        Assert.False(entries[0].GetProperty("ok").GetBoolean());
        Assert.Equal(CommandErrors.InvalidInput, entries[0].GetProperty("error").GetString());
        Assert.False(entries[1].GetProperty("ok").GetBoolean());
        Assert.True(entries[2].GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task BatchRejectsEmptyAndOversizedRequestsAtTopLevel()
    {
        var dispatcher = Build();

        var empty = await dispatcher.DispatchAsync(new CommandRequest("command.batch", BatchInput()));

        Assert.False(empty.Success);
        Assert.Equal(CommandErrors.InvalidInput, empty.Error);

        var oversized = Enumerable.Range(0, CommandDispatcher.MaxBatchRequests + 1)
            .Select(_ => (object)new { command = OkCommandId })
            .ToArray();
        var tooBig = await dispatcher.DispatchAsync(
            new CommandRequest("command.batch", JsonSerializer.SerializeToElement(new { requests = oversized })));

        Assert.False(tooBig.Success);
        Assert.Equal(CommandErrors.InvalidInput, tooBig.Error);
    }

    [Fact]
    public async Task BatchSubCommandsPushUndoAndMarkDirtyLikeSequentialDispatches()
    {
        var dispatcher = Build();

        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "command.batch",
            BatchInput(
                new { command = "batch.test.mutating", input = (object)new { } },
                new { command = "batch.test.mutating", input = (object)new { } })));

        Assert.True(result.Success);
        Assert.True(_dirtyState.IsDirty);
        Assert.True(_undoStack.CanUndo);
        Assert.False(_undoStack.CanRedo);

        // Same behaviour as two sequential top-level dispatches: one undo entry
        // per mutating sub-request, undone one at a time.
        var undo = await Dispatch(dispatcher, "undo.execute", new { });
        Assert.True(undo.Success);
        Assert.True(undo.Output.GetProperty("performed").GetBoolean());
        var undo2 = await Dispatch(dispatcher, "undo.execute", new { });
        Assert.True(undo2.Output.GetProperty("performed").GetBoolean());
        Assert.False((await Dispatch(dispatcher, "undo.execute", new { })).Output.GetProperty("performed").GetBoolean());
    }

    private sealed class FakeUndoAction : IUndoAction
    {
        public int Undos { get; private set; }

        public int Redos { get; private set; }

        public void Undo() => Undos++;

        public void Redo() => Redos++;
    }
}
