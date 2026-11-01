namespace Unicomp.Core.Circuit;

/// <summary>Pila de ediciones inversibles con etiqueta («colocar R1»): cada una sabe aplicarse y deshacerse; Group funde varias en un solo paso.</summary>
public sealed class EditHistory
{
    private sealed record Entry(string Label, Action Apply, Action Revert);

    private readonly Stack<Entry> _done = new();
    private readonly Stack<Entry> _undone = new();
    private List<Entry>? _group;

    public bool CanUndo => _done.Count > 0;
    public bool CanRedo => _undone.Count > 0;
    /// <summary>Qué deshace el siguiente Deshacer («colocar R1»), o null sin historia.</summary>
    public string? UndoLabel => _done.TryPeek(out var e) ? e.Label : null;
    public string? RedoLabel => _undone.TryPeek(out var e) ? e.Label : null;

    public void Execute(string label, Action apply, Action revert)
    {
        ArgumentNullException.ThrowIfNull(apply);
        ArgumentNullException.ThrowIfNull(revert);
        apply();
        var entry = new Entry(label, apply, revert);
        if (_group is { } group) { group.Add(entry); return; }
        _done.Push(entry);
        _undone.Clear();
    }

    /// <summary>Las ediciones hechas dentro quedan como un solo paso con esta etiqueta; si una falla, se revierten las anteriores. Anidado, se funde con el grupo de fuera.</summary>
    public void Group(string label, Action edits)
    {
        ArgumentNullException.ThrowIfNull(edits);
        if (_group is not null) { edits(); return; }
        var group = _group = [];
        try { edits(); }
        catch { RevertAll(group); throw; }
        finally { _group = null; }
        if (group.Count == 0) return;
        _done.Push(new Entry(label, () => { foreach (var e in group) e.Apply(); }, () => RevertAll(group)));
        _undone.Clear();
    }

    private static void RevertAll(List<Entry> group)
    {
        for (var i = group.Count - 1; i >= 0; i--) group[i].Revert();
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
