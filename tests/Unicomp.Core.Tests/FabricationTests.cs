// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

/// <summary>Expresiones en T y Kerf, offset de kerf con arcos y cóncavos (M1.2), escritores y lectores SVG y DXF (M1.3, M1.5) y acomodo.</summary>
public class FabricationTests
{
    private static List<Vertex> Poly(params (double X, double Y)[] pts) => [.. pts.Select(p => new Vertex(p.X, p.Y))];

    [Fact]
    public void Expressions_follow_t_and_kerf()
    {
        var vars = new Dictionary<string, double> { ["T"] = 3, ["Kerf"] = 0.15 };
        Assert.Equal(3.1, Expr.Parse("T+0.1").Eval(vars), 12);
        Assert.Equal(58, Expr.Parse("(116 - 2*T)/2 + T").Eval(vars), 12);
        Assert.Equal(-2.85, Expr.Parse("-T + Kerf").Eval(vars), 12);
        Assert.Equal(1.5e-3, Expr.Parse("1.5e-3").Eval(vars), 12);
        Assert.True(Expr.Parse("12.5").IsConstant);
        Assert.Throws<FormatException>(() => Expr.Parse("T+"));
        Assert.Throws<FormatException>(() => Expr.Parse("(T"));
        Assert.Throws<KeyNotFoundException>(() => Expr.Parse("W").Eval(vars));
    }

    [Fact]
    public void A_profile_round_trips_in_montaje_json_with_numbers_and_expressions()
    {
        var a = new Assembly();
        a.Mechanics.Parts.Add(new MechPart("P1", "Ranura", PartKind.Sheet)
        {
            NominalThickness = 3, Thickness = "T+0.2",
            Profile = new SheetProfile { Paths = [new ProfilePath(Layer.Cut, true, [new(0, 0), new(Expr.Parse("10-T"), 0, 0.5), new(5, 5)])], Circles = [new ProfileCircle(Layer.Cut, 1, 1, Expr.Parse("T/2"))] },
        });
        string json = AssemblyJson.Write(a);
        Assert.Contains("\"10-T\"", json, StringComparison.Ordinal);
        var back = AssemblyJson.Read(json);
        Assert.Equal(json, AssemblyJson.Write(back));
        var d = back.Mechanics.Parts[0].Profile!.Evaluate(new Dictionary<string, double> { ["T"] = 3 });
        Assert.Equal(7, d.Polylines[0].Vertices[1].X, 12);
        Assert.Equal(0.5, d.Polylines[0].Vertices[1].Bulge, 12);
        Assert.Equal(1.5, d.Circles[0].R, 12);
        Assert.Throws<JsonException>(() => AssemblyJson.Read(json.Replace("\"10-T\"", "\"10-\"", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(0.075)]
    [InlineData(-0.075)]
    [InlineData(1.0)]
    public void Offset_of_a_rectangle_is_exact(double d)
    {
        var r = KerfOffset.Offset(Poly((0, 0), (40, 0), (40, 20), (0, 20)), d);
        Assert.Equal((40 + 2 * d) * (20 + 2 * d), Geometry2D.Area(r), 9);
        // Igual en sentido horario: hacia fuera sigue siendo hacia fuera.
        var cw = KerfOffset.Offset(Poly((0, 0), (0, 20), (40, 20), (40, 0)), d);
        Assert.Equal(-(40 + 2 * d) * (20 + 2 * d), Geometry2D.Area(cw), 9);
    }

    [Fact]
    public void Offset_of_a_concave_polygon_has_miter_corners()
    {
        // L de 30 × 30 con una muesca de 15 × 15: 5 esquinas salientes y 1 entrante → A + P·d + 4d².
        var l = Poly((0, 0), (30, 0), (30, 15), (15, 15), (15, 30), (0, 30));
        double a = Geometry2D.Area(l), d = 0.5;
        Assert.Equal(a + 120 * d + 4 * d * d, Geometry2D.Area(KerfOffset.Offset(l, d)), 9);
        Assert.Equal(a - 120 * d + 4 * d * d, Geometry2D.Area(KerfOffset.Offset(l, -d)), 9);
    }

    /// <summary>Rectángulo de 40 × 20 con esquinas redondeadas de radio 5 (rectas y arcos tangentes).</summary>
    private static List<Vertex> Rounded()
    {
        double b = Math.Tan(Math.PI / 8);
        return [new(5, 0), new(35, 0, b), new(40, 5), new(40, 15, b), new(35, 20), new(5, 20, b), new(0, 15), new(0, 5, b)];
    }

    [Theory]
    [InlineData(0.075)]
    [InlineData(-0.075)]
    [InlineData(2.0)]
    public void Offset_with_tangent_arcs_is_the_analytic_one(double d)
    {
        var r = Rounded();
        double a = 40 * 20 - (4 - Math.PI) * 25, p = 2 * 30 + 2 * 10 + 2 * Math.PI * 5;
        Assert.Equal(a, Geometry2D.Area(r), 9);
        Assert.Equal(a + p * d + Math.PI * d * d, Geometry2D.Area(KerfOffset.Offset(r, d)), 9);
    }

    [Fact]
    public void Offset_with_a_concave_arc_is_the_analytic_one()
    {
        // Rectángulo de 40 × 20 con una muesca semicircular de radio 5 en el borde de arriba (abultamiento −1: hacia dentro).
        var notch = new List<Vertex> { new(0, 0), new(40, 0), new(40, 20), new(25, 20, -1), new(15, 20), new(0, 20) };
        Assert.Equal(40 * 20 - Math.PI * 12.5, Geometry2D.Area(notch), 9);
        double d = 0.6, r = 5 - d;
        // Fuera: el rectángulo de 41,2 × 21,2 menos el disco de radio 4,4 por debajo de y = 20,6.
        double above = r * r * Math.Acos(d / r) - d * Math.Sqrt(r * r - d * d);
        Assert.Equal(41.2 * 21.2 - (Math.PI * r * r - above), Geometry2D.Area(KerfOffset.Offset(notch, d)), 9);
    }

    [Fact]
    public void Offset_with_an_outward_arc_matches_a_fine_polygon()
    {
        // La misma con el semicírculo hacia fuera (abultamiento 1).
        var bump = new List<Vertex> { new(0, 0), new(40, 0), new(40, 20), new(25, 20, 1), new(15, 20), new(0, 20) };
        Assert.Equal(40 * 20 + Math.PI * 12.5, Geometry2D.Area(bump), 9);
        double d = 0.6;
        var fine = Geometry2D.Flatten(new Polyline(Layer.Cut, bump, true), Math.PI / 4000);
        var reference = KerfOffset.Offset([.. fine.Select(q => new Vertex(q.X, q.Y))], d);
        // El polígono fino pone inglete donde la recta toca el arco; el arco desplazado ya cubre esa esquina (diferencia < 0,02 mm²).
        Assert.Equal(Geometry2D.Area(reference), Geometry2D.Area(KerfOffset.Offset(bump, d)), 0.02);
    }

    [Fact]
    public void Kerf_grows_outlines_and_shrinks_holes()
    {
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, Poly((0, 0), (50, 0), (50, 50), (0, 50)), true));
        d.Circles.Add(new Circle(Layer.Cut, 25, 25, 10));
        d.Polylines.Add(new Polyline(Layer.Cut, Poly((5, 5), (5, 15)), false));
        d.Polylines.Add(new Polyline(Layer.Engrave, Poly((1, 1), (2, 1), (2, 2)), true));
        var k = KerfOffset.Compensate(d, 0.2);
        Assert.Equal(50.2 * 50.2, Geometry2D.Area(k.Polylines[0].Vertices), 9);
        Assert.Equal(9.9, k.Circles[0].R, 12);
        Assert.Equal(d.Polylines[1], k.Polylines[1]);
        Assert.Equal(d.Polylines[2], k.Polylines[2]);
    }

    private static Drawing2D Sample()
    {
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, Rounded(), true));
        d.Circles.Add(new Circle(Layer.Cut, 20, 10, 3));
        d.Polylines.Add(new Polyline(Layer.Cut, [new Vertex(60, 0), new Vertex(80, 0, -0.4), new Vertex(80, 20), new Vertex(60, 20)], true));
        d.Polylines.Add(new Polyline(Layer.Fold, Poly((60, 10), (80, 10)), false));
        d.Texts.Add(new TextItem(Layer.Engrave, 20, 15, 2, "Frontón Ø12"));
        return d;
    }

    [Fact]
    public void Svg_writes_arcs_as_arcs_and_reads_back_the_same_pieces()
    {
        var d = Sample();
        string svg = LaserSvgWriter.Write(d, 100, 50, "prueba");
        Assert.Contains(" A 5,5 0 0 0 ", svg, StringComparison.Ordinal);
        Assert.Contains("stroke-dasharray", svg, StringComparison.Ordinal);
        var back = SheetImport.FromSvg(svg);
        Assert.Equal(2, back.Count);
        var rounded = back.Single(p => p.Holes == 1);
        Assert.Equal(40 * 20 - (4 - Math.PI) * 25 - Math.PI * 9, rounded.Area, 6);
        Assert.Equal((40, 20), (Math.Round(rounded.Width, 6), Math.Round(rounded.Height, 6)));
        var other = back.Single(p => p.Holes == 0);
        Assert.Equal(Math.Abs(Geometry2D.Area(d.Polylines[1].Vertices)), other.Area, 6);
        Assert.Contains(other.Drawing.Polylines, p => p.Layer == Layer.Fold);
    }

    [Fact]
    public void Dxf_reads_back_polylines_with_bulge_and_loose_lines_and_arcs()
    {
        var d = Sample();
        var back = SheetImport.FromDxf(DxfWriter.Write(d, "mm"));
        Assert.Equal(40 * 20 - (4 - Math.PI) * 25 - Math.PI * 9, back.Single(p => p.Holes == 1).Area, 6);
        // LINE y ARC sueltos (como los deja LibreCAD) se encadenan en un contorno: medio disco de radio 10.
        string loose = "  0\nSECTION\n  2\nENTITIES\n  0\nLINE\n  8\nCORTE\n 10\n-10\n 20\n0\n 11\n10\n 21\n0\n  0\nARC\n  8\nCORTE\n 10\n0\n 20\n0\n 40\n10\n 50\n0\n 51\n180\n  0\nENDSEC\n  0\nEOF\n";
        var half = Assert.Single(SheetImport.FromDxf(loose));
        Assert.Equal(Math.PI * 50, half.Area, 6);
    }

    [Fact]
    public void A_piece_bigger_than_the_sheet_cannot_be_nested()
    {
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, Poly((0, 0), (700, 0), (700, 10), (0, 10)), true));
        var ex = Assert.Throws<NestingException>(() => Nesting.Pack([new NestItem("Viga", d)], 590, 390, 3, 0));
        Assert.Equal("Viga", ex.Piece);
    }

    [Fact]
    public void A_big_piece_goes_to_the_pdf_as_tiles_with_overlap()
    {
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, Poly((0, 0), (500, 0), (500, 300), (0, 300)), true));
        byte[] pdf = TemplatePdf.Write("Prueba", [new NestItem("Tablero", d, "Tablero ×1")]);
        string text = System.Text.Encoding.Latin1.GetString(pdf);
        // 500 × 300 en un área útil de 277 × 176 con 10 mm de solape: 2 columnas por 2 filas.
        Assert.Equal(4, System.Text.RegularExpressions.Regex.Count(text, "/Type /Page /Parent"));
        Assert.Contains("mosaico fila 2/2, columna 2/2", text, StringComparison.Ordinal);
        Assert.Contains(" re W n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Sheet_mesh_is_closed_and_has_the_profile_volume()
    {
        var d = Sample();
        var mesh = MechanicsMesh.Extrude(d, 3, new System.Numerics.Vector4(1));
        // Volumen con signo por el teorema de la divergencia: área neta × espesor (en m³; los arcos van en tramos de 5°).
        double v = 0;
        for (int i = 0; i < mesh.Positions.Count; i += 3)
            v += System.Numerics.Vector3.Dot(mesh.Positions[i], System.Numerics.Vector3.Cross(mesh.Positions[i + 1], mesh.Positions[i + 2])) / 6;
        double expected = (40 * 20 - (4 - Math.PI) * 25 - Math.PI * 9 + Math.Abs(Geometry2D.Area(d.Polylines[1].Vertices))) * 3 * 1e-9;
        Assert.Equal(expected, v, 0.005 * expected);
    }
}
