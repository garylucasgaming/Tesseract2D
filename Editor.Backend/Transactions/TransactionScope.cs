using Editor.Backend.Commands;

namespace Editor.Backend.Transactions;

public sealed class TransactionScope : IDisposable
{
    private readonly CommandContext _context;
    private bool _isCommitted;

    private TransactionScope(CommandContext context)
    {
        _context = context;
    }

    public static TransactionScope Begin(CancellationToken cancellationToken = default)
        => new(new CommandContext(cancellationToken));

    public CommandContext Context => _context;

    public void AddUndo(IUndoAction action)
    {
        _context.AddUndo(action);
    }

    public void Commit()
    {
        _isCommitted = true;
    }

    public void Abort()
    {
        var undoActions = new List<IUndoAction>();
        while (_context.HasUndoActions)
        {
            undoActions.Add(_context.TakeUndoAction()!);
        }

        for (var index = 0; index < undoActions.Count; index++)
        {
            undoActions[index].Undo();
        }
    }

    public bool IsCommitted => _isCommitted;

    public void Dispose()
    {
        if (!IsCommitted)
        {
            Abort();
        }
    }
}
