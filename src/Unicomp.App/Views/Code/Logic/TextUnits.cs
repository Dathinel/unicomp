// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Code;

namespace Unicomp.App.Views.Code.Logic;

/// <summary>Las unidades de texto de UI Automation (mismo orden que <c>Microsoft.UI.Xaml.Automation.Text.TextUnit</c>).</summary>
public enum TextUnitKind
{
    Character,
    Format,
    Word,
    Line,
    Paragraph,
    Page,
    Document,
}

/// <summary>
/// Lo que pide Narrador a un rango de texto (<c>ITextRangeProvider</c>), sin WinUI: ampliar a la unidad que lo contiene y moverse
/// por unidades. Una línea es una línea del documento con su salto (lo que Narrador lee al subir y bajar); un párrafo, lo mismo;
/// una página, 30 líneas; Format equivale a palabra (el editor no tiene formatos distintos).
/// </summary>
public static class TextUnits
{
    public const int PageLines = 30;

    /// <summary>El tramo [inicio, fin) de la unidad que contiene <paramref name="offset"/>.</summary>
    public static (int Start, int End) Enclosing(CodeDocument document, int offset, TextUnitKind unit)
    {
        ArgumentNullException.ThrowIfNull(document);
        offset = Math.Clamp(offset, 0, document.Length);
        switch (unit)
        {
            case TextUnitKind.Character:
                return (offset, Math.Min(offset + 1, document.Length));
            case TextUnitKind.Word:
            case TextUnitKind.Format:
            {
                int start = WordStart(document, offset);
                return (start, NextWordStart(document, start));
            }

            case TextUnitKind.Line:
            case TextUnitKind.Paragraph:
            {
                int line = document.LineOf(offset);
                return (document.LineStart(line), LineEndWithBreak(document, line));
            }

            case TextUnitKind.Page:
            {
                int line = document.LineOf(offset) / PageLines * PageLines;
                int last = Math.Min(document.LineCount - 1, line + PageLines - 1);
                return (document.LineStart(line), LineEndWithBreak(document, last));
            }

            default:
                return (0, document.Length);
        }
    }

    /// <summary>
    /// Mueve un punto <paramref name="count"/> unidades (negativas hacia atrás) y dice cuántas se movió de verdad: desde el principio
    /// de una unidad, al principio de la siguiente (como hace UIA con <c>MoveEndpointByUnit</c>).
    /// </summary>
    public static int Move(CodeDocument document, ref int offset, TextUnitKind unit, int count)
    {
        ArgumentNullException.ThrowIfNull(document);
        int moved = 0;
        while (moved != count)
        {
            int step = count > 0 ? 1 : -1;
            int next = Step(document, offset, unit, step);
            if (next == offset) break;
            offset = next;
            moved += step;
        }

        return moved;
    }

    private static int Step(CodeDocument document, int offset, TextUnitKind unit, int direction)
    {
        switch (unit)
        {
            case TextUnitKind.Character:
                return Math.Clamp(offset + direction, 0, document.Length);
            case TextUnitKind.Word:
            case TextUnitKind.Format:
                return direction > 0 ? NextWordStart(document, offset) : PreviousWordStart(document, offset);
            case TextUnitKind.Line:
            case TextUnitKind.Paragraph:
            case TextUnitKind.Page:
            {
                int lines = unit == TextUnitKind.Page ? PageLines : 1;
                int line = document.LineOf(offset);
                if (direction > 0) return line + lines < document.LineCount ? document.LineStart(line + lines) : document.Length;
                int start = document.LineStart(line);
                return offset > start ? start : document.LineStart(Math.Max(0, line - lines));
            }

            default:
                return direction > 0 ? document.Length : 0;
        }
    }

    private static int LineEndWithBreak(CodeDocument document, int line) =>
        line + 1 < document.LineCount ? document.LineStart(line + 1) : document.Length;

    private static int Class(char c) => char.IsLetterOrDigit(c) || c == '_' ? 0 : c == '\n' ? 3 : char.IsWhiteSpace(c) ? 1 : 2;

    // Una palabra es un tramo de letras (o de signos) con los espacios que la siguen, como en los cuadros de texto de Windows.
    private static int WordStart(CodeDocument document, int offset)
    {
        if (offset >= document.Length) return document.Length;
        int i = offset;
        while (i > 0 && Class(document[i]) == 1 && Class(document[i - 1]) != 3) i--;
        int cls = Class(document[i]);
        while (i > 0 && Class(document[i - 1]) == cls && cls != 3) i--;
        return i;
    }

    private static int NextWordStart(CodeDocument document, int offset)
    {
        int n = document.Length;
        if (offset >= n) return n;
        int i = offset;
        int cls = Class(document[i]);
        i++;
        if (cls != 3) while (i < n && Class(document[i]) == cls) i++;
        while (i < n && Class(document[i]) == 1) i++;
        return i;
    }

    private static int PreviousWordStart(CodeDocument document, int offset)
    {
        if (offset <= 0) return 0;
        int start = WordStart(document, offset - 1);
        return start;
    }
}
