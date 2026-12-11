// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Warnings;

namespace Unicomp.App.Views.Warnings.Logic;

/// <summary>Orden, filtro y textos del panel Avisos (diseno.md §3.6), sin WinUI para poder probarlo.</summary>
public static class WarningList
{
    /// <summary>Errores primero, después avisos y al final información; dentro de cada grupo, en el orden de las reglas. Con <paramref name="onlyErrors"/> solo los errores.</summary>
    public static List<CircuitWarning> Order(IEnumerable<CircuitWarning> warnings, bool onlyErrors)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        return warnings.Where(w => !onlyErrors || w.Severity == Severity.Error).OrderByDescending(w => w.Severity).ToList();
    }

    public static string GroupTitle(Severity severity) => severity switch
    {
        Severity.Error => "Errores",
        Severity.Warning => "Avisos",
        _ => "Información",
    };

    /// <summary>Texto de la pestaña: «Avisos» o «Avisos (3)».</summary>
    public static string TabText(int count) => count == 0 ? "Avisos" : $"Avisos ({count})";

    /// <summary>Texto de la barra de estado: vacío sin avisos, «⚠ 3» con ellos.</summary>
    public static string StatusText(int count) => count == 0 ? "" : $"⚠ {count}";

    /// <summary>Cabecera de una fila: «LED1 · LED sin resistencia».</summary>
    public static string RowText(CircuitWarning warning, WarningExplanation text)
    {
        ArgumentNullException.ThrowIfNull(warning);
        ArgumentNullException.ThrowIfNull(text);
        return $"{warning.ComponentId} · {text.Title}";
    }

    /// <summary>Clave estable de una fila para recordar si está desplegada entre repintados.</summary>
    public static string Key(CircuitWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);
        return warning.Code + "|" + warning.ComponentId;
    }
}
