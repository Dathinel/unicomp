// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;

namespace Unicomp.Core.Code;

/// <summary>Una selección: el ancla (donde empezó) y el cursor; vacía si coinciden. <see cref="Goal"/> es la columna visual que busca al subir y bajar.</summary>
public readonly record struct Selection(int Anchor, int Active, int Goal = -1)
{
    public int Start => Math.Min(Anchor, Active);

    public int End => Math.Max(Anchor, Active);

    public int Length => End - Start;

    public bool IsEmpty => Anchor == Active;

    public static Selection Caret(int offset) => new(offset, offset);
}

/// <summary>Hacia dónde se mueve el cursor.</summary>
public enum CaretMove
{
    Left,
    Right,
    WordLeft,
    WordRight,
    Up,
    Down,
    PageUp,
    PageDown,
    LineStart,
    LineEnd,
    DocumentStart,
    DocumentEnd,
}

/// <summary>
/// La edición de un <see cref="CodeDocument"/> con varios cursores (diseno-micros-fisica.md §3.2): escribir, borrar, sangrar,
/// comentar, mover y duplicar líneas, pares de paréntesis y comillas, sangría automática tras «{», selección en columna y
/// Ctrl+D. Cada orden es un paso de deshacer (escribir y borrar seguidos se juntan por palabras) que guarda las selecciones de
/// antes y de después. No pinta nada: el control (<c>Views/Code/CodeEditor</c>) solo traduce teclas y ratón a estas órdenes.
/// </summary>
public sealed class CodeEditing
{
    private List<Selection> _selections = [Selection.Caret(0)];
    private int _primary;

    public CodeEditing(CodeDocument document, int tabSize = 2, bool insertSpaces = true)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfLessThan(tabSize, 1);
        Document = document;
        TabSize = tabSize;
        InsertSpaces = insertSpaces;
    }

    public CodeDocument Document { get; }

    /// <summary>Ancho del tabulador y de un nivel de sangría (el Arduino IDE usa 2 espacios).</summary>
    public int TabSize { get; set; }

    public bool InsertSpaces { get; set; }

    /// <summary>Cerrar solo «(», «[», «{» y las comillas, y saltar por encima del cierre al escribirlo.</summary>
    public bool AutoClosePairs { get; set; } = true;

    /// <summary>
    /// Cómo se sube o baja una línea: el control lo cambia para saltarse las plegadas. Recibe la línea y el paso (±1) y devuelve la
    /// línea de destino (la misma si no hay a dónde ir).
    /// </summary>
    public Func<int, int, int>? LineStep { get; set; }

    public IReadOnlyList<Selection> Selections => _selections;

    /// <summary>La selección principal: la última añadida (la que sigue la vista y lee Narrador).</summary>
    public Selection Primary => _selections[Math.Min(_primary, _selections.Count - 1)];

    public event Action? SelectionsChanged;

    private string IndentUnit => InsertSpaces ? new string(' ', TabSize) : "\t";

    // ---- Selecciones ----

    public void SetSelection(int anchor, int active) => SetSelections([new Selection(Clamp(anchor), Clamp(active))]);

    /// <summary>La selección que deja el IME mientras compone: no corta el paso de deshacer de la composición.</summary>
    public void SetCompositionSelection(int anchor, int active) => SetSelections([new Selection(Clamp(anchor), Clamp(active))], keepUndoGroup: true);

    public void SetCaret(int offset) => SetSelection(offset, offset);

    public void SetSelections(IEnumerable<Selection> selections, int? primary = null, bool keepUndoGroup = false)
    {
        ArgumentNullException.ThrowIfNull(selections);
        var list = selections.Select(s => s with { Anchor = Clamp(s.Anchor), Active = Clamp(s.Active) }).ToList();
        if (list.Count == 0) list.Add(Selection.Caret(0));
        var main = list[Math.Clamp(primary ?? list.Count - 1, 0, list.Count - 1)];
        _selections = Normalize(list);
        _primary = Math.Max(0, _selections.FindIndex(s => s.Start <= main.Active && main.Active <= s.End));
        if (!keepUndoGroup) Document.BreakGroup();
        SelectionsChanged?.Invoke();
    }

    /// <summary>Añade un cursor (Alt+clic); si cae dentro de una selección que ya hay, la quita (como VS Code).</summary>
    public void AddCaret(int offset)
    {
        offset = Clamp(offset);
        int hit = _selections.FindIndex(s => s.IsEmpty ? s.Active == offset : s.Start <= offset && offset <= s.End);
        if (hit >= 0 && _selections.Count > 1)
        {
            var rest = _selections.Where((_, i) => i != hit).ToList();
            SetSelections(rest);
            return;
        }

        if (hit >= 0) return;
        SetSelections([.. _selections, Selection.Caret(offset)]);
    }

    /// <summary>Selección en columna (Alt+Mayús+arrastre): un tramo por línea entre dos columnas visuales.</summary>
    public void ColumnSelect(TextPosition anchor, TextPosition active)
    {
        int ca = VisualColumn(anchor.Line, anchor.Column), cb = VisualColumn(active.Line, active.Column);
        int step = active.Line >= anchor.Line ? 1 : -1;
        var list = new List<Selection>();
        for (int line = anchor.Line; ; line += step)
        {
            int start = Document.LineStart(line);
            list.Add(new Selection(start + ColumnOfVisual(line, ca), start + ColumnOfVisual(line, cb), cb));
            if (line == active.Line) break;
        }

        SetSelections(list);
    }

    /// <summary>Un cursor más en la línea de arriba o de abajo de cada uno, a la misma columna visual (Ctrl+Alt+↑/↓).</summary>
    public void AddCaretVertical(int delta)
    {
        var added = new List<Selection>(_selections);
        var edge = delta < 0 ? _selections.MinBy(s => s.Active) : _selections.MaxBy(s => s.Active);
        var p = Document.PositionOf(edge.Active);
        int target = Step(p.Line, delta);
        if (target == p.Line) return;
        int goal = edge.Goal >= 0 ? edge.Goal : VisualColumn(p.Line, p.Column);
        int offset = Document.LineStart(target) + ColumnOfVisual(target, goal);
        added.Add(new Selection(offset, offset, goal));
        SetSelections(added);
    }

    /// <summary>
    /// Ctrl+D: con la selección vacía elige la palabra del cursor; si ya hay, añade la siguiente aparición de lo seleccionado
    /// (dando la vuelta). Devuelve false si no hay más.
    /// </summary>
    public bool AddNextOccurrence()
    {
        var main = Primary;
        if (main.IsEmpty)
        {
            var (ws, we) = WordAt(main.Active);
            if (ws == we) return false;
            var list = _selections.ToList();
            list[_selections.IndexOf(main)] = new Selection(ws, we);
            SetSelections(list, _selections.IndexOf(main));
            return true;
        }

        string needle = Document.GetText(main.Start, main.Length);
        string text = Document.Text;
        int from = _selections.Max(s => s.End);
        for (int pass = 0; pass < 2; pass++)
        {
            int at = text.IndexOf(needle, pass == 0 ? from : 0, StringComparison.Ordinal);
            while (at >= 0 && _selections.Any(s => s.Start == at && s.End == at + needle.Length))
                at = at + 1 < text.Length ? text.IndexOf(needle, at + 1, StringComparison.Ordinal) : -1;
            if (at >= 0)
            {
                SetSelections([.. _selections, new Selection(at, at + needle.Length)]);
                return true;
            }
        }

        return false;
    }

    public void SelectAll() => SetSelection(0, Document.Length);

    /// <summary>Doble clic: la palabra (o el tramo de espacios o de signos) bajo el desplazamiento.</summary>
    public void SelectWord(int offset)
    {
        var (s, e) = WordAt(Clamp(offset));
        SetSelection(s, e);
    }

    /// <summary>Triple clic o Ctrl+L: la línea entera con su salto.</summary>
    public void SelectLine(int line)
    {
        line = Math.Clamp(line, 0, Document.LineCount - 1);
        int end = line + 1 < Document.LineCount ? Document.LineStart(line + 1) : Document.Length;
        SetSelection(Document.LineStart(line), end);
    }

    public void Move(CaretMove move, bool extend, int pageLines = 30)
    {
        var list = _selections.Select(s =>
        {
            if (!extend && !s.IsEmpty && move is CaretMove.Left or CaretMove.Right)
            {
                int to = move == CaretMove.Left ? s.Start : s.End;
                return Selection.Caret(to);
            }

            var (offset, goal) = Target(s, move, pageLines);
            return extend ? new Selection(s.Anchor, offset, goal) : new Selection(offset, offset, goal);
        }).ToList();
        SetSelections(list, _primary);
    }

    /// <summary>Esc con varios cursores: se queda solo el principal.</summary>
    public bool CollapseToPrimary()
    {
        if (_selections.Count == 1) return false;
        var main = Primary;
        SetSelections([main]);
        return true;
    }

    private (int Offset, int Goal) Target(Selection s, CaretMove move, int pageLines)
    {
        int offset = s.Active;
        var p = Document.PositionOf(offset);
        switch (move)
        {
            case CaretMove.Left: return (Math.Max(0, offset - Surrogate(offset, -1)), -1);
            case CaretMove.Right: return (Math.Min(Document.Length, offset + Surrogate(offset, 1)), -1);
            case CaretMove.WordLeft: return (WordBoundary(offset, -1), -1);
            case CaretMove.WordRight: return (WordBoundary(offset, 1), -1);
            case CaretMove.DocumentStart: return (0, -1);
            case CaretMove.DocumentEnd: return (Document.Length, -1);
            case CaretMove.LineEnd: return (Document.LineEnd(p.Line), -1);
            case CaretMove.LineStart:
            {
                // Inicio «listo»: primero al primer carácter que no es espacio; si ya está ahí, a la columna 0.
                int indent = LeadingWhitespace(Document.GetLine(p.Line));
                int start = Document.LineStart(p.Line);
                return (p.Column == indent ? start : start + indent, -1);
            }

            default:
            {
                int delta = move switch { CaretMove.Up => -1, CaretMove.Down => 1, CaretMove.PageUp => -pageLines, _ => pageLines };
                int goal = s.Goal >= 0 ? s.Goal : VisualColumn(p.Line, p.Column);
                int line = p.Line;
                int steps = Math.Abs(delta);
                for (int i = 0; i < steps; i++)
                {
                    int next = Step(line, Math.Sign(delta));
                    if (next == line) break;
                    line = next;
                }

                if (line == p.Line)
                    return (delta < 0 ? 0 : Document.Length, -1);
                return (Document.LineStart(line) + ColumnOfVisual(line, goal), goal);
            }
        }
    }

    // Moverse por un par sustituto (emoji en un comentario) de una vez.
    private int Surrogate(int offset, int direction)
    {
        if (direction < 0 && offset >= 2 && char.IsLowSurrogate(Document[offset - 1]) && char.IsHighSurrogate(Document[offset - 2])) return 2;
        if (direction > 0 && offset + 1 < Document.Length && char.IsHighSurrogate(Document[offset]) && char.IsLowSurrogate(Document[offset + 1])) return 2;
        return 1;
    }

    private int Step(int line, int delta)
    {
        if (LineStep is { } step) return step(line, delta);
        return Math.Clamp(line + delta, 0, Document.LineCount - 1);
    }

    // ---- Escribir y borrar ----

    /// <summary>Lo que escribe el teclado (o el IME): en cada cursor, con pares, saltos sobre el cierre y la sangría de «}».</summary>
    public void Type(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0) return;
        if (text == "\n" || text == "\r")
        {
            NewLine();
            return;
        }

        var edits = new List<Edit>(_selections.Count);
        foreach (var s in _selections) edits.Add(TypeAt(s, text));
        bool merge = _selections.Count == 1 && _selections[0].IsEmpty && edits[0].Length == 0 && Document.ContinuesTyping(_selections[0].Active, text);
        Apply(edits, CodeDocument.EditKind.Typing, merge);
    }

    private Edit TypeAt(Selection s, string text)
    {
        char c = text.Length == 1 ? text[0] : '\0';
        if (AutoClosePairs && c != '\0')
        {
            char? close = c switch { '(' => ')', '[' => ']', '{' => '}', '"' => '"', '\'' => '\'', _ => null };
            if (!s.IsEmpty && close is { } wrap)
            {
                // Con selección, el par la rodea y la deja seleccionada.
                string inner = Document.GetText(s.Start, s.Length);
                return new Edit(s.Start, s.Length, c + inner + wrap, 1, 1 + inner.Length);
            }

            if (s.IsEmpty)
            {
                char next = s.Active < Document.Length ? Document[s.Active] : '\0';
                char prev = s.Active > 0 ? Document[s.Active - 1] : '\0';
                if (c is ')' or ']' or '}' or '"' or '\'' && next == c && !(c is '"' or '\'' && prev == '\\'))
                    return new Edit(s.Active, 0, "", 1, 1); // saltar por encima del cierre
                bool quote = c is '"' or '\'';
                if (close is { } pair && (next == '\0' || char.IsWhiteSpace(next) || next is ')' or ']' or '}' or ';' or ',')
                    && !(quote && (IsWord(prev) || prev == c)) && !InsideStringOrComment(s.Active))
                    return new Edit(s.Active, 0, c.ToString() + pair, 1, 1);
            }
        }

        if (c == '}' && s.IsEmpty)
        {
            // «}» en una línea solo de espacios: la línea pierde un nivel de sangría.
            var p = Document.PositionOf(s.Active);
            string line = Document.GetLine(p.Line);
            if (p.Column == line.Length && line.Length > 0 && string.IsNullOrWhiteSpace(line))
            {
                string indent = Outdented(line);
                return new Edit(Document.LineStart(p.Line), line.Length, indent + "}", indent.Length + 1, indent.Length + 1);
            }
        }

        return new Edit(s.Start, s.Length, text, text.Length, text.Length);
    }

    private bool InsideStringOrComment(int offset)
    {
        var p = Document.PositionOf(offset);
        string line = Document.GetLine(p.Line);
        bool str = false, chr = false;
        for (int i = 0; i < p.Column && i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '\\') { i++; continue; }
            if (!chr && ch == '"') str = !str;
            else if (!str && ch == '\'') chr = !chr;
            else if (!str && !chr && ch == '/' && i + 1 < line.Length && line[i + 1] == '/') return true;
        }

        return str || chr;
    }

    /// <summary>Intro: salto con la sangría de la línea, un nivel más tras «{» y el «}» bajado a su línea si estaba pegado.</summary>
    public void NewLine()
    {
        var edits = new List<Edit>(_selections.Count);
        foreach (var s in _selections)
        {
            var p = Document.PositionOf(s.Start);
            string line = Document.GetLine(p.Line);
            string indent = line[..LeadingWhitespace(line)];
            if (p.Column < indent.Length) indent = indent[..p.Column];
            string before = line[..p.Column].TrimEnd();
            int endOffset = s.End;
            string after = Document.GetLine(Document.LineOf(endOffset))[(endOffset - Document.LineStart(Document.LineOf(endOffset)))..];
            // Los espacios que quedaban detrás del cursor no pasan a la línea nueva.
            int trailing = after.Length - after.TrimStart(' ', '\t').Length;
            bool open = before.EndsWith('{') || before.EndsWith('(') || before.EndsWith('[');
            bool closeNext = after.TrimStart().Length > 0 && after.TrimStart()[0] is '}' or ')' or ']';
            string text;
            int caret;
            if (open && closeNext)
            {
                string inner = "\n" + indent + IndentUnit;
                text = inner + "\n" + indent;
                caret = inner.Length;
            }
            else
            {
                text = "\n" + indent + (open ? IndentUnit : "");
                caret = text.Length;
            }

            edits.Add(new Edit(s.Start, s.Length + trailing, text, caret, caret));
        }

        Apply(edits, CodeDocument.EditKind.Other, false);
    }

    /// <summary>Retroceso: la selección, el carácter de antes, el par vacío «()» entero o, en la sangría, hasta la parada anterior.</summary>
    public void Backspace()
    {
        var edits = new List<Edit>(_selections.Count);
        foreach (var s in _selections)
        {
            if (!s.IsEmpty)
            {
                edits.Add(new Edit(s.Start, s.Length, "", 0, 0));
                continue;
            }

            if (s.Active == 0)
            {
                edits.Add(new Edit(0, 0, "", 0, 0));
                continue;
            }

            var p = Document.PositionOf(s.Active);
            string line = Document.GetLine(p.Line);
            if (p.Column > 0 && p.Column <= LeadingWhitespace(line) && line[..p.Column].All(ch => ch == ' '))
            {
                int visual = p.Column;
                int stop = (visual - 1) / TabSize * TabSize;
                edits.Add(new Edit(s.Active - (visual - stop), visual - stop, "", 0, 0));
                continue;
            }

            char prev = Document[s.Active - 1];
            char next = s.Active < Document.Length ? Document[s.Active] : '\0';
            bool pair = AutoClosePairs && (prev, next) is ('(', ')') or ('[', ']') or ('{', '}') or ('"', '"') or ('\'', '\'');
            int width = Surrogate(s.Active, -1);
            edits.Add(pair ? new Edit(s.Active - 1, 2, "", 0, 0) : new Edit(s.Active - width, width, "", 0, 0));
        }

        bool merge = _selections.Count == 1 && _selections[0].IsEmpty && edits[0].Length > 0 && Document.ContinuesDeleting(edits[0].Offset, edits[0].Length);
        Apply(edits, CodeDocument.EditKind.Deleting, merge);
    }

    /// <summary>Supr: la selección o el carácter de después.</summary>
    public void DeleteForward()
    {
        var edits = _selections.Select(s => s.IsEmpty
            ? new Edit(s.Active, Math.Min(Surrogate(s.Active, 1), Document.Length - s.Active), "", 0, 0)
            : new Edit(s.Start, s.Length, "", 0, 0)).ToList();
        bool merge = _selections.Count == 1 && _selections[0].IsEmpty && Document.ContinuesDeleting(edits[0].Offset, edits[0].Length);
        Apply(edits, CodeDocument.EditKind.Deleting, merge);
    }

    /// <summary>Ctrl+Retroceso y Ctrl+Supr: hasta el borde de palabra.</summary>
    public void DeleteWord(int direction)
    {
        var edits = _selections.Select(s =>
        {
            if (!s.IsEmpty) return new Edit(s.Start, s.Length, "", 0, 0);
            int to = WordBoundary(s.Active, direction);
            int a = Math.Min(to, s.Active), b = Math.Max(to, s.Active);
            return new Edit(a, b - a, "", 0, 0);
        }).ToList();
        Apply(edits, CodeDocument.EditKind.Other, false);
    }

    /// <summary>Tab: con la selección en una línea (o vacía) mete espacios hasta la siguiente parada; si abarca varias, las sangra.</summary>
    public void Indent()
    {
        if (_selections.All(s => Document.LineOf(s.Start) == Document.LineOf(s.End)))
        {
            var edits = _selections.Select(s =>
            {
                int column = VisualColumn(Document.LineOf(s.Start), s.Start - Document.LineStart(Document.LineOf(s.Start)));
                string pad = InsertSpaces ? new string(' ', TabSize - column % TabSize) : "\t";
                return new Edit(s.Start, s.Length, pad, pad.Length, pad.Length);
            }).ToList();
            Apply(edits, CodeDocument.EditKind.Other, false);
            return;
        }

        ShiftLines(+1);
    }

    /// <summary>Mayús+Tab: quita un nivel de sangría a las líneas de cada selección.</summary>
    public void Outdent() => ShiftLines(-1);

    private void ShiftLines(int direction)
    {
        var lines = SelectedLines();
        var edits = new List<Edit>();
        foreach (int line in lines)
        {
            string text = Document.GetLine(line);
            int start = Document.LineStart(line);
            if (direction > 0)
            {
                if (text.Length > 0) edits.Add(new Edit(start, 0, IndentUnit, -1, -1));
            }
            else
            {
                int remove = text.StartsWith('\t') ? 1 : Math.Min(TabSize, LeadingWhitespace(text) - text[..LeadingWhitespace(text)].Count(c => c == '\t'));
                if (remove > 0) edits.Add(new Edit(start, remove, "", -1, -1));
            }
        }

        ApplyLineEdits(edits);
    }

    /// <summary>Ctrl+/: comenta o descomenta con «// » las líneas de las selecciones, a la sangría más corta.</summary>
    public void ToggleLineComment()
    {
        var lines = SelectedLines().Where(l => !string.IsNullOrWhiteSpace(Document.GetLine(l))).ToList();
        if (lines.Count == 0) return;
        bool commented = lines.All(l => Document.GetLine(l).TrimStart().StartsWith("//", StringComparison.Ordinal));
        int column = lines.Min(l => LeadingWhitespace(Document.GetLine(l)));
        var edits = new List<Edit>();
        foreach (int line in lines)
        {
            string text = Document.GetLine(line);
            int start = Document.LineStart(line);
            if (commented)
            {
                int at = LeadingWhitespace(text);
                int length = text.Length > at + 2 && text[at + 2] == ' ' ? 3 : 2;
                edits.Add(new Edit(start + at, length, "", -1, -1));
            }
            else
            {
                edits.Add(new Edit(start + column, 0, "// ", -1, -1));
            }
        }

        ApplyLineEdits(edits);
    }

    /// <summary>Mayús+Alt+↓ (o ↑): duplica las líneas de cada selección; la selección pasa a la copia de abajo (o se queda en la de arriba).</summary>
    public void DuplicateLines(bool down = true)
    {
        var blocks = LineBlocks();
        var texts = blocks.Select(bl => Document.GetText(Document.LineStart(bl.First), Document.LineEnd(bl.Last) - Document.LineStart(bl.First))).ToList();
        var ends = blocks.Select(bl => Document.LineEnd(bl.Last)).ToList();
        var result = _selections.Select(s =>
        {
            int shift = 0;
            for (int b = 0; b < blocks.Count; b++)
            {
                if (ends[b] < s.Start) shift += texts[b].Length + 1;
                else if (down && s.Start <= ends[b] && Document.LineOf(s.Start) >= blocks[b].First) shift += texts[b].Length + 1;
            }

            return new Selection(s.Anchor + shift, s.Active + shift);
        }).ToList();
        Document.BeginGroup(Snapshot());
        try
        {
            for (int b = blocks.Count - 1; b >= 0; b--) Document.Insert(ends[b], "\n" + texts[b]);
            Restore(result);
        }
        finally
        {
            Document.EndGroup(Snapshot());
        }
    }

    /// <summary>Alt+↑ y Alt+↓: mueve las líneas de cada selección una arriba o abajo, con la selección.</summary>
    public void MoveLines(int direction)
    {
        var blocks = LineBlocks();
        if (direction < 0 ? blocks[0].First == 0 : blocks[^1].Last == Document.LineCount - 1) return;
        var owner = _selections.Select(s => blocks.FindIndex(bl => Document.LineOf(s.Start) >= bl.First && Document.LineOf(s.Start) <= bl.Last)).ToArray();
        var shifts = new int[blocks.Count];
        Document.BeginGroup(Snapshot());
        try
        {
            // Cambiar un bloque por su línea vecina no mueve nada fuera de los dos: el orden da igual.
            for (int b = 0; b < blocks.Count; b++)
            {
                var (first, last) = blocks[b];
                int other = direction < 0 ? first - 1 : last + 1;
                int start = Document.LineStart(Math.Min(first, other)), end = Document.LineEnd(Math.Max(last, other));
                string moving = Document.GetText(Document.LineStart(first), Document.LineEnd(last) - Document.LineStart(first));
                string swapped = Document.GetLine(other);
                Document.Replace(start, end - start, direction < 0 ? moving + "\n" + swapped : swapped + "\n" + moving);
                shifts[b] = direction < 0 ? -(swapped.Length + 1) : swapped.Length + 1;
            }

            Restore(_selections.Select((s, i) => owner[i] < 0 ? s : new Selection(s.Anchor + shifts[owner[i]], s.Active + shifts[owner[i]])).ToList());
        }
        finally
        {
            Document.EndGroup(Snapshot());
        }
    }
    /// <summary>Ctrl+Mayús+K: borra las líneas enteras de cada selección.</summary>
    public void DeleteLines()
    {
        var blocks = LineBlocks();
        var edits = new List<Edit>();
        foreach (var (first, last) in blocks)
        {
            int start = Document.LineStart(first);
            int end = last + 1 < Document.LineCount ? Document.LineStart(last + 1) : Document.Length;
            if (last + 1 >= Document.LineCount && first > 0) start--; // la última línea se lleva el salto de la anterior
            edits.Add(new Edit(start, end - start, "", 0, 0));
        }

        Apply(edits, CodeDocument.EditKind.Other, false);
    }

    // ---- Portapapeles ----

    /// <summary>
    /// Lo que copia Ctrl+C: el texto de las selecciones (una por línea si hay varias) o, sin selección, las líneas enteras con su
    /// salto (<paramref name="wholeLines"/> en true, para que pegar las ponga encima de la línea, como VS Code).
    /// </summary>
    public string Copy(out bool wholeLines)
    {
        wholeLines = _selections.All(s => s.IsEmpty);
        if (wholeLines)
        {
            var sb = new StringBuilder();
            foreach (int line in _selections.Select(s => Document.LineOf(s.Active)).Distinct()) sb.Append(Document.GetLine(line)).Append('\n');
            return sb.ToString();
        }

        return string.Join("\n", _selections.Where(s => !s.IsEmpty).Select(s => Document.GetText(s.Start, s.Length)));
    }

    public string Cut()
    {
        string text = Copy(out bool wholeLines);
        if (wholeLines) DeleteLines(); else Apply(_selections.Select(s => new Edit(s.Start, s.Length, "", 0, 0)).ToList(), CodeDocument.EditKind.Other, false);
        return text;
    }

    /// <summary>Pega: con tantos cursores como líneas trae, una en cada uno; con líneas enteras y sin selección, encima de la línea.</summary>
    public void Paste(string text, bool wholeLines = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (text.Length == 0) return;
        var parts = text.TrimEnd('\n').Split('\n');
        bool distribute = _selections.Count > 1 && parts.Length == _selections.Count;
        var edits = new List<Edit>(_selections.Count);
        for (int i = 0; i < _selections.Count; i++)
        {
            var s = _selections[i];
            string piece = distribute ? parts[i] : text;
            if (wholeLines && s.IsEmpty && !distribute)
            {
                int lineStart = Document.LineStart(Document.LineOf(s.Active));
                edits.Add(new Edit(lineStart, 0, piece, s.Active - lineStart + piece.Length, s.Active - lineStart + piece.Length));
            }
            else
            {
                edits.Add(new Edit(s.Start, s.Length, piece, piece.Length, piece.Length));
            }
        }

        Apply(edits, CodeDocument.EditKind.Other, false);
    }

    // ---- Deshacer ----

    public bool Undo()
    {
        if (!Document.Undo(out var before)) return false;
        Restore(before as Selection[] ?? [Selection.Caret(Math.Min(Primary.Active, Document.Length))]);
        return true;
    }

    public bool Redo()
    {
        if (!Document.Redo(out var after)) return false;
        Restore(after as Selection[] ?? [Selection.Caret(Math.Min(Primary.Active, Document.Length))]);
        return true;
    }

    /// <summary>
    /// Cambia un tramo desde fuera (formatear, el reemplazo de la barra, una corrección del LSP) como un paso de deshacer, con las
    /// selecciones movidas para seguir en su sitio.
    /// </summary>
    public void ReplaceRange(int offset, int length, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var before = Snapshot();
        Document.BeginGroup(before);
        try
        {
            Document.Replace(offset, length, text);
            int delta = text.Length - length;
            Restore(_selections.Select(s => new Selection(Shift(s.Anchor, offset, length, delta), Shift(s.Active, offset, length, delta))).ToList());
        }
        finally
        {
            Document.EndGroup(Snapshot());
        }
    }

    private static int Shift(int position, int offset, int length, int delta) =>
        position <= offset ? position : position >= offset + length ? position + delta : offset + length + delta;

    // ---- Lo de dentro ----

    /// <summary>Un cambio por cursor: dónde, cuánto quita, qué pone, y dónde quedan el ancla y el cursor dentro de lo puesto (-1: no se mueven).</summary>
    private readonly record struct Edit(int Offset, int Length, string Text, int AnchorInText, int ActiveInText);

    private Selection[] Snapshot() => [.. _selections];

    private void Restore(IEnumerable<Selection> selections)
    {
        var list = selections.Select(s => s with { Anchor = Clamp(s.Anchor), Active = Clamp(s.Active), Goal = -1 }).ToList();
        if (list.Count == 0) list.Add(Selection.Caret(0));
        _selections = Normalize(list);
        _primary = Math.Min(_primary, _selections.Count - 1);
        SelectionsChanged?.Invoke();
    }

    private void Apply(List<Edit> edits, CodeDocument.EditKind kind, bool merge)
    {
        if (edits.All(e => e.Length == 0 && e.Text.Length == 0 && e.AnchorInText == 0 && e.ActiveInText == 0)) return;
        var before = Snapshot();
        // Ordenados por posición; se aplican del último al primero y se corre cada cursor lo que movieron los de antes.
        var order = edits.Select((e, i) => (e, i)).OrderBy(x => x.e.Offset).ToList();
        Document.BeginGroup(before, kind, merge);
        var result = new Selection[edits.Count];
        try
        {
            for (int k = order.Count - 1; k >= 0; k--)
            {
                var e = order[k].e;
                if (e.Length > 0 || e.Text.Length > 0) Document.Replace(e.Offset, e.Length, e.Text);
            }

            int delta = 0;
            foreach (var (e, i) in order)
            {
                int start = e.Offset + delta;
                result[i] = new Selection(start + e.AnchorInText, start + e.ActiveInText);
                delta += e.Text.Length - e.Length;
            }

            Restore(result);
        }
        finally
        {
            Document.EndGroup(Snapshot());
        }
    }

    /// <summary>Cambios por líneas (sangrar, comentar): las selecciones siguen a su texto, sin saltar al principio de lo puesto.</summary>
    private void ApplyLineEdits(List<Edit> edits)
    {
        if (edits.Count == 0) return;
        var before = Snapshot();
        var result = _selections.ToList();
        Document.BeginGroup(before);
        try
        {
            foreach (var e in edits.OrderByDescending(e => e.Offset))
            {
                Document.Replace(e.Offset, e.Length, e.Text);
                int delta = e.Text.Length - e.Length;
                for (int i = 0; i < result.Count; i++)
                    result[i] = new Selection(Shift(result[i].Anchor, e.Offset, e.Length, delta), Shift(result[i].Active, e.Offset, e.Length, delta));
            }

            Restore(result);
        }
        finally
        {
            Document.EndGroup(Snapshot());
        }
    }

    /// <summary>Las líneas que tocan las selecciones (una que acaba en la columna 0 de la siguiente no la cuenta).</summary>
    private List<int> SelectedLines() => [.. LineBlocks().SelectMany(b => Enumerable.Range(b.First, b.Last - b.First + 1))];

    private List<(int First, int Last)> LineBlocks()
    {
        var blocks = new List<(int First, int Last)>();
        foreach (var s in _selections.OrderBy(s => s.Start))
        {
            int first = Document.LineOf(s.Start);
            int last = Document.LineOf(s.End);
            if (last > first && s.End == Document.LineStart(last)) last--;
            if (blocks.Count > 0 && first <= blocks[^1].Last + 1) blocks[^1] = (blocks[^1].First, Math.Max(last, blocks[^1].Last));
            else blocks.Add((first, last));
        }

        return blocks;
    }

    private static List<Selection> Normalize(List<Selection> list)
    {
        if (list.Count == 1) return list;
        var sorted = list.OrderBy(s => s.Start).ThenBy(s => s.End).ToList();
        var merged = new List<Selection> { sorted[0] };
        for (int i = 1; i < sorted.Count; i++)
        {
            var last = merged[^1];
            var s = sorted[i];
            bool overlap = s.Start < last.End || (s.Start == last.End && (s.IsEmpty || last.IsEmpty) && s.Start == last.Start) || (s.IsEmpty && last.IsEmpty && s.Active == last.Active);
            if (overlap)
            {
                int start = Math.Min(last.Start, s.Start), end = Math.Max(last.End, s.End);
                bool forward = last.Active >= last.Anchor;
                merged[^1] = forward ? new Selection(start, end) : new Selection(end, start);
            }
            else
            {
                merged.Add(s);
            }
        }

        return merged;
    }

    private int Clamp(int offset) => Math.Clamp(offset, 0, Document.Length);

    private string Outdented(string whitespace)
    {
        if (whitespace.EndsWith('\t')) return whitespace[..^1];
        int spaces = whitespace.Length - whitespace.TrimEnd(' ').Length;
        return whitespace[..^Math.Min(spaces, TabSize)];
    }

    internal static int LeadingWhitespace(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] is ' ' or '\t') i++;
        return i;
    }

    /// <summary>Columna en pantalla de una columna del texto, con los tabuladores abiertos hasta su parada.</summary>
    public int VisualColumn(int line, int column)
    {
        string text = Document.GetLine(line);
        int visual = 0;
        for (int i = 0; i < Math.Min(column, text.Length); i++) visual = text[i] == '\t' ? (visual / TabSize + 1) * TabSize : visual + 1;
        return visual;
    }

    /// <summary>La columna del texto más cercana a una columna en pantalla (sin pasar del final de la línea).</summary>
    public int ColumnOfVisual(int line, int visual)
    {
        string text = Document.GetLine(line);
        int v = 0;
        for (int i = 0; i < text.Length; i++)
        {
            int next = text[i] == '\t' ? (v / TabSize + 1) * TabSize : v + 1;
            if (next > visual) return visual - v < next - visual ? i : i + 1;
            v = next;
        }

        return text.Length;
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static int Class(char c) => IsWord(c) ? 0 : char.IsWhiteSpace(c) ? 1 : 2;

    /// <summary>La palabra (o el tramo de signos o de espacios) que contiene el desplazamiento, sin cruzar líneas.</summary>
    public (int Start, int End) WordAt(int offset)
    {
        int line = Document.LineOf(offset);
        int ls = Document.LineStart(line), le = Document.LineEnd(line);
        if (ls == le) return (offset, offset);
        int probe = offset < le && (offset == ls || IsWord(Document[offset]) || !IsWord(Document[offset - 1])) ? offset : offset - 1;
        int cls = Class(Document[probe]);
        int s = probe, e = probe + 1;
        while (s > ls && Class(Document[s - 1]) == cls) s--;
        while (e < le && Class(Document[e]) == cls) e++;
        return (s, e);
    }

    /// <summary>Ctrl+←/→: salta espacios y luego una palabra o un tramo de signos; el salto de línea es una parada.</summary>
    public int WordBoundary(int offset, int direction)
    {
        int n = Document.Length;
        if (direction > 0)
        {
            if (offset >= n) return n;
            if (Document[offset] == '\n') return offset + 1;
            int i = offset;
            while (i < n && Document[i] is ' ' or '\t') i++;
            if (i < n && Document[i] != '\n')
            {
                int cls = Class(Document[i]);
                while (i < n && Document[i] != '\n' && Class(Document[i]) == cls && !char.IsWhiteSpace(Document[i])) i++;
            }

            return i;
        }

        if (offset <= 0) return 0;
        if (Document[offset - 1] == '\n') return offset - 1;
        int j = offset;
        while (j > 0 && Document[j - 1] is ' ' or '\t') j--;
        if (j > 0 && Document[j - 1] != '\n')
        {
            int cls = Class(Document[j - 1]);
            while (j > 0 && Document[j - 1] != '\n' && Class(Document[j - 1]) == cls && !char.IsWhiteSpace(Document[j - 1])) j--;
        }

        return j;
    }
}
