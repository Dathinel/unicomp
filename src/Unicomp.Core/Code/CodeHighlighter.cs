// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Code;

/// <summary>
/// Los colores de un documento línea a línea con <see cref="CppLexer"/>: guarda el estado con que empieza cada línea y, al cambiar
/// el texto, solo invalida desde la línea tocada. Pedir los tokens de la línea 9000 de un archivo recién abierto lexea hasta ahí
/// una vez (unos milisegundos); escribir después solo relexea desde la línea editada hasta la última que se pinte.
/// </summary>
public sealed class CodeHighlighter
{
    private readonly CodeDocument _document;
    // Estado al empezar cada línea; válido para las primeras _valid.
    private readonly List<LexState> _starts = [LexState.Normal];
    private int _valid = 1;
    private readonly List<CodeToken> _scratch = [];

    private readonly bool _python;

    /// <param name="document">El documento que se colorea.</param>
    /// <param name="python">Léxico de Python (archivos .py de MicroPython) en vez del de C++.</param>
    public CodeHighlighter(CodeDocument document, bool python = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        _document = document;
        _python = python;
        document.Changed += OnChanged;
    }

    private void OnChanged(TextChange change)
    {
        // Lo de después de la línea tocada se vuelve a lexear cuando se pida (solo hasta lo que se vea).
        int keep = change.Start.Line + 1;
        if (_starts.Count > keep) _starts.RemoveRange(keep, _starts.Count - keep);
        _valid = Math.Min(_valid, keep);
    }

    /// <summary>El estado con que empieza la línea (lexea lo que falte hasta ella).</summary>
    public LexState StateAt(int line)
    {
        line = Math.Clamp(line, 0, _document.LineCount - 1);
        while (_valid <= line)
        {
            int prev = _valid - 1;
            _scratch.Clear();
            var next = Lex(_document.GetLine(prev), _starts[prev], _scratch);
            if (_valid < _starts.Count) _starts[_valid] = next; else _starts.Add(next);
            _valid++;
        }

        return _starts[line];
    }

    /// <summary>Los tokens de la línea, en <paramref name="tokens"/> (se vacía antes).</summary>
    public void Tokens(int line, List<CodeToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        tokens.Clear();
        var state = StateAt(line);
        var end = Lex(_document.GetLine(line), state, tokens);
        // De paso deja listo el estado de la siguiente.
        if (line + 1 < _document.LineCount && _valid == line + 1)
        {
            if (_valid < _starts.Count) _starts[_valid] = end; else _starts.Add(end);
            _valid++;
        }
    }

    private LexState Lex(string line, LexState state, List<CodeToken> tokens) =>
        _python ? PythonLexer.Tokenize(line, state, tokens) : CppLexer.Tokenize(line, state, tokens);
}
