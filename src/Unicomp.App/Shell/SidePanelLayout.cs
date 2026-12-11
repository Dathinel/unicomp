// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Shell;

/// <summary>
/// Anchos del catálogo y del panel derecho para un ancho de ventana (diseno.md §2): con ventana estrecha cede primero
/// el catálogo (hasta <see cref="MinCatalog"/>) y luego el panel derecho (hasta <see cref="MinRightPanel"/>); si aun así
/// no caben, se oculta el panel derecho y después el catálogo. El lienzo conserva siempre <see cref="MinCenter"/>.
/// Mismo patrón que el <c>SidePanelLayout</c> de Rodaje, con las cifras de Unicomp. Sin WinUI, para probarlo.
/// </summary>
internal static class SidePanelLayout
{
    public const double MinCenter = 480;
    public const double MinCatalog = 200;
    public const double MinRightPanel = 240;
    public const double Splitter = 4;

    /// <summary>Anchos pedidos (0 = plegado por la persona) → anchos a aplicar (0 = oculto).</summary>
    public static (double Catalog, double RightPanel) Fit(double width, double catalog, double rightPanel)
    {
        catalog = catalog <= 0 ? 0 : Math.Max(MinCatalog, catalog);
        rightPanel = rightPanel <= 0 ? 0 : Math.Max(MinRightPanel, rightPanel);
        if (rightPanel > 0 && width < MinCenter + Splitter + MinRightPanel + (catalog > 0 ? Splitter + MinCatalog : 0))
        {
            rightPanel = 0;
        }

        if (catalog > 0 && width < MinCenter + Splitter + MinCatalog)
        {
            catalog = 0;
        }

        double room = width - MinCenter - (catalog > 0 ? Splitter : 0) - (rightPanel > 0 ? Splitter : 0);
        double excess = Math.Max(0, catalog + rightPanel - room);
        double cut = catalog > 0 ? Math.Min(excess, catalog - MinCatalog) : 0;
        catalog -= cut;
        excess -= cut;
        if (rightPanel > 0 && excess > 0)
        {
            rightPanel = Math.Max(MinRightPanel, rightPanel - excess);
        }

        return (catalog, rightPanel);
    }
}
