// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Code;

/// <summary>
/// Tabla de piezas (diseno-micros-fisica.md §3.2): el texto original sin tocar, un búfer de añadidos que solo crece y la lista de
/// piezas que los hilan. Cada búfer guarda dónde tiene sus saltos de línea, así que la línea de un desplazamiento y el principio de
/// una línea se hallan con dos búsquedas binarias aunque el archivo tenga 10 000 líneas. Solo conoce '\n': los finales CRLF los
/// quita y los vuelve a poner <see cref="CodeDocument"/>.
/// </summary>
public sealed class TextBuffer
{
    private sealed class Store
    {
        public char[] Chars;
        public int Count;
        public readonly List<int> Newlines = [];

        public Store(string text)
        {
            Chars = text.ToCharArray();
            Count = Chars.Length;
            for (int i = 0; i < Count; i++)
                if (Chars[i] == '\n') Newlines.Add(i);
        }

        public int Append(string text)
        {
            int start = Count;
            if (Count + text.Length > Chars.Length) Array.Resize(ref Chars, Math.Max(Chars.Length * 2, Count + text.Length + 256));
            text.CopyTo(0, Chars, Count, text.Length);
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n') Newlines.Add(start + i);
            Count += text.Length;
            return start;
        }

        /// <summary>Índice en <see cref="Newlines"/> del primer salto en o después de <paramref name="position"/>.</summary>
        public int FirstNewlineAtOrAfter(int position)
        {
            int i = Newlines.BinarySearch(position);
            return i >= 0 ? i : ~i;
        }
    }

    private readonly record struct Piece(bool Added, int Start, int Length, int FirstNewline, int Newlines);

    private readonly Store _original;
    private readonly Store _added = new("");
    private readonly List<Piece> _pieces = [];
    // Desplazamiento y línea donde empieza cada pieza; se rehacen solo cuando algo cambió.
    private int[] _pieceOffset = [];
    private int[] _pieceLine = [];
    private bool _indexStale = true;
    // La última inserción, para que escribir letra a letra alargue la misma pieza en vez de partir una nueva cada vez.
    private int _lastInsertEnd = -1;
    private int _lastInsertPiece = -1;

    public TextBuffer(string text = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        _original = new Store(text);
        if (text.Length > 0) _pieces.Add(new Piece(false, 0, text.Length, 0, _original.Newlines.Count));
        Length = text.Length;
        LineBreaks = _original.Newlines.Count;
    }

    public int Length { get; private set; }

    /// <summary>Saltos de línea del texto; hay uno más de líneas.</summary>
    public int LineBreaks { get; private set; }

    public int LineCount => LineBreaks + 1;

    /// <summary>Piezas en la tabla (para las pruebas de rendimiento: escribir seguido no debe multiplicarlas).</summary>
    public int PieceCount => _pieces.Count;

    private Store Of(Piece p) => p.Added ? _added : _original;

    private Piece Make(bool added, int start, int length)
    {
        var store = added ? _added : _original;
        int first = store.FirstNewlineAtOrAfter(start);
        int end = store.FirstNewlineAtOrAfter(start + length);
        return new Piece(added, start, length, first, end - first);
    }

    private void Reindex()
    {
        if (!_indexStale) return;
        if (_pieceOffset.Length < _pieces.Count + 1)
        {
            _pieceOffset = new int[_pieces.Count + 16];
            _pieceLine = new int[_pieces.Count + 16];
        }

        int offset = 0, line = 0;
        for (int i = 0; i < _pieces.Count; i++)
        {
            _pieceOffset[i] = offset;
            _pieceLine[i] = line;
            offset += _pieces[i].Length;
            line += _pieces[i].Newlines;
        }

        _pieceOffset[_pieces.Count] = offset;
        _pieceLine[_pieces.Count] = line;
        _indexStale = false;
    }

    /// <summary>La pieza que contiene <paramref name="offset"/> (la última si es el final del texto).</summary>
    private int PieceAt(int offset)
    {
        Reindex();
        int lo = 0, hi = _pieces.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >> 1;
            if (_pieceOffset[mid] <= offset) lo = mid; else hi = mid - 1;
        }

        return lo;
    }

    public char this[int offset]
    {
        get
        {
            if ((uint)offset >= (uint)Length) throw new ArgumentOutOfRangeException(nameof(offset));
            int i = PieceAt(offset);
            var p = _pieces[i];
            return Of(p).Chars[p.Start + offset - _pieceOffset[i]];
        }
    }

    public string GetText() => GetText(0, Length);

    public string GetText(int offset, int length)
    {
        CheckRange(offset, length);
        if (length == 0) return "";
        return string.Create(length, (this, offset), static (span, state) => state.Item1.CopyTo(state.offset, span));
    }

    /// <summary>Copia <c>destination.Length</c> caracteres desde <paramref name="offset"/>.</summary>
    public void CopyTo(int offset, Span<char> destination)
    {
        CheckRange(offset, destination.Length);
        if (destination.IsEmpty) return;
        int i = PieceAt(offset);
        int within = offset - _pieceOffset[i];
        int written = 0;
        while (written < destination.Length)
        {
            var p = _pieces[i];
            int take = Math.Min(p.Length - within, destination.Length - written);
            Of(p).Chars.AsSpan(p.Start + within, take).CopyTo(destination[written..]);
            written += take;
            within = 0;
            i++;
        }
    }

    /// <summary>Desplazamiento donde empieza la línea <paramref name="line"/> (desde 0).</summary>
    public int LineStart(int line)
    {
        if ((uint)line > (uint)LineBreaks) throw new ArgumentOutOfRangeException(nameof(line));
        if (line == 0) return 0;
        Reindex();
        // La pieza que tiene el salto número «line» (contando desde 1).
        int lo = 0, hi = _pieces.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_pieceLine[mid] + _pieces[mid].Newlines < line) lo = mid + 1; else hi = mid;
        }

        var p = _pieces[lo];
        int k = line - _pieceLine[lo] - 1;
        int newline = Of(p).Newlines[p.FirstNewline + k];
        return _pieceOffset[lo] + newline - p.Start + 1;
    }

    /// <summary>Línea (desde 0) del desplazamiento; el final del texto cae en la última.</summary>
    public int LineOf(int offset)
    {
        if ((uint)offset > (uint)Length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (_pieces.Count == 0) return 0;
        int i = PieceAt(offset);
        var p = _pieces[i];
        var store = Of(p);
        int before = store.FirstNewlineAtOrAfter(p.Start + offset - _pieceOffset[i]) - p.FirstNewline;
        return _pieceLine[i] + before;
    }

    /// <summary>Largo de la línea sin su salto.</summary>
    public int LineLength(int line) => (line == LineBreaks ? Length : LineStart(line + 1) - 1) - LineStart(line);

    public string GetLine(int line)
    {
        int start = LineStart(line);
        return GetText(start, (line == LineBreaks ? Length : LineStart(line + 1) - 1) - start);
    }

    public void Insert(int offset, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if ((uint)offset > (uint)Length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (text.Length == 0) return;
        int start = _added.Append(text);
        if (offset == _lastInsertEnd && _lastInsertPiece >= 0 && _lastInsertPiece < _pieces.Count
            && _pieces[_lastInsertPiece] is { Added: true } last && last.Start + last.Length == start)
        {
            // Escribir seguido: la pieza crece y nada más se mueve.
            _pieces[_lastInsertPiece] = Make(true, last.Start, last.Length + text.Length);
        }
        else
        {
            var piece = Make(true, start, text.Length);
            int index;
            if (_pieces.Count == 0 || offset == Length)
            {
                index = _pieces.Count;
                _pieces.Add(piece);
            }
            else
            {
                int i = PieceAt(offset);
                int within = offset - _pieceOffset[i];
                if (within == 0)
                {
                    index = i;
                    _pieces.Insert(i, piece);
                }
                else
                {
                    var p = _pieces[i];
                    _pieces[i] = Make(p.Added, p.Start, within);
                    _pieces.Insert(i + 1, piece);
                    _pieces.Insert(i + 2, Make(p.Added, p.Start + within, p.Length - within));
                    index = i + 1;
                }
            }

            _lastInsertPiece = index;
        }

        _indexStale = true;
        Length += text.Length;
        LineBreaks = _added.Newlines.Count - _added.FirstNewlineAtOrAfter(start) + LineBreaks;
        _lastInsertEnd = offset + text.Length;
    }

    public void Delete(int offset, int length)
    {
        CheckRange(offset, length);
        if (length == 0) return;
        int first = PieceAt(offset);
        int end = offset + length;
        var replacement = new List<Piece>(2);
        int i = first;
        int removedBreaks = 0;
        while (i < _pieces.Count && _pieceOffset[i] < end)
        {
            var p = _pieces[i];
            int pStart = _pieceOffset[i];
            int cutFrom = Math.Max(offset, pStart) - pStart;
            int cutTo = Math.Min(end, pStart + p.Length) - pStart;
            if (cutFrom > 0) replacement.Add(Make(p.Added, p.Start, cutFrom));
            if (cutTo < p.Length) replacement.Add(Make(p.Added, p.Start + cutTo, p.Length - cutTo));
            removedBreaks += p.Newlines;
            i++;
        }

        foreach (var r in replacement) removedBreaks -= r.Newlines;
        _pieces.RemoveRange(first, i - first);
        _pieces.InsertRange(first, replacement);
        Length -= length;
        LineBreaks -= removedBreaks;
        _indexStale = true;
        _lastInsertEnd = -1;
        _lastInsertPiece = -1;
    }

    private void CheckRange(int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > Length - length) throw new ArgumentOutOfRangeException(nameof(offset), $"[{offset}, +{length}) fuera de 0..{Length}");
    }
}
