// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.App.Services.Chaos;

/// <summary>
/// <c>--caos semilla minutos [--proyecto ruta|estacion]</c> (docs\caos.md): la semilla del <see cref="Random"/> que elige cada
/// paso, los minutos que dura y el proyecto de partida (una copia: <c>estacion</c> la arma de su guía con el sketch del entorno).
/// </summary>
public sealed record ChaosOptions(int Seed, double Minutes, string? Project)
{
    /// <summary>El proyecto que se arma de la guía de la estación en vez de abrirlo de un archivo.</summary>
    public const string Station = "estacion";

    /// <summary>Las opciones de <c>--caos</c>, o <c>null</c> si no está (sin error) o no vale (con el motivo en <paramref name="error"/>).</summary>
    public static ChaosOptions? Parse(IReadOnlyList<string> args, out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        error = null;
        int at = -1;
        for (int i = 0; i < args.Count; i++)
        {
            if (string.Equals(args[i], "--caos", StringComparison.OrdinalIgnoreCase)) at = i;
        }

        if (at < 0) return null;
        if (at + 2 >= args.Count
            || !int.TryParse(args[at + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seed)
            || !double.TryParse(args[at + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out double minutes)
            || !double.IsFinite(minutes) || minutes <= 0)
        {
            error = "--caos pide una semilla entera y los minutos (más de 0): --caos 7 10 [--proyecto ruta|estacion].";
            return null;
        }

        string? project = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (!string.Equals(args[i], "--proyecto", StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                error = "--proyecto pide una ruta (.unicomp o .unicompdir) o «estacion».";
                return null;
            }

            project = args[i + 1];
        }

        return new ChaosOptions(seed, minutes, project);
    }
}
