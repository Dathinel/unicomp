// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;

namespace Unicomp.Core.Cosim;

/// <summary>Bytes que un micro escribió por una UART (referencia, número de UART, bytes; prestados: copiarlos para guardarlos).</summary>
public delegate void UartBytes(string reference, int uart, ReadOnlySpan<byte> bytes);

/// <summary>Lo que escribió una UART hasta ahora: el texto y el instante virtual (ns del mundo) en que empezó cada línea.</summary>
/// <param name="Text">Las últimas líneas, siempre desde el principio de una.</param>
/// <param name="LineTimes">El instante de cada línea de <paramref name="Text"/> (una por cada «\n» más la que está a medias, si la hay).</param>
/// <param name="FirstLine">El número de la primera línea de <paramref name="Text"/> desde el arranque (las de antes ya se recortaron).</param>
public sealed record SerialText(string Text, IReadOnlyList<ulong> LineTimes, long FirstLine = 0)
{
    public static readonly SerialText Empty = new("", []);

    /// <summary>Las líneas con su marca; la última, si no acaba en «\n», está a medias (<paramref name="complete"/> false la incluye).</summary>
    public IEnumerable<(long Index, ulong Time, string Line)> Lines(bool complete = true)
    {
        int start = 0, i = 0;
        while (start < Text.Length)
        {
            int nl = Text.IndexOf('\n', start);
            if (nl < 0 && complete) yield break;
            int end = nl < 0 ? Text.Length : nl;
            yield return (FirstLine + i, i < LineTimes.Count ? LineTimes[i] : 0, Text[start..end].TrimEnd('\r'));
            i++;
            start = end + 1;
        }
    }
}

/// <summary>
/// El texto de una UART con la marca de tiempo virtual de cada línea (diseno-micros-fisica.md §3.5: las marcas del monitor son del
/// tiempo simulado, no de la pared). Cada carácter llega con su instante (el del registro más un cuadro por byte), así que la
/// marca de una línea es la de su primer carácter. Guarda los últimos <c>keep</c> caracteres, recortando por líneas enteras.
/// </summary>
public sealed class SerialLog(int keep)
{
    private readonly StringBuilder _text = new();
    private readonly List<ulong> _times = [];
    private bool _atLineStart = true;
    private long _firstLine;

    public int Length => _text.Length;

    /// <summary>Cuántos caracteres llegaron desde el principio (no baja al recortar).</summary>
    public long Total { get; private set; }

    /// <summary>Añade caracteres que empezaron a llegar en <paramref name="startNs"/>, a <paramref name="frameNs"/> por byte.</summary>
    public void Append(ulong startNs, ulong frameNs, ReadOnlySpan<char> chars)
    {
        for (int i = 0; i < chars.Length; i++)
        {
            if (_atLineStart)
            {
                _times.Add(startNs + (ulong)i * frameNs);
                _atLineStart = false;
            }

            if (chars[i] == '\n') _atLineStart = true;
        }

        _text.Append(chars);
        Total += chars.Length;
        if (_text.Length > 2 * keep) Trim();
    }

    private void Trim()
    {
        int cut = _text.Length - keep, removedLines = 0, end = 0;
        // Hasta el final de la línea que contiene el corte: el texto que queda empieza siempre en una línea.
        for (int i = 0; i < _text.Length; i++)
        {
            if (_text[i] != '\n') continue;
            removedLines++;
            end = i + 1;
            if (end >= cut) break;
        }

        if (end == 0)
        {
            // Una sola línea enorme sin «\n»: se corta por dentro y sigue siendo la misma línea, con su marca.
            _text.Remove(0, cut);
            return;
        }

        _text.Remove(0, end);
        _times.RemoveRange(0, Math.Min(removedLines, _times.Count));
        _firstLine += removedLines;
    }

    public override string ToString() => _text.ToString();

    public SerialText Snapshot() => _text.Length == 0 ? SerialText.Empty : new SerialText(_text.ToString(), [.. _times], _firstLine);

    public void Clear()
    {
        _text.Clear();
        _times.Clear();
        _atLineStart = true;
        _firstLine = 0;
    }
}
