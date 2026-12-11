// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unicomp.Core.Drawings;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

/// <summary>Planos NTC (ronda M3): hojas y cajetín (M3.1) y tolerancias y acabado (M3.5); las vistas, las cotas y el diálogo van en los otros archivos de esta clase.</summary>
public partial class DrawingTests
{
    private static string Ascii(byte[] pdf) => Encoding.Latin1.GetString(pdf);

    // ---------------- M3.1: formatos, recuadro, cajetín y símbolo ----------------

    [Theory]
    [InlineData(PaperSize.A4, 210, 297)]
    [InlineData(PaperSize.A3, 420, 297)]
    [InlineData(PaperSize.A2, 594, 420)]
    [InlineData(PaperSize.A1, 841, 594)]
    public void A_sheet_pdf_measures_what_iso_5457_says(PaperSize paper, double w, double h)
    {
        Assert.Equal((w, h), SheetFormat.Size(paper));
        var page = new DrawingPage { Paper = paper, Scale = 1, Content = SheetFormat.Border(paper) };
        string pdf = Ascii(DrawingPdf.Write([page]));
        var box = Regex.Match(pdf, @"/MediaBox \[0 0 ([\d.]+) ([\d.]+)\]");
        Assert.Equal(w * 72 / 25.4, double.Parse(box.Groups[1].Value, CultureInfo.InvariantCulture), 3);
        Assert.Equal(h * 72 / 25.4, double.Parse(box.Groups[2].Value, CultureInfo.InvariantCulture), 3);
        // A4 = 595,276 × 841,890 pt.
        if (paper == PaperSize.A4) Assert.Contains("/MediaBox [0 0 595.2756 841.8898]", pdf, StringComparison.Ordinal);
        // El recuadro: 20 mm a la izquierda (archivo) y 10 en los demás lados, con 0,7 mm.
        var frame = page.Content.Polylines.First(p => p.Layer == Layer.Frame && p.Closed);
        Assert.Equal(new Vertex(20, 10), frame.Vertices[0]);
        Assert.Equal(new Vertex(w - 10, h - 10), frame.Vertices[2]);
        Assert.Contains("1.9843 w", pdf, StringComparison.Ordinal);
        // Cuatro marcas de centrado y la retícula de zonas (A4: 4 × 6, A3: 8 × 6).
        Assert.Equal(4, page.Content.Polylines.Count(p => p.Layer == Layer.Frame && !p.Closed));
        var (across, down) = SheetFormat.Zones(paper);
        Assert.Equal(paper switch { PaperSize.A4 => (4, 6), PaperSize.A3 => (8, 6), PaperSize.A2 => (12, 8), _ => (16, 12) }, (across, down));
        Assert.Equal(2 * (across + down), page.Content.Texts.Count);
        // ISO 5457: los campos empiezan en las marcas de centrado (una división en w/2 y otra en h/2) y miden 50 mm salvo los de los extremos.
        var (xs, ys) = SheetFormat.Grid(paper);
        Assert.Contains(xs, x => Math.Abs(x - w / 2) < 1e-9);
        Assert.Contains(ys, y => Math.Abs(y - h / 2) < 1e-9);
        for (int i = 2; i < xs.Count - 1; i++) Assert.Equal(50, xs[i] - xs[i - 1], 9);
        for (int j = 2; j < ys.Count - 1; j++) Assert.Equal(50, ys[j - 1] - ys[j], 9);
        Assert.Contains(page.Content.Polylines, p => p.Layer == Layer.Thin && p.Vertices.Count == 2 && Math.Abs(p.Vertices[0].X - w / 2) < 1e-9 && Math.Abs(p.Vertices[1].X - w / 2) < 1e-9);
        Assert.DoesNotContain(page.Content.Texts, t => t.Value is "I" or "O");
    }

    [Fact]
    public void The_title_block_has_the_iso_7200_fields_180_mm_wide_at_the_bottom_right()
    {
        var data = new TitleBlockData { Title = "Muro largo", Number = "UC-P1", Author = "dlz", Scale = "1:2", Material = "MDF", Quantity = "2" };
        var d = TitleBlock.Draw(PaperSize.A3, data);
        var outer = d.Polylines.First(p => p.Layer == Layer.Visible && p.Closed && p.Vertices.Count == 4);
        Assert.Equal(TitleBlock.Width, outer.Vertices[1].X - outer.Vertices[0].X, 9);
        Assert.Equal(420 - 10, outer.Vertices[1].X, 9);
        Assert.Equal(10, outer.Vertices[0].Y, 9);
        var labels = d.Texts.Select(t => t.Value).ToHashSet();
        foreach (string l in new[] { "Propietario legal", "Número de identificación", "Título", "Tipo de documento", "Fecha de emisión", "Rev.", "Idioma", "Hoja", "Dibujó (alias)", "Aprobó", "Escala", "Proyección", "Material", "Cantidad", "Tolerancia general", "Acabado" })
            Assert.Contains(l, labels);
        Assert.All(TitleBlock.Cells(data), c => Assert.True(c.X + c.W <= TitleBlock.Width + 1e-9 && c.Y + c.H <= TitleBlock.Height + 1e-9));
        // El símbolo del primer diedro: tronco de cono con la base grande hacia las dos circunferencias, que van a la derecha.
        var cone = d.Polylines.Single(p => p.Layer == Layer.Visible && p.Closed && p.Vertices.Count == 4 && p != outer);
        var circles = d.Circles.Where(c => c.Layer == Layer.Visible).ToList();
        Assert.Equal(2, circles.Count);
        Assert.True(circles.All(c => c.X > cone.Vertices.Max(v => v.X)));
        double smallEnd = cone.Vertices[3].Y - cone.Vertices[0].Y, bigEnd = cone.Vertices[2].Y - cone.Vertices[1].Y;
        Assert.True(bigEnd > smallEnd && cone.Vertices[1].X > cone.Vertices[0].X);
    }

    [Fact]
    public void A_point_prints_its_coordinates_instead_of_overflowing_the_stack()
    {
        Assert.Equal("(1.5, -2)", new Pt(1.5, -2).ToString());
        Assert.Contains("P = (1.5, -2)", new Vertex(1.5, -2, 0.5).ToString(), StringComparison.Ordinal);
    }

    // ---------------- M3.5: tolerancias generales, ajustes y acabado ----------------

    [Theory]
    // ISO 2768-1, tabla 1.
    [InlineData('f', 2, 0.05)]
    [InlineData('f', 25, 0.1)]
    [InlineData('f', 500, 0.3)]
    [InlineData('m', 0.5, 0.1)]
    [InlineData('m', 3, 0.1)]
    [InlineData('m', 6, 0.1)]
    [InlineData('m', 6.01, 0.2)]
    [InlineData('m', 30, 0.2)]
    [InlineData('m', 120, 0.3)]
    [InlineData('m', 400, 0.5)]
    [InlineData('m', 1000, 0.8)]
    [InlineData('m', 2000, 1.2)]
    [InlineData('m', 4000, 2)]
    [InlineData('c', 4, 0.3)]
    [InlineData('c', 100, 0.8)]
    [InlineData('c', 3000, 4)]
    [InlineData('v', 5, 0.5)]
    [InlineData('v', 50, 1.5)]
    [InlineData('v', 300, 2.5)]
    public void General_linear_tolerances_follow_the_iso_2768_1_table(char cls, double size, double expected) =>
        Assert.Equal(expected, GeneralTolerance.LinearLimit(cls, size), 12);

    [Fact]
    public void General_tolerances_cover_radii_angles_and_the_holes_of_the_table()
    {
        Assert.True(double.IsNaN(GeneralTolerance.LinearLimit('v', 2)));
        Assert.True(double.IsNaN(GeneralTolerance.LinearLimit('f', 3000)));
        Assert.True(double.IsNaN(GeneralTolerance.LinearLimit('m', 0.3)));
        Assert.Equal(0.2, GeneralTolerance.RadiusLimit('m', 2));
        Assert.Equal(0.5, GeneralTolerance.RadiusLimit('m', 5));
        Assert.Equal(1, GeneralTolerance.RadiusLimit('f', 10));
        Assert.Equal(2, GeneralTolerance.RadiusLimit('v', 10));
        Assert.Equal(60, GeneralTolerance.AngleLimitMinutes('m', 8));
        Assert.Equal(30, GeneralTolerance.AngleLimitMinutes('m', 40));
        Assert.Equal(15, GeneralTolerance.AngleLimitMinutes('c', 300));
        Assert.Equal(20, GeneralTolerance.AngleLimitMinutes('v', 500));
        Assert.Equal('m', GeneralTolerance.ClassOf("ISO 2768-m"));
        Assert.Equal('f', GeneralTolerance.ClassOf("ISO 2768-fH"));
        Assert.Null(GeneralTolerance.ClassOf("ISO 2768-x"));
        // Ni otro prefijo ni otra segunda letra: una tolerancia mal escrita no se confirma.
        Assert.Equal('c', GeneralTolerance.ClassOf("c"));
        Assert.Null(GeneralTolerance.ClassOf("foo-mK"));
        Assert.Null(GeneralTolerance.ClassOf("DIN-f"));
        Assert.Null(GeneralTolerance.ClassOf("ISO 2768-mZ"));
        Assert.StartsWith("±0,1 (0,5–3)  ±0,1 (3–6)  ±0,2 (6–30)  ±0,3 (30–120)  ±0,5 (120–400)", GeneralTolerance.Summary('m'), StringComparison.Ordinal);
    }

    [Theory]
    // ISO 286-2: agujero H7 y ejes del 608 (Ø8 k6) y del alojamiento (Ø22 H7), y un g6.
    [InlineData("H7", 8, 0.015, 0)]
    [InlineData("k6", 8, 0.010, 0.001)]
    [InlineData("H7", 22, 0.021, 0)]
    [InlineData("g6", 25, -0.007, -0.020)]
    [InlineData("h6", 10, 0, -0.009)]
    [InlineData("f7", 30, -0.020, -0.041)]
    [InlineData("p6", 50, 0.042, 0.026)]
    [InlineData("js6", 18, 0.0055, -0.0055)]
    [InlineData("k8", 40, 0.039, 0)]
    [InlineData("H11", 100, 0.220, 0)]
    public void Fits_give_the_iso_286_deviations(string zone, double size, double upper, double lower)
    {
        var d = Fits.Deviations(zone, size)!.Value;
        Assert.Equal(upper, d.Upper, 9);
        Assert.Equal(lower, d.Lower, 9);
    }

    [Fact]
    public void A_fit_gives_its_clearance_and_formats_next_to_the_dimension()
    {
        // H7/k6 en Ø8: de transición (juego máx. 0,014, apriete máx. 0,010); H7/g6 en Ø25: con juego (0,007 a 0,041).
        var t = Fits.Fit("H7/k6", 8)!.Value;
        Assert.Equal(0.014, t.MaxClearance, 9);
        Assert.Equal(-0.010, t.MinClearance, 9);
        var g = Fits.Fit("H7/g6", 25)!.Value;
        Assert.Equal(0.041, g.MaxClearance, 9);
        Assert.Equal(0.007, g.MinClearance, 9);
        Assert.Null(Fits.Deviations("x7", 10));
        Assert.Null(Fits.Deviations("H7", 600));
        Assert.Equal("H7 (+0,015/0)", ToleranceText.Format("H7", 8));
        Assert.Equal("±0,1", ToleranceText.Format("±0.1", 20));
        Assert.Equal("+0,2/0", ToleranceText.Format("+0.2/0", 3));
        Assert.Equal("+0,1/-0,05", ToleranceText.Format("0,1/-0,05", 3));
        Assert.Equal("", ToleranceText.Format(null, 3));
        Assert.Throws<FormatException>(() => ToleranceText.Format("mucho", 3));
    }

    [Fact]
    public void The_surface_symbol_has_the_iso_1302_legs_and_the_removal_bar()
    {
        var plain = SheetFormat.SurfaceSymbol(0, 0, "Lijado", removal: false);
        var machined = SheetFormat.SurfaceSymbol(0, 0, "Ra 3,2", removal: true);
        Assert.Equal(plain.Polylines.Count + 1, machined.Polylines.Count);
        var legs = plain.Polylines.Take(2).ToList();
        // Las dos patas a 60° de la horizontal, la derecha más larga.
        foreach (var l in legs)
        {
            var (a, b) = (l.Vertices[0].P, l.Vertices[1].P);
            double ang = Math.Abs(Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI);
            Assert.Equal(60, ang > 90 ? 180 - ang : ang, 6);
        }
        Assert.Contains(machined.Texts, t => t.Value == "Ra 3,2");
    }
}
