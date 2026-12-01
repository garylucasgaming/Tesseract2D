namespace Editor.Backend.Commands;

public interface IUndoAction
{
    void Undo();
    void Redo();
}
