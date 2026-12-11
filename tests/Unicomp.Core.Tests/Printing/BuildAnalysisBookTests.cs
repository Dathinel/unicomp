// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Printing;

namespace Unicomp.Core.Tests.Printing;

/// <summary>Pruebas de libro de <see cref="BuildAnalysis"/> (diseno-cad.md §9): cifras sacadas a mano, con la cuenta en cada caso.</summary>
public class BuildAnalysisBookTests
{
    private static readonly PrinterSettings Printer = new();
    private const double Cell = 0.25;

    [Fact]
    public void Cube_on_its_face_needs_no_support()
    {
        var r = BuildAnalysis.Run(Box(0, 0, 0, 20, 20, 20), Vector3.UnitZ, Printer, cell: Cell);
        Assert.False(r.NeedsSupport);
        Assert.Equal(400, r.ContactArea, 0.5);            // 20·20 mm²
        Assert.Equal(20, r.Height, 1e-3);
        Assert.True(r.Stable);
        Assert.Empty(r.Islands);
        Assert.Equal(Facet.Bed, r.Facets[0]);             // los dos triángulos de la base (z = 0)
        Assert.Equal(Facet.Bed, r.Facets[1]);
        Assert.All(r.Facets.Skip(2), f => Assert.NotEqual(Facet.Bed, f));
    }

    [Fact]
    public void Cube_on_a_corner_barely_touches_and_tips_over()
    {
        // De punta, las tres caras de abajo quedan a 35,26° de la vertical (no piden soporte con 45°), pero apoya en un punto: se vuelca.
        var r = BuildAnalysis.Run(Box(0, 0, 0, 20, 20, 20), Vector3.Normalize(new Vector3(1, 1, 1)), Printer, cell: Cell);
        Assert.False(r.NeedsSupport);
        Assert.True(r.ContactArea < 5);
        Assert.False(r.Stable);
    }

    [Fact]
    public void T_profile_needs_the_overhang_columns_as_support()
    {
        var r = BuildAnalysis.Run(Tee(), Vector3.UnitZ, Printer, cell: Cell);
        Assert.True(r.NeedsSupport);
        Near(6000, r.SupportVolume);                    // (40·10 − 10·10)·20 mm³
        Near(300, r.OverhangArea);                      // (40 − 10)·10 mm²
    }

    [Fact]
    public void Pi_profile_spans_8_mm_as_a_bridge_or_needs_support()
    {
        var r = BuildAnalysis.Run(Pi(), Vector3.UnitZ, Printer, cell: Cell);
        Assert.False(r.NeedsSupport);
        var b = Assert.Single(r.Bridges);
        Assert.InRange(b.Span, 8 - 0.6, 8 + 0.6);       // luz de 8 mm entre pilares
        Assert.Equal(10, b.Z, 0.5);                     // cara de abajo de la losa
        Near(80, b.Area, 0.05);                         // 8·10 mm²
        // Con MaxBridge 6 no sale de puente; ShortOverhang 3 para que la regla del voladizo corto (5) no lo absorba.
        var r2 = BuildAnalysis.Run(Pi(), Vector3.UnitZ, Printer with { MaxBridge = 6 }, cell: Cell);
        Assert.True(r2.NeedsSupport);
        Near(800, r2.SupportVolume, 0.05);              // 8·10·10 mm³
    }

    [Fact]
    public void Ledge_shorter_than_short_overhang_needs_no_support()
    {
        var ok = BuildAnalysis.Run(Ledge(), Vector3.UnitZ, Printer, cell: Cell);
        Assert.False(ok.NeedsSupport);
        Assert.Equal(1, ok.ShortOverhangs);             // la repisa de 4 mm (< 5) sale sola
        var bad = BuildAnalysis.Run(Ledge(), Vector3.UnitZ, Printer with { ShortOverhang = 3 }, cell: Cell);
        Assert.True(bad.NeedsSupport);                  // 4 mm > 3: ya pide
    }

    [Fact]
    public void Ramp_facets_follow_the_overhang_angle()
    {
        // Cuña con la arista abajo, semiancho 10 y H = 10/tan α: la cara inclinada queda a α de la vertical.
        var flat = Prism([new(0, (float)(10 / Math.Tan(Math.PI / 6))), new(10, 0), new(20, (float)(10 / Math.Tan(Math.PI / 6)))], 0, 10);
        var steep = Prism([new(0, (float)(10 / Math.Tan(Math.PI / 3))), new(10, 0), new(20, (float)(10 / Math.Tan(Math.PI / 3)))], 0, 10);
        var low = BuildAnalysis.Run(flat, Vector3.UnitZ, Printer, cell: Cell);
        var high = BuildAnalysis.Run(steep, Vector3.UnitZ, Printer, cell: Cell);
        Assert.False(low.NeedsSupport);                 // 30° < 45°
        Assert.True(high.NeedsSupport);                 // 60° > 45°
        Assert.All(Slants(flat), i => Assert.Equal(Facet.Plain, low.Facets[i]));
        Assert.All(Slants(steep), i => Assert.Equal(Facet.Overhang, high.Facets[i]));
    }

    [Fact]
    public void V_hanging_from_a_wall_makes_an_island()
    {
        // V (caras a 30° de la vertical, no voladizo) colgada de la pared por un extremo: arista en z = 5, de y = 4 a 10.
        var v = Prism([new(10, 22.3205f), new(20, 5), new(30, 22.3205f)], 4, 10);
        var mesh = Join(Box(0, 0, 0, 40, 40, 2), Box(0, 10, 0, 40, 14, 30), v);
        var r = BuildAnalysis.Run(mesh, Vector3.UnitZ, Printer, cell: Cell);
        Assert.NotEmpty(r.Islands);                     // la arista es un mínimo local con material encima
    }

    [Fact]
    public void Small_horizontal_hole_is_short_but_a_big_one_needs_support()
    {
        // Agujero de 24 lados a lo largo de x: el techo está a menos de la mitad del diámetro de sus apoyos.
        var small = HoledBlock(10, 3, 20).Transformed(AlongX(20, 10));
        var r = BuildAnalysis.Run(small, Vector3.UnitZ, Printer, cell: Cell);
        Assert.False(r.NeedsSupport);
        Assert.True(r.ShortOverhangs >= 1, $"{r.ShortOverhangs}");   // el techo del Ø6 sale solo (2,1 mm < 5)
        var big = HoledBlock(15, 10, 30).Transformed(AlongX(30, 15));
        var r2 = BuildAnalysis.Run(big, Vector3.UnitZ, Printer, cell: Cell);
        Assert.True(r2.NeedsSupport);                   // el techo del Ø20 está a 7 mm de los apoyos
    }

    [Fact]
    public void T_rotated_90_degrees_with_up_gives_the_same_support()
    {
        var straight = BuildAnalysis.Run(Tee(), Vector3.UnitZ, Printer, cell: Cell);
        var rot = Matrix4x4.CreateRotationX(MathF.PI / 2);
        var turned = BuildAnalysis.Run(Tee().Transformed(rot), Vector3.Transform(Vector3.UnitZ, rot), Printer, cell: Cell);
        Near(straight.SupportVolume, turned.SupportVolume, 0.01);
        Near(straight.OverhangArea, turned.OverhangArea, 0.01);
    }

    [Fact]
    public void Support_cost_is_filled_columns_by_density_and_flow()
    {
        var r = BuildAnalysis.Run(Tee(), Vector3.UnitZ, Printer, cell: Cell);
        var (g, min) = r.SupportCost(1240, Printer);
        Near(1.86, g, 0.03);   // 6000 mm³ · 0,25 = 1,5 cm³ · 1,24 g/cm³
        Near(2.5, min, 0.03);  // 1500 mm³ / 10 mm³·s⁻¹ / 60
        Assert.Equal(r.SupportVolume * 0.25 / 1000 * 1.24, g, 9);   // V·0,25 cm³ · 1,24 g/cm³
        Assert.Equal(r.SupportVolume * 0.25 / 10 / 60, min, 9);     // V·0,25 mm³ / 10 mm³·s⁻¹ / 60
    }

    // «T»: columna de 10×20 centrada y sombrero de 40×5 encima (z de 20 a 25), extruida 10 mm en y.
    private static PartMesh Tee() => Prism([new(-20, 20), new(-5, 20), new(-5, 0), new(5, 0), new(5, 20), new(20, 20), new(20, 25), new(-20, 25)], 0, 10);

    // «Π»: pilares de 10×10 a 8 mm (x 0–10 y 18–28) y losa de 28×3 encima (z 10–13), extruida 10 mm en y.
    private static PartMesh Pi() => Prism([new(0, 0), new(10, 0), new(10, 10), new(18, 10), new(18, 0), new(28, 0), new(28, 13), new(0, 13)], 0, 10);

    // Bloque 20×10 con una repisa de 4×2 que sale del costado arriba (z de 8 a 10), extruido 10 mm en y.
    private static PartMesh Ledge() => Prism([new(0, 0), new(20, 0), new(20, 8), new(24, 8), new(24, 10), new(0, 10)], 0, 10);

    // Gira lo extruido en y para que quede a lo largo de x y apoya el bloque en z = 0.
    private static Matrix4x4 AlongX(double length, double s) =>
        Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation((float)length, 0, (float)s);

    private static void Near(double expected, double actual, double rel = 0.03) =>
        Assert.True(Math.Abs(actual - expected) <= rel * Math.Abs(expected), $"{actual} en vez de {expected} (±{rel:P0})");

    // Triángulos que miran abajo y de lado: las caras inclinadas de una cuña.
    private static IEnumerable<int> Slants(PartMesh m)
    {
        for (int t = 0; t < m.TriangleCount; t++)
        {
            Vector3 a = m.Vertex((int)m.Triangles[3 * t]), b = m.Vertex((int)m.Triangles[3 * t + 1]), c = m.Vertex((int)m.Triangles[3 * t + 2]);
            var n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            if (n.Z < -0.1f && MathF.Abs(n.X) > 0.1f) yield return t;
        }
    }

    private static PartMesh Box(double x0, double y0, double z0, double x1, double y1, double z1)
    {
        float[] v =
        [
            (float)x0, (float)y0, (float)z0, (float)x1, (float)y0, (float)z0, (float)x1, (float)y1, (float)z0, (float)x0, (float)y1, (float)z0,
            (float)x0, (float)y0, (float)z1, (float)x1, (float)y0, (float)z1, (float)x1, (float)y1, (float)z1, (float)x0, (float)y1, (float)z1,
        ];
        uint[] t = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        return new PartMesh(v, t);
    }

    private static PartMesh Join(params PartMesh[] meshes)
    {
        var soup = new List<float>();
        foreach (var m in meshes)
            for (int t = 0; t < m.TriangleCount; t++)
                for (int k = 0; k < 3; k++)
                {
                    var v = m.Vertex((int)m.Triangles[3 * t + k]);
                    soup.Add(v.X); soup.Add(v.Y); soup.Add(v.Z);
                }
        return PartMesh.FromSoup([.. soup]);
    }

    // Prisma de un polígono en el plano x-z (antihorario) extruido de y0 a y1.
    private static PartMesh Prism(IReadOnlyList<Vector2> profile, double y0, double y1)
    {
        var soup = new List<float>();
        int n = profile.Count;
        var cap = Triangulate(profile);
        for (int t = 0; t < cap.Count; t += 3)
        {
            Emit(P(cap[t], y0), P(cap[t + 1], y0), P(cap[t + 2], y0));
            Emit(P(cap[t], y1), P(cap[t + 2], y1), P(cap[t + 1], y1));
        }

        for (int e = 0; e < n; e++)
        {
            int a = e, b = (e + 1) % n;
            Emit(P(a, y0), P(b, y1), P(b, y0));
            Emit(P(a, y0), P(a, y1), P(b, y1));
        }

        return PartMesh.FromSoup([.. soup]);

        Vector3 P(int i, double y) => new(profile[i].X, (float)y, profile[i].Y);
        void Emit(Vector3 a, Vector3 b, Vector3 c)
        {
            soup.Add(a.X); soup.Add(a.Y); soup.Add(a.Z);
            soup.Add(b.X); soup.Add(b.Y); soup.Add(b.Z);
            soup.Add(c.X); soup.Add(c.Y); soup.Add(c.Z);
        }
    }

    // Bloque ±s en x-z con un agujero de n lados de radio r, extruido de 0 a length en y (con AlongX queda a lo largo de x).
    // Las tapas son anillos: el contorno del cuadrado se muestrea con los mismos ángulos del agujero, así cada trozo es un cuadrilátero.
    private static PartMesh HoledBlock(double s, double r, double length, int n = 24)
    {
        var soup = new List<float>();
        for (int k = 0; k < n; k++)
        {
            Vector2 b0 = OnSquare(k, s, n), b1 = OnSquare(k + 1, s, n), h0 = OnHole(k, r, n), h1 = OnHole(k + 1, r, n);
            Emit(P(b0, 0), P(b1, length), P(b1, 0));            // pared externa
            Emit(P(b0, 0), P(b0, length), P(b1, length));
            Emit(P(h0, 0), P(h1, 0), P(h1, length));            // tubo del agujero (normal hacia el eje)
            Emit(P(h0, 0), P(h1, length), P(h0, length));
            Emit(P(h0, length), P(h1, length), P(b1, length));  // tapa de arriba
            Emit(P(h0, length), P(b1, length), P(b0, length));
            Emit(P(h0, 0), P(b1, 0), P(h1, 0));                 // tapa de abajo
            Emit(P(h0, 0), P(b0, 0), P(b1, 0));
        }

        return PartMesh.FromSoup([.. soup]);

        Vector3 P(Vector2 v, double y) => new(v.X, (float)y, v.Y);
        static Vector2 OnHole(int k, double r, int n) => new((float)(r * Math.Cos(2 * Math.PI * k / n)), (float)(r * Math.Sin(2 * Math.PI * k / n)));
        static Vector2 OnSquare(int k, double s, int n)
        {
            double c = Math.Cos(2 * Math.PI * k / n), si = Math.Sin(2 * Math.PI * k / n), f = s / Math.Max(Math.Abs(c), Math.Abs(si));
            return new((float)(f * c), (float)(f * si));
        }

        void Emit(Vector3 a, Vector3 b, Vector3 c)
        {
            soup.Add(a.X); soup.Add(a.Y); soup.Add(a.Z);
            soup.Add(b.X); soup.Add(b.Y); soup.Add(b.Z);
            soup.Add(c.X); soup.Add(c.Y); soup.Add(c.Z);
        }
    }

    // Triangulación por orejas de un polígono simple antihorario (para las tapas de los perfiles cóncavos).
    private static List<int> Triangulate(IReadOnlyList<Vector2> poly)
    {
        var idx = new List<int>(Enumerable.Range(0, poly.Count));
        var tris = new List<int>();
        while (idx.Count > 3)
        {
            bool done = false;
            for (int i = 0; i < idx.Count && !done; i++)
            {
                int i0 = idx[(i + idx.Count - 1) % idx.Count], i1 = idx[i], i2 = idx[(i + 1) % idx.Count];
                Vector2 a = poly[i0], b = poly[i1], c = poly[i2];
                if ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) <= 1e-9) continue;
                if (idx.Any(j => j != i0 && j != i1 && j != i2 && Inside(poly[j], a, b, c))) continue;
                tris.Add(i0); tris.Add(i1); tris.Add(i2);
                idx.RemoveAt(i);
                done = true;
            }

            if (!done) throw new InvalidOperationException("Perfil no triangulable.");
        }

        tris.AddRange(idx);
        return tris;

        static bool Inside(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            double d1 = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            double d2 = (c.X - b.X) * (p.Y - b.Y) - (c.Y - b.Y) * (p.X - b.X);
            double d3 = (a.X - c.X) * (p.Y - c.Y) - (a.Y - c.Y) * (p.X - c.X);
            return d1 >= 0 && d2 >= 0 && d3 >= 0;
        }
    }
}
