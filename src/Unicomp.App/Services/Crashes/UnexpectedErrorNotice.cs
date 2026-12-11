// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services.Crashes;

/// <summary>
/// El aviso en la ventana de un error que nadie esperaba: un texto fijo en español con la ruta del informe. El mensaje de
/// la excepción (en inglés y técnico) va solo al informe.
/// </summary>
public static class UnexpectedErrorNotice
{
    public const string Title = "Algo falló";

    /// <summary>Dónde quedan los informes, para cuando no se pudo escribir uno o no se sabe su ruta.</summary>
    public const string ReportsFolder = @"%LOCALAPPDATA%\Unicomp\fallos";

    public static string Describe(string? reportPath) =>
        "Unicomp sigue abierto con tu montaje. Si algo no se ve bien, deshaz el último paso con Ctrl+Z, o guarda y vuelve a "
        + "abrirlo. El informe del error quedó en "
        + (string.IsNullOrWhiteSpace(reportPath) ? ReportsFolder : reportPath) + ".";
}
