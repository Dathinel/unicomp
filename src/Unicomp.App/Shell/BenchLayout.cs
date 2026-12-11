// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Shell;

/// <summary>
/// El alto del banco sale de su proporción del alto de la ventana (<c>AppSettings.BenchShare</c>), así se adapta al
/// cambiar el tamaño; nunca baja de <see cref="MinHeight"/> ni deja al lienzo por debajo de <see cref="MinCenter"/>.
/// </summary>
internal static class BenchLayout
{
    public const double MinHeight = 120;
    public const double MinCenter = 240;
    public const double MinShare = 0.1;
    public const double MaxShare = 0.6;
    /// <summary>Soltar el separador con el banco más bajo que esto (arrastrado hasta abajo) lo cierra del todo.</summary>
    public const double CloseBelow = MinHeight / 2;

    /// <summary>
    /// Lo que queda tras soltar el separador a <paramref name="height"/>: cerrado del todo si se arrastró hasta abajo, con la
    /// proporción de antes para que al reabrir vuelva igual; si no, abierto con la proporción nueva.
    /// </summary>
    public static (bool Closed, double Share) AfterDrag(double height, double windowHeight, double previousShare) =>
        height < CloseBelow ? (true, Normalize(previousShare)) : (false, ShareOf(height, windowHeight));

    /// <summary><paramref name="others"/> es lo que miden las demás filas (barras, separador, estado).</summary>
    public static double Height(double share, double windowHeight, double others)
    {
        double wanted = Math.Round(Normalize(share) * windowHeight);
        return Math.Clamp(wanted, MinHeight, Math.Max(MinHeight, windowHeight - others - MinCenter));
    }

    public static double ShareOf(double height, double windowHeight) => Normalize(height / Math.Max(1, windowHeight));

    public static double Normalize(double share) => double.IsFinite(share) ? Math.Clamp(share, MinShare, MaxShare) : 0.25;
}
