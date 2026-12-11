// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Code;

/// <summary>Un tramo plegable: se queda visible <see cref="StartLine"/> y se esconden las siguientes hasta <see cref="EndLine"/> incluida.</summary>
public readonly record struct FoldRange(int StartLine, int EndLine);

/// <summary>
/// Plegado (diseno-micros-fisica.md §3.2): qué se puede plegar (llaves, comentarios de bloque y <c>#if</c>…<c>#endif</c> que
/// abarcan más de una línea, fuera de cadenas y comentarios) y qué está plegado, con la cuenta entre líneas del documento y
/// líneas en pantalla.
/// </summary>
public sealed class CodeFolding
{
    private readonly CodeDocument _document;
    private List<FoldRange> _ranges = [];
    private readonly SortedSet<int> _collapsed = [];
    // Tramos escondidos, sin solapes y en orden, con cuántas líneas esconden los de antes (para pasar de pantalla a documento).
    private List<(int First, int Last)> _hidden = [];
    private int[] _hiddenBefore = [];

    public CodeFolding(CodeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _document = document;
        document.Changed += OnChanged;
    }

    public IReadOnlyList<FoldRange> Ranges => _ranges;

    public IReadOnlySet<int> Collapsed => _collapsed;

    public event Action? Changed;

    /// <summary>Calcula los tramos plegables con los tokens del resaltado; los plegados que ya no empiezan un tramo se abren.</summary>
    public void Update(CodeHighlighter highlighter)
    {
        _ranges = Compute(_document, highlighter);
        var starts = _ranges.Select(r => r.StartLine).ToHashSet();
        _collapsed.RemoveWhere(l => !starts.Contains(l));
        Rebuild();
    }

    public static List<FoldRange> Compute(CodeDocument document, CodeHighlighter highlighter)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(highlighter);
        var result = new List<FoldRange>();
        var braces = new Stack<int>();
        var conditionals = new Stack<int>();
        var tokens = new List<CodeToken>();
        int commentStart = -1;
        for (int line = 0; line < document.LineCount; line++)
        {
            bool inComment = highlighter.StateAt(line) == LexState.BlockComment;
            if (inComment && commentStart < 0) commentStart = line - 1;
            if (!inComment && commentStart >= 0)
            {
                if (line - 1 > commentStart) result.Add(new FoldRange(commentStart, line - 1));
                commentStart = -1;
            }

            highlighter.Tokens(line, tokens);
            string text = document.GetLine(line);
            foreach (var t in tokens)
            {
                if (t.Kind == CodeTokenKind.Operator)
                {
                    for (int i = t.Start; i < t.Start + t.Length; i++)
                    {
                        if (text[i] == '{') braces.Push(line);
                        else if (text[i] == '}' && braces.Count > 0)
                        {
                            int open = braces.Pop();
                            if (line > open) result.Add(new FoldRange(open, line - 1 > open && text.TrimStart().StartsWith('}') ? line - 1 : line));
                        }
                    }
                }
                else if (t.Kind == CodeTokenKind.Preprocessor && t.Start == CodeEditing.LeadingWhitespace(text))
                {
                    string word = text.AsSpan(t.Start + 1, t.Length - 1).Trim().ToString();
                    if (word is "if" or "ifdef" or "ifndef") conditionals.Push(line);
                    else if (word == "endif" && conditionals.Count > 0)
                    {
                        int open = conditionals.Pop();
                        if (line > open + 1) result.Add(new FoldRange(open, line - 1));
                    }
                }
            }
        }

        result.Sort((a, b) => a.StartLine != b.StartLine ? a.StartLine.CompareTo(b.StartLine) : b.EndLine.CompareTo(a.EndLine));
        // Un tramo por línea de inicio (el más largo).
        return [.. result.Where(r => r.EndLine > r.StartLine).DistinctBy(r => r.StartLine)];
    }

    /// <summary>Pliega o despliega el tramo que empieza en esa línea; false si no empieza ninguno.</summary>
    public bool Toggle(int line)
    {
        if (!_ranges.Any(r => r.StartLine == line)) return false;
        if (!_collapsed.Remove(line)) _collapsed.Add(line);
        Rebuild();
        return true;
    }

    /// <summary>Ctrl+K Ctrl+0 y Ctrl+K Ctrl+J: todo plegado o todo abierto.</summary>
    public void SetAll(bool collapsed)
    {
        _collapsed.Clear();
        if (collapsed) foreach (var r in _ranges) _collapsed.Add(r.StartLine);
        Rebuild();
    }

    /// <summary>Abre los plegados que esconden la línea (al llegar el cursor o un resultado de búsqueda ahí).</summary>
    public bool Reveal(int line)
    {
        bool any = false;
        foreach (var r in _ranges)
            if (_collapsed.Contains(r.StartLine) && line > r.StartLine && line <= r.EndLine) any |= _collapsed.Remove(r.StartLine);
        if (any) Rebuild();
        return any;
    }

    /// <summary>El tramo plegado que empieza en esa línea (para pintar «…» al final), o null.</summary>
    public FoldRange? CollapsedAt(int line) => _collapsed.Contains(line) && _ranges.FirstOrDefault(r => r.StartLine == line) is { EndLine: > 0 } r ? r : null;

    public bool IsHidden(int line)
    {
        int i = HiddenIndex(line);
        return i >= 0 && line <= _hidden[i].Last;
    }

    /// <summary>Líneas que se ven (las del documento menos las plegadas).</summary>
    public int VisibleCount => _document.LineCount - (_hidden.Count == 0 ? 0 : _hiddenBefore[^1] + (_hidden[^1].Last - _hidden[^1].First + 1));

    /// <summary>La línea del documento que se ve en la fila <paramref name="row"/> de la pantalla.</summary>
    public int LineOfRow(int row)
    {
        row = Math.Clamp(row, 0, Math.Max(0, VisibleCount - 1));
        int line = row;
        // Cada tramo escondido que empieza antes de la línea buscada la empuja hacia abajo.
        foreach (var (first, last) in _hidden)
        {
            if (first > line) break;
            line += last - first + 1;
        }

        return Math.Min(line, _document.LineCount - 1);
    }

    /// <summary>La fila de la pantalla de una línea (la del tramo plegado que la contiene, si está escondida).</summary>
    public int RowOfLine(int line)
    {
        int i = HiddenIndex(line);
        if (i < 0) return line;
        var (first, last) = _hidden[i];
        if (line <= last) return first - 1 - _hiddenBefore[i];
        return line - _hiddenBefore[i] - (last - first + 1);
    }

    /// <summary>La línea visible siguiente o anterior (para ↑ y ↓ con plegados); la misma si no hay.</summary>
    public int Step(int line, int delta)
    {
        int row = RowOfLine(line) + delta;
        if (row < 0 || row >= VisibleCount) return line;
        return LineOfRow(row);
    }

    private int HiddenIndex(int line)
    {
        int lo = 0, hi = _hidden.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (_hidden[mid].First <= line) { found = mid; lo = mid + 1; } else hi = mid - 1;
        }

        return found;
    }

    private void Rebuild()
    {
        var spans = _ranges.Where(r => _collapsed.Contains(r.StartLine)).Select(r => (First: r.StartLine + 1, Last: Math.Min(r.EndLine, _document.LineCount - 1)))
            .Where(s => s.Last >= s.First).OrderBy(s => s.First).ToList();
        var merged = new List<(int First, int Last)>();
        foreach (var s in spans)
        {
            if (merged.Count > 0 && s.First <= merged[^1].Last + 1) merged[^1] = (merged[^1].First, Math.Max(merged[^1].Last, s.Last));
            else merged.Add(s);
        }

        _hidden = merged;
        _hiddenBefore = new int[merged.Count];
        int total = 0;
        for (int i = 0; i < merged.Count; i++)
        {
            _hiddenBefore[i] = total;
            total += merged[i].Last - merged[i].First + 1;
        }

        Changed?.Invoke();
    }

    // Al cambiar el texto los plegados de después se corren con sus líneas; los tramos se recalculan cuando el control llame a Update.
    private void OnChanged(TextChange change)
    {
        int added = 0;
        foreach (char c in change.Inserted) if (c == '\n') added++;
        int delta = added - (change.OldEnd.Line - change.Start.Line);
        if (delta == 0 && _collapsed.Count == 0) return;
        // Una línea se corre si el cambio empieza antes de ella (o justo en su columna 0 sin borrar nada: el texto entra delante).
        bool Moves(int line) => line > change.Start.Line || (line == change.Start.Line && change.Start.Column == 0 && change.RemovedLength == 0);
        var moved = _collapsed.Select(l => Moves(l) ? l + delta : l).Where(l => l >= 0 && l < _document.LineCount).ToList();
        _collapsed.Clear();
        foreach (int l in moved) _collapsed.Add(l);
        _ranges = [.. _ranges.Select(r => new FoldRange(Moves(r.StartLine) ? r.StartLine + delta : r.StartLine, r.EndLine >= change.Start.Line ? r.EndLine + delta : r.EndLine))
            .Where(r => r.StartLine >= 0 && r.EndLine > r.StartLine)];
        Rebuild();
    }
}
