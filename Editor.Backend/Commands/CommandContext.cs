using System.Threading;

namespace Editor.Backend.Commands;

public sealed class CommandContext
{
    public CommandContext(CancellationToken cancellationToken)
    {
        CancellationToken = cancellationToken;
    }

    public CancellationToken CancellationToken { get; }

    /// <summary>
    /// Set by handlers whose operation was a no-op so the dispatcher does not
    /// publish events that claim a state change occurred.
    /// </summary>
    public bool SuppressEmittedEvents { get; set; }

    private readonly Stack<IUndoAction> _undoActions = new();

    public void AddUndo(IUndoAction action)
    {
        _undoActions.Push(action);
    }

    internal bool HasUndoActions => _undoActions.Count > 0;

    internal IUndoAction? TakeUndoAction()
    {
        return _undoActions.Count > 0 ? _undoActions.Pop() : null;
    }
}
