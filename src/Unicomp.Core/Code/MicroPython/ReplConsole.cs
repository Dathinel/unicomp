// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;

namespace Unicomp.Core.Code.MicroPython;

/// <summary>
/// La caja de entrada del REPL en el monitor (diseno-micros-fisica.md §3.4): historial con flecha arriba y abajo, Intro manda la línea
/// con «\r» (lo que espera el REPL), Tab manda lo escrito hasta ahí con «\t» para que el micro complete por su cuenta, y
/// Ctrl+C (interrumpir) y Ctrl+D (reiniciar en blando) son un byte. Sin interfaz: la App solo pone los botones.
/// </summary>
public sealed class ReplConsole
{
    private readonly List<string> _history = [];
    private int _cursor;
    private string _draft = "";

    public const int MaxHistory = 200;

    public IReadOnlyList<string> History => _history;

    /// <summary>La línea para mandar al micro; se guarda en el historial (no las vacías ni la misma dos veces seguidas).</summary>
    public byte[] Submit(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 0 && (_history.Count == 0 || _history[^1] != text))
        {
            _history.Add(text);
            if (_history.Count > MaxHistory) _history.RemoveAt(0);
        }

        _cursor = _history.Count;
        _draft = "";
        return Encoding.UTF8.GetBytes(text + "\r");
    }

    /// <summary>Lo escrito hasta ahora seguido de Tab: el REPL del micro completa o enseña las opciones.</summary>
    public static byte[] Tab(string text) => Encoding.UTF8.GetBytes(text + "\t");

    public static byte[] Interrupt => [RawRepl.CtrlC];

    public static byte[] SoftReset => [RawRepl.CtrlD];

    /// <summary>Flecha arriba: la línea anterior del historial (lo que se estaba escribiendo se recuerda para volver con flecha abajo).</summary>
    public string Previous(string current)
    {
        if (_history.Count == 0) return current;
        if (_cursor == _history.Count) _draft = current;
        _cursor = Math.Max(0, _cursor - 1);
        return _history[_cursor];
    }

    /// <summary>Flecha abajo: la siguiente, y al final lo que se estaba escribiendo.</summary>
    public string Next(string current)
    {
        if (_cursor >= _history.Count) return current;
        _cursor++;
        return _cursor == _history.Count ? _draft : _history[_cursor];
    }
}
