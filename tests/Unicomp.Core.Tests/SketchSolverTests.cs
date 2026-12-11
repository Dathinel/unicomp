// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Cad;

namespace Unicomp.Core.Tests;

/// <summary>Bocetos armados a mano para probar el resolvedor sin interfaz.</summary>
internal sealed class SketchBuilder
{
    public Sketch Sketch { get; } = new();

    public string Point(double x, double y, string? owner = null)
    {
        string id = Sketch.NewId("P");
        Sketch.Entities.Add(new SketchEntity(id, SketchEntityKind.Point) { X = x, Y = y, Owner = owner });
        return id;
    }

    public string Line(double ax, double ay, double bx, double by)
    {
        string id = Sketch.NewId("L");
        Sketch.Entities.Add(new SketchEntity(id, SketchEntityKind.Line));
        string a = Point(ax, ay, id), b = Point(bx, by, id);
        Replace(id, e => e with { A = a, B = b });
        return id;
    }

    public string Circle(double cx, double cy, double r, bool construction = false)
    {
        string id = Sketch.NewId("C");
        Sketch.Entities.Add(new SketchEntity(id, SketchEntityKind.Circle) { Radius = r, Construction = construction });
        string c = Point(cx, cy, id);
        Replace(id, e => e with { A = c });
        return id;
    }

    public string Arc(double cx, double cy, double sx, double sy, double ex, double ey)
    {
        string id = Sketch.NewId("A");
        Sketch.Entities.Add(new SketchEntity(id, SketchEntityKind.Arc));
        string c = Point(cx, cy, id), s = Point(sx, sy, id), e = Point(ex, ey, id);
        Replace(id, x => x with { A = c, B = s, C = e });
        return id;
    }

    public string C(ConstraintKind kind, params string[] refs) => Add(new SketchConstraint(Sketch.NewId("K"), kind, refs));

    public string Dim(ConstraintKind kind, string expr, params string[] refs) =>
        Add(new SketchConstraint(Sketch.NewId("K"), kind, refs) { Expr = expr, Name = Sketch.NewDimensionName() });

    public string Fix(string point)
    {
        var p = E(point);
        return Add(new SketchConstraint(Sketch.NewId("K"), ConstraintKind.Fixed, [point]) { X = p.X, Y = p.Y });
    }

    public SketchEntity E(string id) => Sketch.Find(id)!;

    public string A(string line) => E(line).A!;

    public string B(string line) => E(line).B!;

    public (double X, double Y) P(string id) => (E(id).X, E(id).Y);

    public double Length(string line)
    {
        var (a, b) = (P(A(line)), P(B(line)));
        return Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
    }

    private string Add(SketchConstraint c)
    {
        Sketch.Constraints.Add(c);
        return c.Id;
    }

    private void Replace(string id, Func<SketchEntity, SketchEntity> f)
    {
        int i = Sketch.Entities.FindIndex(e => e.Id == id);
        Sketch.Entities[i] = f(Sketch.Entities[i]);
    }

    /// <summary>Polilínea cerrada con coincidencias en los vértices; devuelve sus líneas.</summary>
    public string[] Polygon(params (double X, double Y)[] v)
    {
        var lines = new string[v.Length];
        for (int k = 0; k < v.Length; k++) lines[k] = Line(v[k].X, v[k].Y, v[(k + 1) % v.Length].X, v[(k + 1) % v.Length].Y);
        for (int k = 0; k < v.Length; k++) C(ConstraintKind.Coincident, B(lines[k]), A(lines[(k + 1) % v.Length]));
        return lines;
    }

    public SolveResult Solve(Func<string, Quantity?>? vars = null, params SketchDrag[] drags) => SketchSolver.Solve(Sketch, vars, drags);
}

/// <summary>diseno-cad.md §3.3 y C1.2–C1.3: casos de libro del resolvedor, grados de libertad, conflictos y rendimiento.</summary>
public sealed class SketchSolverTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const double Eps = 1e-7;

    [Fact]
    public void Free_line_has_four_degrees_of_freedom()
    {
        var b = new SketchBuilder();
        b.Line(0, 0, 10, 0);
        var r = b.Solve();
        Assert.True(r.Converged);
        Assert.Equal(4, r.Dof);
        Assert.Equal(EntityState.UnderConstrained, r.StateOf("L1"));
    }

    [Fact]
    public void Rectangle_with_width_height_and_fixed_corner_is_fully_defined()
    {
        var b = new SketchBuilder();
        var l = b.Polygon((0, 0), (37, 1), (39, 22), (-2, 19));
        b.C(ConstraintKind.Horizontal, l[0]);
        b.C(ConstraintKind.Horizontal, l[2]);
        b.C(ConstraintKind.Vertical, l[1]);
        b.C(ConstraintKind.Vertical, l[3]);
        var under = b.Solve();
        Assert.Equal(4, under.Dof);
        b.Dim(ConstraintKind.Distance, "40", l[0]);
        b.Dim(ConstraintKind.Distance, "20", l[1]);
        b.Fix(b.A(l[0]));
        var r = b.Solve();
        Assert.True(r.Converged);
        Assert.Equal(0, r.Dof);
        Assert.True(r.FullyConstrained);
        Assert.Empty(r.Problems);
        Assert.Equal(40, b.Length(l[0]), 9);
        Assert.Equal(20, b.Length(l[1]), 9);
        Assert.Equal(40, b.Length(l[2]), 9);
        Assert.All(l, id => Assert.Equal(EntityState.FullyConstrained, r.StateOf(id)));
    }

    [Fact]
    public void Triangle_with_three_sides_and_a_fourth_redundant_dimension()
    {
        var b = new SketchBuilder();
        var l = b.Polygon((0, 0), (30, 2), (8, 25));
        b.Dim(ConstraintKind.Distance, "30", l[0]);
        b.Dim(ConstraintKind.Distance, "40", l[1]);
        b.Dim(ConstraintKind.Distance, "50", l[2]);
        b.Fix(b.A(l[0]));
        b.C(ConstraintKind.Horizontal, l[0]);
        var ok = b.Solve();
        Assert.True(ok.Converged);
        Assert.Equal(0, ok.Dof);
        Assert.Empty(ok.Problems);
        // 3-4-5: el ángulo entre la base y el lado de 40 es recto; una cuarta cota de 90° sobra.
        string angle = b.C(ConstraintKind.Perpendicular, l[0], l[1]);
        var r = b.Solve();
        Assert.True(r.Converged);
        var problem = Assert.Single(r.Problems);
        Assert.False(problem.Contradictory);
        Assert.Contains(angle, problem.Constraints);
        Assert.Contains("sobran", problem.Message, StringComparison.Ordinal);
        Assert.InRange(problem.Constraints.Count, 2, 4);
        Assert.Contains(EntityState.OverConstrained, l.Select(r.StateOf));
    }

    [Fact]
    public void Impossible_triangle_is_contradictory_and_restores_the_geometry()
    {
        var b = new SketchBuilder();
        var l = b.Polygon((0, 0), (10, 0), (5, 8));
        var before = b.Sketch.Entities.ToList();
        b.Dim(ConstraintKind.Distance, "10", l[0]);
        b.Dim(ConstraintKind.Distance, "1", l[1]);
        b.Dim(ConstraintKind.Distance, "1", l[2]);
        var r = b.Solve();
        Assert.False(r.Converged);
        Assert.NotEmpty(r.Problems);
        Assert.True(r.Problems[0].Contradictory);
        Assert.Contains("contradicen", r.Summary + r.Problems[0].Message, StringComparison.Ordinal);
        Assert.Equal(before, b.Sketch.Entities);
    }

    [Fact]
    public void Regular_hexagon_inscribed_in_a_circle()
    {
        var b = new SketchBuilder();
        var pts = Enumerable.Range(0, 6).Select(k => (X: 20 * Math.Cos(k * Math.PI / 3) + (k % 2) * 1.5, Y: 20 * Math.Sin(k * Math.PI / 3) - (k % 3) * 1.2)).ToArray();
        var l = b.Polygon(pts);
        string circle = b.Circle(0.5, -0.3, 19, construction: true);
        foreach (var line in l) b.C(ConstraintKind.PointOnCurve, b.A(line), circle);
        for (int k = 1; k < 6; k++) b.C(ConstraintKind.Equal, l[0], l[k]);
        b.Fix(b.E(circle).A!);
        b.Dim(ConstraintKind.Radius, "25", circle);
        b.C(ConstraintKind.Horizontal, l[0]);
        var r = b.Solve();
        Assert.True(r.Converged);
        Assert.Equal(0, r.Dof);
        Assert.Empty(r.Problems);
        // En un hexágono regular el lado es igual al radio.
        Assert.All(l, line => Assert.Equal(25, b.Length(line), 7));
    }

    [Fact]
    public void Four_bar_linkage_keeps_lengths_when_the_crank_is_dragged()
    {
        var b = new SketchBuilder();
        string ground = b.Line(0, 0, 60, 0);
        string crank = b.Line(0, 0, 10, 18);
        string coupler = b.Line(10, 18, 55, 40);
        string rocker = b.Line(55, 40, 60, 0);
        b.C(ConstraintKind.Coincident, b.A(ground), b.A(crank));
        b.C(ConstraintKind.Coincident, b.B(crank), b.A(coupler));
        b.C(ConstraintKind.Coincident, b.B(coupler), b.A(rocker));
        b.C(ConstraintKind.Coincident, b.B(rocker), b.B(ground));
        b.Fix(b.A(ground));
        b.Fix(b.B(ground));
        b.Dim(ConstraintKind.Distance, "20", crank);
        b.Dim(ConstraintKind.Distance, "50", coupler);
        b.Dim(ConstraintKind.Distance, "40", rocker);
        var r = b.Solve();
        Assert.True(r.Converged);
        Assert.Equal(1, r.Dof);
        for (int step = 0; step < 12; step++)
        {
            double angle = Math.PI / 2 + step * 0.08;
            var drag = b.Solve(null, new SketchDrag(b.B(crank), 20 * Math.Cos(angle), 20 * Math.Sin(angle)));
            Assert.True(drag.Converged, $"paso {step}");
            Assert.Equal(20, b.Length(crank), 7);
            Assert.Equal(50, b.Length(coupler), 7);
            Assert.Equal(40, b.Length(rocker), 7);
            Assert.Equal(0, b.P(b.A(ground)).X, 9);
            Assert.Equal(0, b.P(b.A(ground)).Y, 9);
            // La manivela sigue al ratón: cede lo mínimo.
            var (x, y) = b.P(b.B(crank));
            Assert.Equal(angle, Math.Atan2(y, x), 3);
        }
    }

    [Fact]
    public void Slot_with_tangent_arcs_is_fully_defined()
    {
        var b = new SketchBuilder();
        // Ranura a mano, algo torcida: arcos alrededor de (0,0) y (40,0) con radio 6.
        string arc1 = b.Arc(0, 0, 0.5, 6.2, -0.3, -5.8);
        string arc2 = b.Arc(41, 0.4, 40.5, -6, 40.2, 6.1);
        string top = b.Line(40.2, 6.1, 0.5, 6.2);
        string bottom = b.Line(-0.3, -5.8, 40.5, -6);
        b.C(ConstraintKind.Coincident, b.E(arc1).C!, b.A(bottom));
        b.C(ConstraintKind.Coincident, b.B(bottom), b.E(arc2).B!);
        b.C(ConstraintKind.Coincident, b.E(arc2).C!, b.A(top));
        b.C(ConstraintKind.Coincident, b.B(top), b.E(arc1).B!);
        b.C(ConstraintKind.Tangent, top, arc1);
        b.C(ConstraintKind.Tangent, bottom, arc1);
        b.C(ConstraintKind.Tangent, top, arc2);
        b.C(ConstraintKind.Tangent, bottom, arc2);
        b.C(ConstraintKind.Equal, arc1, arc2);
        var free = b.Solve();
        Assert.True(free.Converged);
        Assert.Equal(5, free.Dof);
        b.Fix(b.E(arc1).A!);
        b.C(ConstraintKind.Horizontal, top);
        b.Dim(ConstraintKind.Distance, "40", b.E(arc1).A!, b.E(arc2).A!);
        b.Dim(ConstraintKind.Radius, "6", arc1);
        var r = b.Solve();
        Assert.True(r.Converged);
        Assert.Equal(0, r.Dof);
        Assert.Empty(r.Problems);
        Assert.Equal(40, b.Length(top), 7);
        Assert.Equal(6, b.Sketch.RadiusOf(b.E(arc2)), 7);
        Assert.Equal(12, Math.Abs(b.P(b.A(top)).Y - b.P(b.A(bottom)).Y), 7);
    }

    [Fact]
    public void Every_constraint_kind_is_satisfied()
    {
        var b = new SketchBuilder();
        string l1 = b.Line(0, 0, 30, 3), l2 = b.Line(5, 10, 30, 14), l3 = b.Line(2, 20, 4, 40);
        string circle = b.Circle(60, 10, 8), arc = b.Arc(60, 40, 70, 40, 60, 50);
        string p = b.Point(15, 25), q = b.Point(18, -9), m = b.Point(10, 4);
        b.Fix(b.A(l1));
        b.C(ConstraintKind.Horizontal, l1);
        b.C(ConstraintKind.Parallel, l1, l2);
        b.C(ConstraintKind.Perpendicular, l1, l3);
        b.C(ConstraintKind.Equal, l1, l2);
        b.C(ConstraintKind.Tangent, l2, circle);
        b.C(ConstraintKind.Concentric, circle, arc);
        b.C(ConstraintKind.Symmetric, p, q, l1);
        b.C(ConstraintKind.Midpoint, m, l2);
        b.C(ConstraintKind.PointOnCurve, b.A(l3), arc);
        b.Dim(ConstraintKind.Distance, "35", l1);
        b.Dim(ConstraintKind.Diameter, "16", circle);
        b.Dim(ConstraintKind.Radius, "12", arc);
        b.Dim(ConstraintKind.Distance, "10", l2, l1);
        var r = b.Solve();
        Assert.True(r.Converged, r.Summary);
        Assert.Empty(r.Errors);
        Assert.Empty(r.Problems);
        Assert.Equal(35, b.Length(l2), 7);
        Assert.Equal(b.P(b.A(l1)).Y, b.P(b.B(l1)).Y, 9);
        Assert.Equal(8, b.E(circle).Radius, 9);
        Assert.Equal(12, b.Sketch.RadiusOf(b.E(arc)), 7);
        Assert.Equal(b.P(b.E(circle).A!), b.P(b.E(arc).A!));
        // Simétricos respecto a la horizontal y = 0: misma x y y opuesta.
        Assert.Equal(b.P(p).X, b.P(q).X, 7);
        Assert.Equal(-b.P(p).Y, b.P(q).Y, 7);
        var (ax, ay) = b.P(b.A(l2));
        var (bx, by) = b.P(b.B(l2));
        Assert.Equal((ax + bx) / 2, b.P(m).X, 7);
        Assert.Equal((ay + by) / 2, b.P(m).Y, 7);
        foreach (var dim in b.Sketch.Constraints.Where(c => c.IsDimension))
            Assert.Equal(r.Values[dim.Id] * (dim.Kind == ConstraintKind.Angle ? 180 / Math.PI : 1), r.Measured[dim.Id], 6);
    }

    [Fact]
    public void Angle_dimension_and_reference_dimension()
    {
        var b = new SketchBuilder();
        string l1 = b.Line(0, 0, 20, 0), l2 = b.Line(0, 0, 10, 12);
        b.C(ConstraintKind.Coincident, b.A(l1), b.A(l2));
        b.Fix(b.A(l1));
        b.C(ConstraintKind.Horizontal, l1);
        string angle = b.Dim(ConstraintKind.Angle, "30", l1, l2);
        b.Sketch.Constraints.Add(new SketchConstraint("R1", ConstraintKind.Distance, [l2]) { Reference = true, Expr = "0" });
        var r = b.Solve();
        Assert.True(r.Converged);
        Assert.Equal(30, r.Measured[angle], 7);
        var (x, y) = b.P(b.B(l2));
        Assert.Equal(30, Math.Atan2(y, x) * 180 / Math.PI, 7);
        // La cota de referencia mide y no conduce: la longitud de l2 sigue libre.
        Assert.Equal(b.Length(l2), r.Measured["R1"], 9);
        Assert.Equal(2, r.Dof);
    }

    [Fact]
    public void Dimensions_use_expressions_with_global_variables()
    {
        var b = new SketchBuilder();
        string l = b.Line(0, 0, 10, 0);
        b.Fix(b.A(l));
        b.C(ConstraintKind.Horizontal, l);
        string d1 = b.Dim(ConstraintKind.Distance, "espesor*2 + kerf", l);
        var vars = VariableTable.Evaluate([("espesor", "3", "mm"), ("kerf", "0.2 mm", "mm")]);
        var r = b.Solve(vars.Lookup);
        Assert.True(r.Converged);
        Assert.Equal(6.2, b.Length(l), 9);
        Assert.Equal(6.2, r.Values[d1], 12);
        // Otra cota puede usar la primera por su nombre.
        string l2 = b.Line(0, 5, 10, 5);
        b.Dim(ConstraintKind.Distance, "D1 / 2", l2);
        b.Solve(vars.Lookup);
        Assert.Equal(3.1, b.Length(l2), 9);
        // Un ángulo en una cota de longitud es un error con el motivo.
        b.Dim(ConstraintKind.Distance, "30 deg", b.Line(0, 9, 4, 9));
        var bad = b.Solve(vars.Lookup);
        Assert.Contains(bad.Errors.Values, e => e.Contains("longitud", StringComparison.Ordinal));
    }

    [Fact]
    public void Chain_of_100_links_solves_and_keeps_one_degree_per_link()
    {
        var b = new SketchBuilder();
        string? prev = null;
        var links = new List<string>();
        for (int k = 0; k < 100; k++)
        {
            string l = b.Line(k * 5, Math.Sin(k) * 2, (k + 1) * 5 + 0.3, Math.Sin(k + 1) * 2);
            if (prev is not null) b.C(ConstraintKind.Coincident, b.B(prev), b.A(l));
            b.Dim(ConstraintKind.Distance, "5", l);
            links.Add(l);
            prev = l;
        }
        b.Fix(b.A(links[0]));
        var r = b.Solve();
        Assert.True(r.Converged);
        Assert.Equal(100, r.Dof);
        Assert.All(links, l => Assert.Equal(5, b.Length(l), 8));
    }

    [Fact]
    public void Two_hundred_entities_solve_in_under_50_ms()
    {
        var b = Big(out int entities);
        Assert.True(entities >= 200, $"{entities} entidades");
        SketchSolver.Solve(b.Sketch.Clone());
        // Lo mejor de cinco, desde el boceto dibujado a mano (sin resolver): el ruido de la máquina no cuenta.
        double best = double.MaxValue, analysis = double.MaxValue, drag = double.MaxValue;
        SolveResult? r = null;
        for (int k = 0; k < 5; k++)
        {
            var copy = b.Sketch.Clone();
            var watch = Stopwatch.StartNew();
            r = SketchSolver.Solve(copy);
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            watch.Restart();
            SketchSolver.Solve(copy);
            analysis = Math.Min(analysis, watch.Elapsed.TotalMilliseconds);
            // Arrastrar una esquina totalmente definida: el resolvedor la devuelve a su sitio sin analizar.
            var corner = copy.Entities.First(e => e.Kind == SketchEntityKind.Line).A!;
            var p = copy.Find(corner)!;
            watch.Restart();
            SketchSolver.Solve(copy, null, [new SketchDrag(corner, p.X + 3, p.Y + 2)], analyze: false);
            drag = Math.Min(drag, watch.Elapsed.TotalMilliseconds);
        }
        output.WriteLine($"{entities} entidades, {b.Sketch.Constraints.Count} restricciones: resolver {best:0.0} ms, volver a analizar {analysis:0.0} ms, arrastre {drag:0.0} ms");
        Assert.True(r!.Converged, r.Summary);
        Assert.Empty(r.Problems);
        Assert.Equal(0, r.Dof);
        Assert.True(best < 50, $"{best:0.0} ms");
        Assert.True(drag < 50, $"arrastre {drag:0.0} ms");
    }

    /// <summary>Placa con 25 ranuras y 25 rectángulos totalmente acotados, encadenados por cotas a un origen fijo: más de 200 entidades en una componente.</summary>
    internal static SketchBuilder Big(out int entities)
    {
        var b = new SketchBuilder();
        string origin = b.Point(0, 0);
        b.Fix(origin);
        for (int k = 0; k < 25; k++)
        {
            double x = k * 30;
            var l = b.Polygon((x + 0.4, 0.3), (x + 20.5, -0.2), (x + 19.7, 10.4), (x - 0.3, 9.6));
            b.C(ConstraintKind.Horizontal, l[0]);
            b.C(ConstraintKind.Horizontal, l[2]);
            b.C(ConstraintKind.Vertical, l[1]);
            b.C(ConstraintKind.Vertical, l[3]);
            b.Dim(ConstraintKind.Distance, "20", l[0]);
            b.Dim(ConstraintKind.Distance, "10", l[1]);
            b.Dim(ConstraintKind.HorizontalDistance, (k * 30).ToString(System.Globalization.CultureInfo.InvariantCulture), origin, b.A(l[0]));
            b.Dim(ConstraintKind.VerticalDistance, "0", origin, b.A(l[0]));

            string arc1 = b.Arc(x + 3, 30, x + 3, 33, x + 3, 27);
            string arc2 = b.Arc(x + 17, 30, x + 17, 27, x + 17, 33);
            string top = b.Line(x + 17, 33, x + 3, 33);
            string bottom = b.Line(x + 3, 27, x + 17, 27);
            b.C(ConstraintKind.Coincident, b.E(arc1).C!, b.A(bottom));
            b.C(ConstraintKind.Coincident, b.B(bottom), b.E(arc2).B!);
            b.C(ConstraintKind.Coincident, b.E(arc2).C!, b.A(top));
            b.C(ConstraintKind.Coincident, b.B(top), b.E(arc1).B!);
            b.C(ConstraintKind.Tangent, top, arc1);
            b.C(ConstraintKind.Tangent, bottom, arc1);
            b.C(ConstraintKind.Tangent, top, arc2);
            b.C(ConstraintKind.Tangent, bottom, arc2);
            b.C(ConstraintKind.Equal, arc1, arc2);
            b.C(ConstraintKind.Horizontal, top);
            b.Dim(ConstraintKind.Radius, "3", arc1);
            b.Dim(ConstraintKind.Distance, "14", b.E(arc1).A!, b.E(arc2).A!);
            b.Dim(ConstraintKind.HorizontalDistance, (k * 30 + 3).ToString(System.Globalization.CultureInfo.InvariantCulture), origin, b.E(arc1).A!);
            b.Dim(ConstraintKind.VerticalDistance, "30", origin, b.E(arc1).A!);
        }
        // Como en SolidWorks, cuentan las curvas y los puntos sueltos, no los extremos.
        entities = b.Sketch.Entities.Count(e => e.Owner is null);
        return b;
    }

    [Fact]
    public void Thousand_random_sketches_never_give_nan_or_throw()
    {
        var rng = new Random(1234);
        var kinds = Enum.GetValues<ConstraintKind>();
        for (int n = 0; n < 1000; n++)
        {
            var b = new SketchBuilder();
            var ids = new List<string>();
            int count = rng.Next(1, 6);
            for (int k = 0; k < count; k++)
            {
                double R() => rng.NextDouble() * 100 - 50;
                ids.Add(rng.Next(4) switch
                {
                    0 => b.Point(R(), R()),
                    1 => b.Line(R(), R(), R(), R()),
                    2 => b.Circle(R(), R(), rng.NextDouble() * 20),
                    _ => b.Arc(0, 0, 10, 0, 0, 10),
                });
            }
            var all = b.Sketch.Entities.Select(e => e.Id).ToList();
            for (int k = rng.Next(0, 8); k > 0; k--)
            {
                var kind = kinds[rng.Next(kinds.Length)];
                var refs = Enumerable.Range(0, rng.Next(1, 4)).Select(_ => all[rng.Next(all.Count)]).ToArray();
                b.Sketch.Constraints.Add(new SketchConstraint(b.Sketch.NewId("K"), kind, refs) { Expr = rng.Next(3) == 0 ? "-5" : (rng.NextDouble() * 40).ToString(System.Globalization.CultureInfo.InvariantCulture), Name = null });
            }
            var r = SketchSolver.Solve(b.Sketch);
            Assert.All(b.Sketch.Entities, e =>
            {
                Assert.False(double.IsNaN(e.X) || double.IsNaN(e.Y) || double.IsNaN(e.Radius), $"boceto {n}: NaN en {e.Id}");
                Assert.False(double.IsInfinity(e.X) || double.IsInfinity(e.Y), $"boceto {n}: infinito en {e.Id}");
            });
            Assert.InRange(r.Dof, 0, b.Sketch.Entities.Count * 2);
        }
    }

    [Fact]
    public void Independent_groups_are_solved_apart()
    {
        var b = new SketchBuilder();
        var l1 = b.Polygon((0, 0), (10, 0), (10, 10), (0, 10));
        var l2 = b.Polygon((50, 0), (60, 0), (60, 10), (50, 10));
        b.Dim(ConstraintKind.Distance, "12", l1[0]);
        b.Dim(ConstraintKind.Distance, "1", l2[0]);
        b.Dim(ConstraintKind.Distance, "1", l2[1]);
        b.Dim(ConstraintKind.Distance, "5", l2[2]);
        b.Dim(ConstraintKind.Distance, "1", l2[3]);
        var r = b.Solve();
        // El segundo cuadrilátero es imposible y no arrastra al primero.
        Assert.False(r.Converged);
        Assert.True(r.Components >= 2);
        Assert.Equal(12, b.Length(l1[0]), 7);
        Assert.All(r.Problems.SelectMany(p => p.Constraints), id => Assert.NotEqual("K5", id));
    }

    [Fact]
    public void Gradients_are_exact()
    {
        var b = new SketchBuilder();
        string l1 = b.Line(0, 0, 30, 3), l2 = b.Line(5, 10, 31, 14), circle = b.Circle(60, 10, 8), arc = b.Arc(60, 40, 70, 41, 59, 50), arc2 = b.Arc(80, 40, 79, 52, 90, 38);
        string p = b.Point(15, 25), q = b.Point(18, -9);
        foreach (var kind in Enum.GetValues<ConstraintKind>())
            foreach (var refs in new[] { new[] { l1 }, [l1, l2], [p, q], [p, l1], [p, circle], [p, arc], [l1, circle], [l1, arc], [circle, arc], [arc, arc2], [p, q, l1], [circle], [arc] })
                b.Sketch.Constraints.Add(new SketchConstraint(b.Sketch.NewId("K"), kind, refs) { Expr = "7", X = 1, Y = 2 });
        Assert.True(SketchSolver.GradientError(b.Sketch) < 1e-6);
    }

    [Fact]
    public void Fixed_arc_is_not_redundant()
    {
        var b = new SketchBuilder();
        string arc = b.Arc(0, 0, 10, 0, 0, 10);
        b.C(ConstraintKind.Fixed, arc);
        var r = b.Solve();
        Assert.True(r.Converged);
        Assert.Empty(r.Problems);
        Assert.Equal(0, r.Dof);
    }
}
