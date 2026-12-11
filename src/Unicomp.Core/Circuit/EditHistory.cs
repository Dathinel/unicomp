// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Circuit;

/// <summary>Pila de ediciones inversibles con etiqueta («colocar R1»): cada una sabe aplicarse y deshacerse; Group funde varias en un solo paso.</summary>
public sealed class EditHistory
{
    private sealed record Entry(string Label, Action Apply, Action Revert, long Cost);

    private readonly List<Entry> _done = [];
    private readonly Stack<Entry> _undone = new();
    private List<Entry>? _group;

    /// <summary>Tope de lo que pesan los pasos que se pueden deshacer, en la unidad que dé quien edita (caracteres de instantánea): al pasarlo se olvidan los más viejos, nunca el último.</summary>
    public long Budget { get; init; } = long.MaxValue;
    /// <summary>Lo que pesan ahora los pasos que se pueden deshacer.</summary>
    public long Cost { get; private set; }
    /// <summary>Los pasos viejos que se olvidaron por <see cref="Budget"/>: con alguno, deshacerlo todo ya no llega al principio.</summary>
    public int Forgotten { get; private set; }

    public bool CanUndo => _done.Count > 0;
    public bool CanRedo => _undone.Count > 0;
    /// <summary>Qué deshace el siguiente Deshacer («colocar R1»), o null sin historia.</summary>
    public string? UndoLabel => _done.Count > 0 ? _done[^1].Label : null;
    /// <summary>El paso que desharía el siguiente Deshacer, por identidad: quien lo empujó puede reconocerlo después.</summary>
    internal object? Top => _done.Count > 0 ? _done[^1] : null;
    public string? RedoLabel => _undone.TryPeek(out var e) ? e.Label : null;

    public void Execute(string label, Action apply, Action revert, long cost = 0)
    {
        ArgumentNullException.ThrowIfNull(apply);
        ArgumentNullException.ThrowIfNull(revert);
        apply();
        var entry = new Entry(label, apply, revert, cost);
        if (_group is { } group) { group.Add(entry); return; }
        Push(entry);
        _undone.Clear();
    }

    private void Push(Entry entry)
    {
        _done.Add(entry);
        Cost += entry.Cost;
        for (; Cost > Budget && _done.Count > 1; _done.RemoveAt(0), Forgotten++) Cost -= _done[0].Cost;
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
        Push(new Entry(label, () => { foreach (var e in group) e.Apply(); }, () => RevertAll(group), group.Sum(e => e.Cost)));
        _undone.Clear();
    }

    private static void RevertAll(List<Entry> group)
    {
        for (var i = group.Count - 1; i >= 0; i--) group[i].Revert();
    }

    public void Undo()
    {
        var e = _done[^1];
        _done.RemoveAt(_done.Count - 1);
        Cost -= e.Cost;
        e.Revert();
        _undone.Push(e);
    }

    public void Redo()
    {
        var e = _undone.Pop();
        e.Apply();
        Push(e);
    }
}
