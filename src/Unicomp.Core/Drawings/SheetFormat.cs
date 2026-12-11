// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Drawings;

/// <summary>Trazos sueltos sobre un <see cref="Drawing2D"/>.</summary>
internal static class Pen
{
    public static void Line(Drawing2D d, Layer layer, double x1, double y1, double x2, double y2) =>
        d.Polylines.Add(new Polyline(layer, [new Vertex(x1, y1), new Vertex(x2, y2)], false));

    public static void Rect(Drawing2D d, Layer layer, double x, double y, double w, double h) =>
        d.Polylines.Add(new Polyline(layer, [new Vertex(x, y), new Vertex(x + w, y), new Vertex(x + w, y + h), new Vertex(x, y + h)], true));

    public static void Text(Drawing2D d, Layer layer, double x, double y, double h, string text, double anchor = 0, double angle = 0, bool bold = false) =>
        d.Texts.Add(new TextItem(layer, x, y, h, text, angle) { Anchor = anchor, Bold = bold });

    /// <summary>Punta de flecha cerrada y rellena (ISO 129-1: 15°, largo 3 mm en el papel) con la punta en (x, y) mirando hacia (ux, uy).</summary>
    public static void Arrow(Drawing2D d, double x, double y, double ux, double uy, double length = 3)
    {
        double w = length * Math.Tan(Math.PI / 12);
        double bx = x - ux * length, by = y - uy * length;
        d.Polylines.Add(new Polyline(Layer.Thin, [new Vertex(x, y), new Vertex(bx - uy * w, by + ux * w), new Vertex(bx + uy * w, by - ux * w)], true) { Filled = true });
    }
}

/// <summary>
/// Hoja de plano según ISO 5457 (NTC 1687): tamaño recortado de la serie A, recuadro de 0,7 mm a 20 mm del borde de archivo (izquierda)
/// y a 10 mm de los demás, marcas de centrado, retícula de referencia por zonas (números de izquierda a derecha y letras de arriba abajo,
/// sin I ni O) y el cajetín de ISO 7200 abajo a la derecha.
/// </summary>
public static class SheetFormat
{
    public const double FilingMargin = 20, Margin = 10, FrameWidth = 0.7;

    /// <summary>Ancho × alto recortados en mm (A4 vertical; A3–A1 horizontales).</summary>
    public static (double Width, double Height) Size(PaperSize paper) => paper switch
    {
        PaperSize.A4 => (210, 297),
        PaperSize.A3 => (420, 297),
        PaperSize.A2 => (594, 420),
        _ => (841, 594),
    };

    /// <summary>El recuadro de dibujo: abajo a la izquierda, ancho y alto.</summary>
    public static (double X, double Y, double W, double H) Frame(PaperSize paper)
    {
        var (w, h) = Size(paper);
        return (FilingMargin, Margin, w - FilingMargin - Margin, h - 2 * Margin);
    }

    /// <summary>Zonas de la retícula a lo ancho y a lo alto (ISO 5457: A4 4 × 6, A3 8 × 6, A2 12 × 8, A1 16 × 12).</summary>
    public static (int Across, int Down) Zones(PaperSize paper)
    {
        var (xs, ys) = Grid(paper);
        return (xs.Count - 1, ys.Count - 1);
    }

    /// <summary>
    /// Los bordes de los campos de la retícula, de izquierda a derecha y de arriba abajo, con los del recuadro en los extremos: ISO 5457
    /// los hace de 50 mm a partir de las marcas de centrado (una división cae en cada marca), así que los de los extremos son parciales.
    /// Un resto de menos de 20 mm se une al campo de al lado (así salen los de la norma: A1 16 × 12).
    /// </summary>
    public static (List<double> X, List<double> Y) Grid(PaperSize paper)
    {
        var (w, h) = Size(paper);
        var (fx, fy, fw, fh) = Frame(paper);
        static List<double> Fields(double center, double from, double to)
        {
            var cuts = new List<double> { from };
            double first = center - Math.Floor((center - from) / 50) * 50;
            for (double c = first; c < to - 1e-9; c += 50)
                if (c - from >= 20 && to - c >= 20) cuts.Add(c);
            cuts.Add(to);
            return cuts;
        }
        var ys = Fields(h / 2, fy, fy + fh);
        ys.Reverse();
        return (Fields(w / 2, fx, fx + fw), ys);
    }

    public static string Name(PaperSize paper) => paper.ToString();

    /// <summary>Recuadro, marcas de centrado y retícula.</summary>
    public static Drawing2D Border(PaperSize paper)
    {
        var d = new Drawing2D();
        var (w, h) = Size(paper);
        var (fx, fy, fw, fh) = Frame(paper);
        Pen.Rect(d, Layer.Frame, fx, fy, fw, fh);
        // Marcas de centrado: del borde recortado a 5 mm dentro del recuadro, en el centro de cada lado.
        // La de abajo no entra en el cajetín (en A4 cae encima de él).
        Pen.Line(d, Layer.Frame, w / 2, 0, w / 2, w / 2 >= fx + fw - TitleBlock.Width ? fy : fy + 5);
        Pen.Line(d, Layer.Frame, w / 2, h, w / 2, fy + fh - 5);
        Pen.Line(d, Layer.Frame, 0, h / 2, fx + 5, h / 2);
        Pen.Line(d, Layer.Frame, w, h / 2, fx + fw - 5, h / 2);
        // Retícula: divisiones finas de 5 mm hacia fuera del recuadro y el rótulo de cada zona en el margen.
        var (xs, ys) = Grid(paper);
        for (int i = 0; i + 1 < xs.Count; i++)
        {
            if (i > 0)
            {
                Pen.Line(d, Layer.Thin, xs[i], fy, xs[i], fy - 5);
                Pen.Line(d, Layer.Thin, xs[i], fy + fh, xs[i], fy + fh + 5);
            }
            string n = (i + 1).ToString(CultureInfo.InvariantCulture);
            double cx = (xs[i] + xs[i + 1]) / 2;
            Pen.Text(d, Layer.Thin, cx, fy / 2, 3.5, n, 0.5);
            Pen.Text(d, Layer.Thin, cx, fy + fh + Margin / 2, 3.5, n, 0.5);
        }
        for (int j = 0; j + 1 < ys.Count; j++)
        {
            if (j > 0)
            {
                Pen.Line(d, Layer.Thin, fx, ys[j], fx - 5, ys[j]);
                Pen.Line(d, Layer.Thin, fx + fw, ys[j], fx + fw + 5, ys[j]);
            }
            string letter = ZoneLetter(j);
            double cy = (ys[j] + ys[j + 1]) / 2;
            Pen.Text(d, Layer.Thin, fx - 5, cy, 3.5, letter, 0.5);
            Pen.Text(d, Layer.Thin, fx + fw + Margin / 2, cy, 3.5, letter, 0.5);
        }
        return d;
    }

    /// <summary>A, B, C… sin I ni O (se confunden con 1 y 0).</summary>
    public static string ZoneLetter(int index)
    {
        const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        return Letters[index % Letters.Length].ToString();
    }

    /// <summary>
    /// Símbolo del primer diedro (ISO 5456-2, método E; NTC 1777): el tronco de cono de perfil a la izquierda, con su base grande hacia las
    /// circunferencias, y su vista de frente a la derecha. <paramref name="h"/> es el alto de letra (3,5 mm): d = h, D = 2h.
    /// </summary>
    public static Drawing2D FirstAngleSymbol(double cx, double cy, double h = 3.5)
    {
        var d = new Drawing2D();
        double small = h, big = 2 * h, length = 2 * h, gap = 1.5 * h;
        double total = length + gap + big, x0 = cx - total / 2;
        d.Polylines.Add(new Polyline(Layer.Visible, [new Vertex(x0, cy - small / 2), new Vertex(x0 + length, cy - big / 2), new Vertex(x0 + length, cy + big / 2), new Vertex(x0, cy + small / 2)], true));
        double ccx = x0 + length + gap + big / 2;
        d.Circles.Add(new Circle(Layer.Visible, ccx, cy, big / 2));
        d.Circles.Add(new Circle(Layer.Visible, ccx, cy, small / 2));
        Pen.Line(d, Layer.Center, x0 - 1.5, cy, ccx + big / 2 + 1.5, cy);
        Pen.Line(d, Layer.Center, ccx, cy - big / 2 - 1.5, ccx, cy + big / 2 + 1.5);
        return d;
    }

    /// <summary>
    /// Símbolo gráfico de textura superficial (ISO 1302, ahora ISO 21920-1): la V a 60° con la barra de «se exige arrancar material» si
    /// <paramref name="removal"/>, y el texto sobre la prolongación (Ra y el proceso). El vértice va en (x, y).
    /// </summary>
    public static Drawing2D SurfaceSymbol(double x, double y, string text, bool removal, double h = 3.5)
    {
        var d = new Drawing2D();
        double h1 = 1.4 * h, h2 = 3 * h, k = 1 / Math.Tan(Math.PI / 3);
        double lx = x - h1 * k, rx = x + h2 * k;
        Pen.Line(d, Layer.Thin, lx, y + h1, x, y);
        Pen.Line(d, Layer.Thin, x, y, rx, y + h2);
        if (removal) Pen.Line(d, Layer.Thin, lx, y + h1, x + h1 * k, y + h1);
        double width = Math.Max(8, PdfWriter.Width(text) * h / 0.718 + 2);
        Pen.Line(d, Layer.Thin, rx, y + h2, rx + width, y + h2);
        Pen.Text(d, Layer.Thin, rx + 1, y + h2 + h * 0.75, h * 0.7, text);
        return d;
    }
}

/// <summary>Lo que se escribe en cada casilla del cajetín, ya formateado.</summary>
public sealed record TitleBlockData
{
    public string Title { get; init; } = "";
    public string Number { get; init; } = "";
    public string Revision { get; init; } = "";
    public string Date { get; init; } = "";
    public string Language { get; init; } = "es";
    public string Sheet { get; init; } = "1/1";
    public string DocumentType { get; init; } = "Plano de pieza";
    public string Owner { get; init; } = "";
    public string Status { get; init; } = "";
    public string Scale { get; init; } = "1:1";
    public string Author { get; init; } = "";
    public string Checked { get; init; } = "";
    public string Approved { get; init; } = "";
    public string Material { get; init; } = "";
    public string Thickness { get; init; } = "";
    public string Process { get; init; } = "";
    public string Mass { get; init; } = "";
    public string Quantity { get; init; } = "";
    public string Finish { get; init; } = "";
    public string Tolerance { get; init; } = "";
    public string Units { get; init; } = "mm";
}

/// <summary>
/// Cajetín de ISO 7200 (NTC 1914) de 180 mm de ancho, abajo a la derecha del recuadro: los campos obligatorios de la norma (propietario
/// legal, número de identificación, título, tipo de documento, fecha de emisión, revisión, idioma, hoja, creador y aprobación) y encima
/// una franja con lo que pide un taller (material, espesor, proceso, masa, cantidad, acabado, tolerancia general y unidades).
/// </summary>
public static class TitleBlock
{
    public const double Width = 180, Height = 54, Row = 8;

    /// <summary>Las casillas: x, y (desde la esquina inferior izquierda del cajetín), ancho, alto, rótulo y valor.</summary>
    public static IReadOnlyList<(double X, double Y, double W, double H, string Label, string Value, double TextHeight)> Cells(TitleBlockData f)
    {
        ArgumentNullException.ThrowIfNull(f);
        return
        [
            // Fila 0: identificación.
            (0, 0, 15, 8, "Rev.", f.Revision, 2.5),
            (15, 0, 30, 8, "Fecha de emisión", f.Date, 2.5),
            (45, 0, 12, 8, "Idioma", f.Language, 2.5),
            (57, 0, 18, 8, "Hoja", f.Sheet, 2.5),
            (75, 0, 105, 8, "Número de identificación", f.Number, 3.5),
            // Fila 1: título y tipo.
            (0, 8, 135, 14, "Título", f.Title, 5),
            (135, 8, 45, 14, "Tipo de documento", f.DocumentType, 2.5),
            // Filas 2 y 3: responsables, escala y el símbolo de proyección (que ocupa las dos).
            (0, 22, 90, 8, "Propietario legal", f.Owner, 2.5),
            (90, 22, 45, 8, "Estado", f.Status, 2.5),
            (135, 22, 20, 8, "Escala", f.Scale, 3.5),
            (155, 22, 25, 16, "Proyección", "", 2.5),
            (0, 30, 52, 8, "Dibujó (alias)", f.Author, 2.5),
            (52, 30, 51, 8, "Revisó", f.Checked, 2.5),
            (103, 30, 52, 8, "Aprobó", f.Approved, 2.5),
            // Filas 4 y 5: datos de fabricación.
            (0, 38, 70, 8, "Material", f.Material, 2.5),
            (70, 38, 25, 8, "Espesor", f.Thickness, 2.5),
            (95, 38, 40, 8, "Proceso", f.Process, 2.5),
            (135, 38, 25, 8, "Masa", f.Mass, 2.5),
            (160, 38, 20, 8, "Cantidad", f.Quantity, 2.5),
            (0, 46, 70, 8, "Acabado", f.Finish, 2.5),
            (70, 46, 70, 8, "Tolerancia general", f.Tolerance, 2.5),
            (140, 46, 40, 8, "Unidades", f.Units, 2.5),
        ];
    }

    /// <summary>El cajetín con su esquina inferior derecha en la del recuadro.</summary>
    public static Drawing2D Draw(PaperSize paper, TitleBlockData f)
    {
        var (fx, fy, fw, _) = SheetFormat.Frame(paper);
        double x0 = fx + fw - Width, y0 = fy;
        var d = new Drawing2D();
        Pen.Rect(d, Layer.Visible, x0, y0, Width, Height);
        foreach (var (x, y, w, h, label, value, th) in Cells(f))
        {
            Pen.Rect(d, Layer.Thin, x0 + x, y0 + y, w, h);
            Pen.Text(d, Layer.Thin, x0 + x + 1, y0 + y + h - 1.6, 1.8, label);
            if (value.Length > 0) Pen.Text(d, Layer.Thin, x0 + x + 1.5, y0 + y + Math.Min(h / 2 - 1, th * 0.9), th, Fit(value, w - 3, th), bold: label == "Título" || label == "Número de identificación");
        }
        d.Add(SheetFormat.FirstAngleSymbol(x0 + 155 + 12.5, y0 + 22 + 7));
        return d;
    }

    /// <summary>Recorta con «…» lo que no cabe en el ancho de la casilla.</summary>
    internal static string Fit(string text, double width, double h)
    {
        double body = h / 0.718;
        if (PdfWriter.Width(text) * body <= width) return text;
        while (text.Length > 1 && PdfWriter.Width(text + "…") * body > width) text = text[..^1];
        return text + "…";
    }
}
