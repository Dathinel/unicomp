// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.RegularExpressions;

namespace Unicomp.Core.Code;

/// <summary>Qué se busca: el texto, y si es una expresión regular (.NET), distingue mayúsculas o solo casa palabras enteras.</summary>
public sealed record SearchQuery(string Pattern, bool Regex = false, bool MatchCase = false, bool WholeWord = false)
{
    /// <summary>La expresión que se usa de verdad, o el error de la del alumno («falta un paréntesis»…), para enseñarlo en la barra.</summary>
    public Regex Compile()
    {
        if (string.IsNullOrEmpty(Pattern)) throw new ArgumentException("El patrón está vacío.");
        string p = Regex ? Pattern : System.Text.RegularExpressions.Regex.Escape(Pattern);
        if (WholeWord) p = $@"(?<![\w]){p}(?![\w])";
        var options = RegexOptions.Multiline | RegexOptions.CultureInvariant | (MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
        return new Regex(p, options, TimeSpan.FromSeconds(2));
    }

    /// <summary>Null si el patrón vale; si no, por qué (para el cuadro de búsqueda).</summary>
    public string? Error()
    {
        if (string.IsNullOrEmpty(Pattern)) return null;
        try
        {
            Compile();
            return null;
        }
        catch (ArgumentException e)
        {
            return e.Message;
        }
    }
}

/// <summary>Una coincidencia: dónde está y, si es regex, sus grupos para el reemplazo.</summary>
public readonly record struct SearchMatch(int Offset, int Length);

/// <summary>
/// Buscar y reemplazar en un documento (diseno-micros-fisica.md §3.2), con expresiones regulares de .NET y reemplazos con
/// <c>$1</c> y <c>${nombre}</c>. Un patrón vacío no casa nada; una coincidencia vacía (<c>^</c>) avanza un carácter para no quedarse quieta.
/// </summary>
public static class TextSearch
{
    /// <summary>Todas las coincidencias, en orden (como mucho <paramref name="limit"/>, para no colgar la barra con «.»).</summary>
    public static List<SearchMatch> FindAll(CodeDocument document, SearchQuery query, int limit = 100_000)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(query);
        var result = new List<SearchMatch>();
        if (string.IsNullOrEmpty(query.Pattern)) return result;
        var regex = query.Compile();
        foreach (Match m in regex.Matches(document.Text))
        {
            result.Add(new SearchMatch(m.Index, m.Length));
            if (result.Count >= limit) break;
        }

        return result;
    }

    /// <summary>La siguiente coincidencia desde <paramref name="from"/> (o la anterior, hacia atrás), dando la vuelta al final; null si no hay.</summary>
    public static SearchMatch? FindNext(CodeDocument document, SearchQuery query, int from, bool backward = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrEmpty(query.Pattern)) return null;
        var regex = query.Compile();
        string text = document.Text;
        from = Math.Clamp(from, 0, text.Length);
        if (!backward)
        {
            var m = regex.Match(text, from);
            if (!m.Success && from > 0) m = regex.Match(text, 0);
            return m.Success ? new SearchMatch(m.Index, m.Length) : null;
        }

        SearchMatch? last = null, lastOverall = null;
        foreach (Match m in regex.Matches(text))
        {
            if (m.Index + m.Length <= from && m.Index < from) last = new SearchMatch(m.Index, m.Length);
            lastOverall = new SearchMatch(m.Index, m.Length);
        }

        return last ?? lastOverall;
    }

    /// <summary>El texto que pondría el reemplazo en esa coincidencia (con los grupos de la regex), sin cambiar nada.</summary>
    public static string Expand(CodeDocument document, SearchQuery query, SearchMatch match, string replacement)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(replacement);
        if (!query.Regex) return replacement;
        var regex = query.Compile();
        // Se casa en el texto entero desde la coincidencia, para que \b, ^ y las miradas atrás vean lo de alrededor.
        var m = regex.Match(document.Text, match.Offset);
        return m.Success && m.Index == match.Offset && m.Length == match.Length ? m.Result(replacement) : replacement;
    }

    /// <summary>Reemplaza todas las coincidencias en un solo paso de deshacer; devuelve cuántas.</summary>
    public static int ReplaceAll(CodeDocument document, SearchQuery query, string replacement, object? selectionBefore = null, object? selectionAfter = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(replacement);
        if (string.IsNullOrEmpty(query.Pattern)) return 0;
        var regex = query.Compile();
        string text = document.Text;
        var matches = regex.Matches(text);
        if (matches.Count == 0) return 0;
        // Un cambio por coincidencia, del final al principio para que los desplazamientos de las anteriores sigan valiendo.
        document.BeginGroup(selectionBefore);
        try
        {
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                var m = matches[i];
                document.Replace(m.Index, m.Length, query.Regex ? m.Result(replacement) : replacement);
            }
        }
        finally
        {
            document.EndGroup(selectionAfter);
        }

        return matches.Count;
    }

    /// <summary>
    /// Buscar en el proyecto: las coincidencias de cada archivo de texto (sin <c>build\</c> ni ocultos), con su línea para la lista.
    /// </summary>
    public static List<(string File, int Line, int Column, string Preview)> FindInFiles(IEnumerable<string> files, SearchQuery query, int limit = 5000)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(query);
        var result = new List<(string, int, int, string)>();
        if (string.IsNullOrEmpty(query.Pattern)) return result;
        foreach (string file in files)
        {
            CodeDocument doc;
            try
            {
                doc = CodeDocument.FromBytes(File.ReadAllBytes(file));
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var m in FindAll(doc, query, limit - result.Count))
            {
                var p = doc.PositionOf(m.Offset);
                result.Add((file, p.Line, p.Column, doc.GetLine(p.Line).Trim()));
            }

            if (result.Count >= limit) break;
        }

        return result;
    }
}
