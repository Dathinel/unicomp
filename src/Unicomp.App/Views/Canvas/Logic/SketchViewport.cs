// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Views.Canvas.Logic;

/// <summary>Píxeles ↔ mm del lienzo de boceto: zoom en px/mm, origen del boceto en <c>Pan</c> y la y del boceto hacia arriba.</summary>
public sealed class SketchViewport
{
    public const double MinZoom = 0.05;
    public const double MaxZoom = 400;

    public double Zoom { get; private set; } = 4;
    public double PanX { get; private set; } = 200;
    public double PanY { get; private set; } = 200;

    public (double X, double Y) ToPx(double x, double y) => (PanX + x * Zoom, PanY - y * Zoom);

    public (double X, double Y) ToMm(double px, double py) => ((px - PanX) / Zoom, (PanY - py) / Zoom);

    public void Pan(double dx, double dy) => (PanX, PanY) = (PanX + dx, PanY + dy);

    /// <summary>Zoom por <paramref name="factor"/> dejando quieto el punto bajo (px, py).</summary>
    public void ZoomAt(double px, double py, double factor)
    {
        var (x, y) = ToMm(px, py);
        Zoom = Math.Clamp(Zoom * factor, MinZoom, MaxZoom);
        PanX = px - x * Zoom;
        PanY = py + y * Zoom;
    }

    /// <summary>Encuadra la caja con un 15 % de margen; sin nada, el origen al centro a 4 px/mm.</summary>
    public void Fit((double MinX, double MinY, double MaxX, double MaxY)? box, double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        if (box is not { } b)
        {
            Zoom = 4;
            (PanX, PanY) = (width / 2, height / 2);
            return;
        }
        double w = Math.Max(b.MaxX - b.MinX, 1), h = Math.Max(b.MaxY - b.MinY, 1);
        Zoom = Math.Clamp(Math.Min(width / (w * 1.3), height / (h * 1.3)), MinZoom, MaxZoom);
        PanX = width / 2 - (b.MinX + b.MaxX) / 2 * Zoom;
        PanY = height / 2 + (b.MinY + b.MaxY) / 2 * Zoom;
    }

    /// <summary>Paso de la rejilla en mm (1, 2 o 5 por potencia de diez) para que las líneas queden a 16 px o más.</summary>
    public double GridStep()
    {
        double step = Math.Pow(10, Math.Floor(Math.Log10(16 / Zoom)));
        foreach (double k in (double[])[1, 2, 5, 10])
            if (step * k * Zoom >= 16) return step * k;
        return step * 10;
    }
}
