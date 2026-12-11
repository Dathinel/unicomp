// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Views.Canvas.Logic;

/// <summary>
/// Encuadre del esquema sin WinUI: el zoom (píxeles por unidad de rejilla) y el desplazamiento que centran una caja de
/// rejilla en el visor. Nunca amplía más que el zoom de fábrica, así un circuito pequeño se centra sin crecer.
/// </summary>
public static class SchematicFit
{
    public const float DefaultZoom = 24;
    public const float MinZoom = 6;
    public const float MaxZoom = 120;

    /// <summary>Unidades de rejilla libres alrededor del circuito.</summary>
    public const float Margin = 2;

    /// <summary>Por debajo de este tamaño (píxeles) los números de pata y las tensiones en vivo no se pintan.</summary>
    public const double MinReadableText = 6;

    /// <summary>Píxeles de un texto que a zoom de fábrica mide <paramref name="size"/>: escala con el zoom como los símbolos y el SVG, así referencia, valor y rótulos guardan el sitio que les buscó el esquema.</summary>
    public static double TextSize(double size, float zoom) => size * zoom / DefaultZoom;

    public static (float Zoom, float PanX, float PanY) Compute(float minX, float minY, float maxX, float maxY, float width, float height)
    {
        float w = maxX - minX + 2 * Margin, h = maxY - minY + 2 * Margin;
        float zoom = Math.Clamp(MathF.Min(width / w, height / h), MinZoom, DefaultZoom);
        return (zoom, (width - (minX + maxX) * zoom) / 2, (height - (minY + maxY) * zoom) / 2);
    }

    /// <summary>Zoom por <paramref name="factor"/> (rueda, +/−, Ctrl+0) dejando quieto el punto del visor (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public static (float Zoom, float PanX, float PanY) ZoomAt(float zoom, float panX, float panY, float factor, float x, float y)
    {
        float next = Math.Clamp(zoom * factor, MinZoom, MaxZoom), k = next / zoom;
        return (next, x - (x - panX) * k, y - (y - panY) * k);
    }
}
