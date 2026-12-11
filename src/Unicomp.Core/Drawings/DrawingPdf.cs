// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Drawings;

/// <summary>
/// Salida de los planos: PDF vectorial (el escritor 1.4 de M1.4, a 1:1 en mm) con los grosores y trazos de ISO 128-20 (contorno 0,5;
/// fina 0,25; oculta de trazos 12d/3d; eje de trazo largo y punto 24d/3d/0,5d/3d; recuadro 0,7) y DXF R12 por capas.
/// </summary>
public static class DrawingPdf
{
    /// <summary>Alto de las mayúsculas de Helvetica respecto al cuerpo: el alto de letra de ISO 3098 es el de las mayúsculas.</summary>
    public const double CapHeight = 0.718;

    public static byte[] Write(IEnumerable<DrawingPage> pages, bool showErrors = false)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var pdf = new PdfWriter();
        foreach (var page in pages)
        {
            var (w, h) = page.Size;
            pdf.Page(w, h);
            Draw(pdf, page.Content, 0, 0, 0);
            if (showErrors) Draw(pdf, page.Errors, 0.85, 0.1, 0.1);
        }
        return pdf.ToBytes();
    }

    private static void Draw(PdfWriter pdf, Drawing2D d, double r, double g, double b)
    {
        foreach (var layer in new[] { Layer.Thin, Layer.Center, Layer.Hidden, Layer.Visible, Layer.Frame })
        {
            Style(pdf, layer, r, g, b);
            foreach (var p in d.Polylines.Where(p => p.Layer == layer && !p.Filled)) pdf.Path(p, default, false);
            foreach (var c in d.Circles.Where(c => c.Layer == layer)) pdf.Circle(c.X, c.Y, c.R);
        }
        pdf.Fill(r, g, b);
        foreach (var p in d.Polylines.Where(p => p.Filled)) pdf.Path(p, default, true);
        foreach (var t in d.Texts) pdf.Text(t.X, t.Y, t.Height / CapHeight, t.Value, t.Anchor, t.Angle, t.Bold, middle: true);
    }

    private static void Style(PdfWriter pdf, Layer layer, double r, double g, double b)
    {
        switch (layer)
        {
            case Layer.Visible: pdf.Stroke(r, g, b, 0.5); break;
            case Layer.Frame: pdf.Stroke(r, g, b, 0.7); break;
            case Layer.Hidden: pdf.Stroke(r, g, b, 0.25, [3, 0.75]); break;
            case Layer.Center: pdf.Stroke(r, g, b, 0.25, [6, 0.75, 0.125, 0.75]); break;
            default: pdf.Stroke(r, g, b, 0.25); break;
        }
    }

    public static string Dxf(DrawingPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return DxfWriter.Write(page.Content, "");
    }
}
