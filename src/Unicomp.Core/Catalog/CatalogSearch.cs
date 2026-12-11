// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Schematic;

namespace Unicomp.Core.Catalog;

/// <summary>
/// Búsqueda del catálogo (diseno.md §3.1): cada palabra de la consulta tiene que casar con el nombre, el id, la categoría,
/// los alias o el prefijo de referencia, sin tildes ni mayúsculas; una tabla corta de sinónimos («resistor» vale por
/// «resistencia») y un número con sufijo («10k», «100n») filtra por el valor de fábrica.
/// </summary>
public static class CatalogSearch
{
    private static readonly string[][] Synonyms =
    [
        ["resistencia", "resistor", "r"],
        ["condensador", "capacitor", "c"],
        ["led", "diodo luminoso"],
        ["pulsador", "boton", "switch"],
    ];

    public static bool Match(ComponentDefinition definition, string? query)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var words = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;
        string text = Normalize(string.Join(" | ", new[] { definition.Name, definition.Id, definition.Category }.Concat(definition.Aliases ?? [])));
        string prefix = Normalize(definition.ReferencePrefix);
        double value = definition.Electrical.Value;
        return words.All(w => Terms(w).Any(t => MatchTerm(t, text, prefix)) || (SymbolShapes.ParseValue(w) is { } v && value > 0 && Math.Abs(value - v) <= v * 0.01));
    }

    /// <summary>Los componentes que casan, en el orden del catálogo.</summary>
    public static IEnumerable<ComponentDefinition> Filter(IEnumerable<ComponentDefinition> components, string? query) =>
        components.Where(c => Match(c, query));

    /// <summary>Minúsculas y sin tildes («Botón» → «boton»), para comparar como escribe un estudiante con prisa.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (char c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static string[] Terms(string word) =>
        Synonyms.FirstOrDefault(g => g.Contains(word)) ?? [word];

    // Una o dos letras solo valen como prefijo de referencia («R», «C»); si no, «r» casaría con casi todo. Dos caracteres con una cifra («49» en SS49E) sí buscan dentro del texto.
    private static bool MatchTerm(string term, string text, string prefix) =>
        term.Length <= 2 && !(term.Length == 2 && term.Any(char.IsAsciiDigit)) ? term == prefix : text.Contains(term, StringComparison.Ordinal);
}
