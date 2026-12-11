// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml.Media;
using Unicomp.Core.Mechanics.Fem;

namespace Unicomp.App.Theme;

/// <summary>
/// La leyenda del mapa de esfuerzos: la misma escala azul–cian–verde–amarillo–rojo que pinta el 3D (<see cref="FemRun.Ramp"/>). Es una
/// escala de datos, no un color del tema: no cambia con el tema claro u oscuro.
/// </summary>
internal static class FemRamp
{
    public static LinearGradientBrush Brush()
    {
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 0) };
        for (int i = 0; i <= 4; i++)
        {
            var c = FemRun.Ramp(i / 4.0);
            brush.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, (byte)(c.X * 255), (byte)(c.Y * 255), (byte)(c.Z * 255)), Offset = i / 4.0 });
        }

        return brush;
    }
}
