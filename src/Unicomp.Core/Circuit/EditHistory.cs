namespace Unicomp.Core.Circuit;

/// <summary>Pila de ediciones inversibles: cada una sabe aplicarse y deshacerse.</summary>
public sealed class EditHistory
{
    private readonly Stack<(Action Apply, Action Revert)> _done = new();
    private readonly Stack<(Action Apply, Action Revert)> _undone = new();

    public bool CanUndo => _done.Count > 0;
    public bool CanRedo => _undone.Count > 0;

    public void Execute(Action apply, Action revert)
    {
        ArgumentNullException.ThrowIfNull(apply);
        ArgumentNullException.ThrowIfNull(revert);
        apply();
        _done.Push((apply, revert));
        _undone.Clear();
    }

    public void Undo()
    {
        var e = _done.Pop();
        e.Revert();
        _undone.Push(e);
    }

    public void Redo()
    {
        var e = _undone.Pop();
        e.Apply();
        _done.Push(e);
    }
}
