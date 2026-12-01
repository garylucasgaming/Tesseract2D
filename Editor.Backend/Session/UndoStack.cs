using Editor.Backend.Commands;

namespace Editor.Backend.Session;

public sealed class UndoStack
{
    private readonly Stack<UndoEntry> _undo = new();
    private readonly Stack<UndoEntry> _redo = new();

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public void Push(string commandId, IUndoAction action)
    {
        _redo.Clear();
        _undo.Push(new UndoEntry(commandId, action));
    }

    public IUndoAction? Undo()
    {
        if (_undo.Count == 0)
        {
            return null;
        }

        var entry = _undo.Pop();
        _redo.Push(entry);
        entry.Action.Undo();
        return entry.Action;
    }

    public IUndoAction? Redo()
    {
        if (_redo.Count == 0)
        {
            return null;
        }

        var entry = _redo.Pop();
        _undo.Push(entry);
        entry.Action.Redo();
        return entry.Action;
    }

    private sealed record UndoEntry(string CommandId, IUndoAction Action);
}
