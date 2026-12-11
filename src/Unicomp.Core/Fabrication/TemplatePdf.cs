// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Fabrication;

/// <summary>
/// Plantillas 1:1 para cortar a mano (diseno-mecanica.md §6, con el estilo de mecanica.py): A4 apaisado, línea continua negra = cortar,
/// azul a trazos = doblar, zona naranja = pegante y gris = referencia; nombre y cantidad de cada pieza, una regla de control de 100 mm y
/// el aviso «imprimir al 100 %» en cada hoja. Una pieza más grande que la hoja sale en mosaico con 10 mm de solape y marcas de unión.
/// </summary>
public static class TemplatePdf
{
    public const double PageWidth = 297, PageHeight = 210, Margin = 10, Header = 22, Overlap = 10;
    private const double PtMm = 25.4 / 72;

    /// <summary>Área útil para las piezas (como hojas_carton() de mecanica.py).</summary>
    public static (double Width, double Height) Usable => (PageWidth - 2 * Margin, PageHeight - Margin - Header - 2);

    public static byte[] Write(string title, IReadOnlyList<NestItem> pieces)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        var (uw, uh) = Usable;
        var fits = new List<NestItem>();
        var big = new List<NestItem>();
        foreach (var p in pieces)
        {
            var (min, max) = p.Drawing.Bounds();
            double w = max.X - min.X, h = max.Y - min.Y;
            (Math.Min(w, h) <= uw && Math.Max(w, h) + 5 <= uh || Math.Max(w, h) <= uw && Math.Min(w, h) + 5 <= uh ? fits : big).Add(p);
        }

        var sheets = Nesting.Pack([.. fits.Select(p => p with { MinWidth = 1.25 * p.Label.Length })], uw, uh, 6, 5);
        var tiles = big.SelectMany(Tiles).ToList();
        int total = sheets.Count + tiles.Count, page = 0;
        var pdf = new PdfWriter();
        foreach (var sheet in sheets)
        {
            Frame(pdf, title, ++page, total);
            foreach (var placed in sheet)
            {
                Draw(pdf, placed.Drawing, new Pt(Margin, Margin));
                pdf.Fill(0x8a / 255.0, 0x1c / 255.0, 0x1c / 255.0).Text(Margin + placed.LabelAt.X, Margin + placed.LabelAt.Y - 1 - 6 * PtMm * 0.75, 6 * PtMm, placed.Item.Label, bold: true);
            }
        }

        foreach (var (item, offset, row, col, rows, cols) in tiles)
        {
            Frame(pdf, title, ++page, total);
            pdf.Clip(Margin, Margin, uw, uh);
            Draw(pdf, item.Drawing, offset);
            pdf.Restore();
            pdf.Stroke(0, 0, 0, 0.2, [1, 1]).Rect(Margin, Margin, uw, uh, false);
            JoinMarks(pdf, uw, uh);
            pdf.Fill(0x8a / 255.0, 0x1c / 255.0, 0x1c / 255.0)
               .Text(Margin, Margin - 4, 6 * PtMm, $"{item.Label} – mosaico fila {row}/{rows}, columna {col}/{cols}: solape de {Overlap:0} mm, haga coincidir las cruces", bold: true);
        }

        return pdf.ToBytes();
    }

    /// <summary>Cada trozo de una pieza grande: el desplazamiento que la pone en la hoja y su fila y columna.</summary>
    private static IEnumerable<(NestItem Item, Pt Offset, int Row, int Col, int Rows, int Cols)> Tiles(NestItem item)
    {
        var (uw, uh) = Usable;
        var (min, max) = item.Drawing.Bounds();
        double stepX = uw - Overlap, stepY = uh - Overlap;
        int cols = Math.Max(1, (int)Math.Ceiling((max.X - min.X - Overlap) / stepX));
        int rows = Math.Max(1, (int)Math.Ceiling((max.Y - min.Y - Overlap) / stepY));
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                yield return (item, new Pt(Margin - min.X - c * stepX, Margin - min.Y - r * stepY), r + 1, c + 1, rows, cols);
    }

    private static void JoinMarks(PdfWriter pdf, double uw, double uh)
    {
        pdf.Stroke(0, 0, 0, 0.25);
        foreach (double x in new[] { Margin + Overlap / 2, Margin + uw - Overlap / 2 })
            foreach (double y in new[] { Margin + Overlap / 2, Margin + uh - Overlap / 2 })
            {
                pdf.Line(x - 3, y, x + 3, y);
                pdf.Line(x, y - 3, x, y + 3);
            }
    }

    /// <summary>Título, leyenda de líneas y regla de control de 100 mm (regla() de mecanica.py).</summary>
    private static void Frame(PdfWriter pdf, string title, int page, int total)
    {
        double top = PageHeight;
        pdf.Page(PageWidth, PageHeight);
        pdf.Fill(0, 0, 0).Text(Margin, top - 8, 9 * PtMm, $"{title} – plantillas 1:1 – hoja {page}/{total}", bold: true, middle: true);
        double y = top - 15;
        pdf.Stroke(0, 0, 0, 0.9 * PtMm).Line(Margin, y, Margin + 10, y);
        pdf.Fill(0, 0, 0).Text(Margin + 12, y, 6 * PtMm, "cortar", middle: true);
        FoldStyle(pdf).Line(Margin + 30, y, Margin + 40, y);
        pdf.Fill(0, 0, 0).Text(Margin + 42, y, 6 * PtMm, "doblar", middle: true);
        GlueFill(pdf).Rect(Margin + 60, y - 2, 10, 4, true);
        pdf.Fill(0, 0, 0).Text(Margin + 72, y, 6 * PtMm, "pegante", middle: true);
        ReferenceStyle(pdf).Line(Margin + 92, y, Margin + 102, y);
        pdf.Fill(0, 0, 0).Text(Margin + 104, y, 6 * PtMm, "trazo / referencia (no cortar)", middle: true);
        Ruler(pdf, PageWidth - Margin - 102, top - 14);
    }

    /// <summary>Regla de control: 100 mm con marcas cada mm (largas cada 10, medias cada 5) y los números en cm.</summary>
    public static void Ruler(PdfWriter pdf, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        pdf.Stroke(0, 0, 0, 1.0 * PtMm).Line(x, y, x + 100, y);
        for (int i = 0; i <= 100; i++)
        {
            double h = i % 10 == 0 ? 4 : i % 5 == 0 ? 2.5 : 1.2;
            pdf.Stroke(0, 0, 0, (i % 10 == 0 ? 0.8 : 0.5) * PtMm).Line(x + i, y, x + i, y + h);
            if (i % 10 == 0) pdf.Fill(0, 0, 0).Text(x + i, y + 4.6, 5 * PtMm, (i / 10).ToString(System.Globalization.CultureInfo.InvariantCulture), 0.5);
        }

        pdf.Fill(0, 0, 0).Text(x + 50, y - 1.5 - 5.5 * PtMm * 0.8, 5.5 * PtMm, "regla de control: debe medir 100 mm (si no, imprima al 100 % / «tamaño real»)", 0.5);
    }

    /// <summary>Una pieza con el estilo de dibujar_carton(): pegante debajo, luego corte, doblez, referencia y textos.</summary>
    public static void Draw(PdfWriter pdf, Drawing2D d, Pt offset)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        ArgumentNullException.ThrowIfNull(d);
        GlueFill(pdf);
        foreach (var p in d.Polylines.Where(p => p.Layer == Layer.Glue)) pdf.Path(p, offset, true);
        pdf.Stroke(0, 0, 0, 0.9 * PtMm);
        foreach (var p in d.Polylines.Where(p => p.Layer == Layer.Cut)) pdf.Path(p, offset, false);
        foreach (var c in d.Circles.Where(c => c.Layer == Layer.Cut)) pdf.Circle(c.X + offset.X, c.Y + offset.Y, c.R);
        FoldStyle(pdf);
        foreach (var p in d.Polylines.Where(p => p.Layer == Layer.Fold)) pdf.Path(p, offset, false);
        ReferenceStyle(pdf);
        foreach (var p in d.Polylines.Where(p => p.Layer is Layer.Reference or Layer.Engrave)) pdf.Path(p, offset, false);
        foreach (var c in d.Circles.Where(c => c.Layer is Layer.Reference or Layer.Engrave)) pdf.Circle(c.X + offset.X, c.Y + offset.Y, c.R);
        pdf.Fill(0.3, 0.3, 0.3);
        foreach (var t in d.Texts) pdf.Text(t.X + offset.X, t.Y + offset.Y, t.Height, t.Value, 0.5, t.Angle, middle: true);
    }

    private static PdfWriter FoldStyle(PdfWriter pdf) => pdf.Stroke(0x1f / 255.0, 0x5f / 255.0, 0xbf / 255.0, 0.9 * PtMm, [4.5 * PtMm, 2.7 * PtMm]);

    private static PdfWriter ReferenceStyle(PdfWriter pdf) => pdf.Stroke(0.55, 0.55, 0.55, 0.5 * PtMm);

    // #f5c26b al 45 % sobre blanco (lo que pinta mecanica.py con alpha 0.45).
    private static PdfWriter GlueFill(PdfWriter pdf) => pdf.Fill(250.5 / 255, 227.5 / 255, 188.4 / 255);
}
