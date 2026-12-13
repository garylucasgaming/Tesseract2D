using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Engine.Core.Utilities;

namespace Engine.Frontend.Host;

/// <summary>
/// Routes a native window close through the same tools.close command used by
/// the UI. The generation prevents a late close from removing a window that was
/// reopened with the same tool id, and command event suppression prevents a
/// duplicate ToolClosed when the command wins the race.
/// </summary>
public sealed class NativeToolClosePublisher
{
    private const string CloseCommandId = "tools.close";

    private readonly CommandDispatcher _dispatcher;

    public NativeToolClosePublisher(CommandDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
    }

    public bool PublishIfClosed(string id, long generation)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        var input = JsonSerializer.SerializeToElement(new { id, generation });
        var result = _dispatcher
            .DispatchAsync(new CommandRequest(CloseCommandId, input))
            .GetAwaiter()
            .GetResult();

        return result.Success
               && result.Events.Any(editorEvent => editorEvent.Type == EditorEventTypes.ToolClosed);
    }

    /// <summary>
    /// Awaitable twin of <see cref="PublishIfClosed"/> for native window-teardown
    /// callbacks: the dispatcher (and its event fan-out to webviews, including
    /// the reentrant <c>tools.Close</c> subscription) must never run synchronously
    /// blocked on the thread destroying a native window — that reentrancy is a
    /// native-crash hazard. Fire-and-forget callers just drop the result.
    /// </summary>
    public async Task<bool> PublishIfClosedAsync(string id, long generation)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        var input = JsonSerializer.SerializeToElement(new { id, generation });
        var result = await _dispatcher
            .DispatchAsync(new CommandRequest(CloseCommandId, input))
            .ConfigureAwait(false);

        var closedEvent = result.Events.Any(editorEvent => editorEvent.Type == EditorEventTypes.ToolClosed);
        if (DiagnosticSwitches.ToolDiag)
        {
            Engine.Core.Utilities.Log.Warning(
                $"[Diag] tools.close dispatch for '{id}' (generation {generation}): success={result.Success} toolClosedEmitted={closedEvent} error={result.Error} message={result.Message}",
                "frontend",
                "diag");
        }

        return result.Success && closedEvent;
    }
}
