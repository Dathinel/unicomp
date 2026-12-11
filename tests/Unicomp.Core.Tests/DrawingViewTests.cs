// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Cad;
using Unicomp.Core.Drawings;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using Unicomp.Core.Tests.Cad;

namespace Unicomp.Core.Tests;

public partial class DrawingTests
{
    internal static Assembly Guide(string file)
    {
        using var s = File.OpenRead(Path.Combine(Path.GetDirectoryName(MechanicsLibraryTests.BuildFile("x"))!, "..", "guias", file));
        return UnicompFile.Load(s);
    }

    private static readonly Lazy<Assembly> Station = new(() => Guide("estacion-mecanica.unicomp"));
    private static readonly Lazy<Assembly> Coins = new(() => Guide("monedas-mecanica.unicomp"));

    internal static DrawingContext Context(MechanicsModel m) => new()
    {
        Model = m, Materials = MechanicsLibraryTests.Materials(), Commercials = MechanicsLibraryTests.Commercials(), Today = "2026-11-15",
    };

    /// <summary>Placa de 40 × 30 × 6 con un agujero pasante Ø10 en (20, 15), como malla en mm.</summary>
    private static (float[] Positions, uint[] Triangles) Plate()
    {
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, [new Vertex(0, 0), new Vertex(40, 0), new Vertex(40, 30), new Vertex(0, 30)], true));
        d.Circles.Add(new Circle(Layer.Cut, 20, 15, 5));
        var tm = MechanicsMesh.Extrude(d, 6, default);
        var pos = new float[tm.Positions.Count * 3];
        for (int i = 0; i < tm.Positions.Count; i++) (pos[3 * i], pos[3 * i + 1], pos[3 * i + 2]) = (tm.Positions[i].X * 1000, tm.Positions[i].Y * 1000, tm.Positions[i].Z * 1000);
        return (pos, [.. tm.Indices]);
    }

    private static List<(Pt A, Pt B)> Lines(Drawing2D d, Layer layer) =>
        [.. d.Polylines.Where(p => p.Layer == layer && p.Vertices.Count == 2 && p.Vertices[0].Bulge == 0).Select(p => (p.Vertices[0].P, p.Vertices[1].P))];

    // ---------------- M3.3: vistas de mallas con ocultas ----------------

    [Fact]
    public void A_mesh_plate_with_a_hole_gives_the_right_edges_in_four_views()
    {
        var (pos, tri) = Plate();
        var axes = ViewAxes.Standard("z");
        var front = MeshHiddenLines.Project(pos, tri, axes["front"]);
        // De frente: el contorno y el agujero como circunferencia (no 72 tramos), nada oculto (el fondo del agujero cae sobre el frente).
        var hole = Assert.Single(front.Circles);
        Assert.Equal(Layer.Visible, hole.Layer);
        Assert.Equal(20, hole.X, 1);
        Assert.Equal(15, hole.Y, 1);
        Assert.Equal(5, hole.R, 1);
        Assert.Equal(4, Lines(front, Layer.Visible).Count);
        Assert.DoesNotContain(front.Polylines, p => p.Layer == Layer.Hidden);
        var (min, max) = front.Bounds();
        Assert.Equal(0, min.X, 2);
        Assert.Equal(40, max.X, 2);
        Assert.Equal(30, max.Y, 2);

        // Planta (debajo del alzado): 40 × 6 y el agujero en dos ocultas de 6 mm en x = 15 y 25.
        var top = MeshHiddenLines.Project(pos, tri, axes["top"]);
        var hidden = Lines(top, Layer.Hidden).OrderBy(l => l.A.X).ToList();
        Assert.Equal(2, hidden.Count);
        Assert.Equal(15, hidden[0].A.X, 1);
        Assert.Equal(25, hidden[1].A.X, 1);
        Assert.All(hidden, l => Assert.Equal(6, (l.B - l.A).Length, 1));
        Assert.Equal(4, Lines(top, Layer.Visible).Count);
        (min, max) = top.Bounds();
        Assert.Equal(40, max.X - min.X, 2);
        Assert.Equal(6, max.Y - min.Y, 2);

        // Lateral izquierda (a la derecha del alzado): 6 × 30 y las ocultas en y = 10 y 20.
        var left = MeshHiddenLines.Project(pos, tri, axes["left"]);
        var hl = Lines(left, Layer.Hidden).OrderBy(l => l.A.Y).ToList();
        Assert.Equal(2, hl.Count);
        Assert.Equal(10, hl[0].A.Y, 1);
        Assert.Equal(20, hl[1].A.Y, 1);
        (min, max) = left.Bounds();
        Assert.Equal(6, max.X - min.X, 2);
        Assert.Equal(30, max.Y - min.Y, 2);

        // Isométrica: sin ocultas, y el agujero se ve como elipse (no circunferencia).
        var iso = MeshHiddenLines.Project(pos, tri, axes["iso"], hidden: false);
        Assert.DoesNotContain(iso.Polylines, p => p.Layer == Layer.Hidden);
        Assert.Empty(iso.Circles);
        Assert.True(iso.Polylines.Count >= 9);
    }

    [Fact]
    public void An_l_shaped_part_is_not_mirrored_in_the_left_view_or_the_plan()
    {
        // Una L en el plano y-z (pie de 40 en z y 8 de alto; ala de 8 en z y 30 de alto) con 20 de ancho en x: de frente es un
        // rectángulo, así que solo la lateral y la planta dicen hacia dónde va el pie. Primer diedro: la lateral izquierda (mirada
        // desde −x, dibujada a la derecha) lleva el frente de la pieza (+z) a su derecha; la planta (mirada desde arriba, dibujada
        // debajo) lo lleva hacia abajo, lejos del alzado.
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, [new Vertex(0, 0), new Vertex(40, 0), new Vertex(40, 8), new Vertex(8, 8), new Vertex(8, 30), new Vertex(0, 30)], true));
        var tm = MechanicsMesh.Extrude(d, 20, default);
        var pos = new float[tm.Positions.Count * 3];
        // (x, y, z) del perfil extruido → (z, y, x): la L queda en y-z.
        for (int i = 0; i < tm.Positions.Count; i++) (pos[3 * i], pos[3 * i + 1], pos[3 * i + 2]) = (tm.Positions[i].Z * 1000, tm.Positions[i].Y * 1000, tm.Positions[i].X * 1000);
        uint[] tri = [.. tm.Indices];
        for (int i = 0; i < tri.Length; i += 3) (tri[i + 1], tri[i + 2]) = (tri[i + 2], tri[i + 1]);
        var axes = ViewAxes.Standard("z");

        var left = MeshHiddenLines.Project(pos, tri, axes["left"]);
        var (min, max) = left.Bounds();
        Assert.Equal((0, 0, 40, 30), (Math.Round(min.X, 3), Math.Round(min.Y, 3), Math.Round(max.X, 3), Math.Round(max.Y, 3)));
        var corners = left.Polylines.Where(p => p.Layer == Layer.Visible).SelectMany(p => p.Vertices).Select(v => v.P).ToList();
        // El pie llega a z = 40 a la derecha y solo hasta 8 de alto; el ala (30 de alto) se queda a la izquierda, en z ≤ 8.
        Assert.Contains(corners, p => Math.Abs(p.X - 40) < 0.05 && Math.Abs(p.Y - 8) < 0.05);
        Assert.DoesNotContain(corners, p => p.X > 8.05 && p.Y > 8.05);

        var top = MeshHiddenLines.Project(pos, tri, axes["top"]);
        (min, max) = top.Bounds();
        // En la planta el ancho (x) sigue al alzado y el fondo (z) baja: de −40 a 0 en y del papel.
        Assert.Equal((0, -40, 20, 0), (Math.Round(min.X, 3), Math.Round(min.Y, 3), Math.Round(max.X, 3), Math.Round(max.Y, 3)));
    }

    [Fact]
    public void A_coin_node_drawing_has_four_consistent_views_with_hidden_lines_inside_its_silhouette()
    {
        var m = Coins.Value.Mechanics;
        var node = m.Parts.First(p => p.Kind == PartKind.Imported && p.Group == "Estructura: nodos");
        var ctx = Context(m);
        var views = PartViews.Build(ctx, node, new DrawingSheet("H1", node.Id));
        Assert.Equal(["front", "iso", "left", "top"], views.Keys.Order(StringComparer.Ordinal));
        var mesh = m.MeshOf(node)!;
        var axes = ViewAxes.Standard("z");
        foreach (var (name, v) in views)
        {
            // La caja de lo dibujado es la de la malla proyectada.
            double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
            for (int i = 0; i < mesh.VertexCount; i++)
            {
                var q = mesh.Vertex(i);
                var (x, y, _) = axes[name].Project(new(q.X, q.Y, q.Z));
                (x0, x1, y0, y1) = (Math.Min(x0, x), Math.Max(x1, x), Math.Min(y0, y), Math.Max(y1, y));
            }
            var (min, max) = v.Lines.Bounds();
            Assert.Equal(x0, min.X, 0.2);
            Assert.Equal(x1, max.X, 0.2);
            Assert.Equal(y0, min.Y, 0.2);
            Assert.Equal(y1, max.Y, 0.2);
            Assert.True(v.Lines.Polylines.Count(p => p.Layer == Layer.Visible) + v.Lines.Circles.Count > 4, name);
        }
        // Alineadas como pide el primer diedro: el alzado y la planta comparten el ancho; el alzado y la lateral, el alto.
        Assert.Equal(views["front"].Lines.Bounds().Max.X - views["front"].Lines.Bounds().Min.X, views["top"].Lines.Bounds().Max.X - views["top"].Lines.Bounds().Min.X, 0.2);
        Assert.Equal(views["front"].Lines.Bounds().Max.Y - views["front"].Lines.Bounds().Min.Y, views["left"].Lines.Bounds().Max.Y - views["left"].Lines.Bounds().Min.Y, 0.2);
        Assert.DoesNotContain(views["iso"].Lines.Polylines, p => p.Layer == Layer.Hidden);
        Assert.Contains(views.Values, v => v.Lines.Polylines.Any(p => p.Layer == Layer.Hidden) || v.Lines.Circles.Any(c => c.Layer == Layer.Hidden));
    }

    // ---------------- M3.2: láminas y perfiles ----------------

    [Fact]
    public void A_station_wall_drawing_has_its_exact_profile_its_edge_views_and_its_dimensions()
    {
        var m = Station.Value.Mechanics;
        var wall = m.Parts.First(p => p.Kind == PartKind.Sheet && p.Name.StartsWith("Muro largo", StringComparison.Ordinal));
        var ctx = Context(m);
        var views = PartViews.Build(ctx, wall, new DrawingSheet("H1", wall.Id));
        var profile = wall.Profile!.Evaluate(StrengthChecks.Variables(m, wall));
        // De frente, el perfil exacto: los mismos contornos de corte (con sus arcos) y círculos.
        Assert.Equal(profile.Polylines.Count(p => p.Layer == Layer.Cut), views["front"].Lines.Polylines.Count(p => p.Layer == Layer.Visible));
        Assert.Equal(profile.Circles.Count(c => c.Layer == Layer.Cut), views["front"].Lines.Circles.Count);
        var (pmin, pmax) = profile.Bounds();
        var (tmin, tmax) = views["top"].Lines.Bounds();
        Assert.Equal(pmax.X - pmin.X, tmax.X - tmin.X, 0.05);
        Assert.Equal(StrengthChecks.RealThickness(m, wall), tmax.Y - tmin.Y, 0.05);
    }

    [Fact]
    public void A_stock_part_has_an_elevation_and_a_hatched_section()
    {
        var m = Station.Value.Mechanics;
        var mast = m.Parts.First(p => p.Kind == PartKind.Stock);
        var views = PartViews.Build(Context(m), mast, new DrawingSheet("H1", mast.Id));
        Assert.Equal(["front", "section"], views.Keys.Order(StringComparer.Ordinal));
        Assert.True(views["section"].Lines.Polylines.Count(p => p.Layer == Layer.Thin) > 5);
        Assert.Equal(2, views["section"].Lines.Circles.Count);
        var (min, max) = views["front"].Lines.Bounds();
        Assert.Equal(mast.Length + 6, max.X - min.X, 6);
    }

    // ---------------- C8.3: vistas exactas de una pieza modelada ----------------

    /// <summary>Placa modelada de 40 × 30 × 6 con un agujero Ø10 acotado en su boceto.</summary>
    internal static (DrawingContext Ctx, MechPart Part, string Sketch) ModeledPlate()
    {
        var b = new PartBuilder();
        string circle = "";
        string s = b.Sketch(d =>
        {
            d.Rect(0, 0, 40, 30);
            circle = d.Circle(20, 15, 5);
        });
        b.Part.Find(s)!.Sketch!.Constraints.Add(new SketchConstraint("K1", ConstraintKind.Diameter, [circle]) { Expr = "10" });
        b.Extrude(s, 6);
        var result = b.Ok();
        var m = new MechanicsModel();
        m.PartDefinitions.Add(b.Part);
        var part = new MechPart("M1", "Placa", PartKind.Modeled) { DefinitionId = b.Part.Id, MaterialId = "al-6061-t6" };
        m.Parts.Add(part);
        var ctx = new DrawingContext
        {
            Model = m, Materials = MechanicsLibraryTests.Materials(), Commercials = MechanicsLibraryTests.Commercials(), Kernel = Kernel.Occt, Modeled = _ => result,
        };
        return (ctx, part, s);
    }

    [OcctFact]
    public void A_modeled_part_uses_exact_hlr_views()
    {
        var (ctx, part, _) = ModeledPlate();
        var views = PartViews.Build(ctx, part, new DrawingSheet("H1", "M1"));
        var hole = Assert.Single(views["front"].Lines.Circles);
        Assert.Equal(5, hole.R, 9);
        Assert.Equal(20, hole.X, 9);
        var hidden = Lines(views["top"].Lines, Layer.Hidden).OrderBy(l => Math.Min(l.A.X, l.B.X)).ToList();
        Assert.Equal(2, hidden.Count);
        Assert.Equal(15, hidden[0].A.X, 6);
        Assert.Equal(25, hidden[1].A.X, 6);
        Assert.DoesNotContain(views["iso"].Lines.Polylines, p => p.Layer == Layer.Hidden);
    }
}
