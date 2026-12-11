// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests.Cad;

/// <summary>Lo que la revisión de CAD del 16-nov encontró (hipótesis de lectura, cada una reproducida aquí antes de arreglarla).</summary>
public sealed class CadReviewTests
{
    // ---------------- Variables y huella ----------------

    private static (PartBuilder B, string Sketch) SketchWithD1(string expr)
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Line(0, 0, 40, 0));
        var sk = b[s].Sketch!;
        sk.Constraints.Add(new SketchConstraint("K1", ConstraintKind.Fixed, ["P1"]) { X = 0, Y = 0 });
        sk.Constraints.Add(new SketchConstraint("K2", ConstraintKind.Horizontal, ["L1"]));
        sk.Constraints.Add(new SketchConstraint("D1", ConstraintKind.Distance, ["L1"]) { Expr = expr, Name = "D1" });
        return (b, s);
    }

    [Fact]
    public void A_part_variable_can_use_a_sketch_dimension()
    {
        var (b, _) = SketchWithD1("40");
        b.Part.Variables.Add(new CadVariable("largo", "D1@Boceto1 * 2"));
        var values = PartRegenerator.Variables(b.Part, b.Context);
        Assert.Empty(values.Errors);
        Assert.Equal(80, values.Values["largo"].Value, 6);
        Assert.Equal(40, values.Values["D1@Boceto1"].Value, 6);
    }

    [Fact]
    public void A_sketch_dimension_and_a_variable_can_chain_through_each_other()
    {
        // base → D1@Boceto1 (= base) → largo (= D1 · 2): dos pasadas.
        var (b, _) = SketchWithD1("base");
        b.Part.Variables.Add(new CadVariable("base", "30"));
        b.Part.Variables.Add(new CadVariable("largo", "D1@Boceto1 * 2"));
        var values = PartRegenerator.Variables(b.Part, b.Context);
        Assert.Empty(values.Errors);
        Assert.Equal(60, values.Values["largo"].Value, 6);
    }

    [Fact]
    public void A_variable_and_a_sketch_dimension_that_depend_on_each_other_say_so()
    {
        var (b, _) = SketchWithD1("largo");
        b.Part.Variables.Add(new CadVariable("largo", "D1@Boceto1 * 2"));
        var values = PartRegenerator.Variables(b.Part, b.Context);
        Assert.Contains("largo", values.Errors.Keys);
    }

    [OcctFact]
    public void A_variable_inside_a_list_parameter_invalidates_the_cache()
    {
        var b = new PartBuilder();
        b.Part.Variables.Add(new CadVariable("e1", "5"));
        b.Part.Variables.Add(new CadVariable("e2", "5"));
        string s = b.Sketch(d => d.Rect(0, 0, 60, 40));
        b.Extrude(s, 20);
        var r = b.Ok();
        string sh = b.Add(FeatureKinds.Shell, ("thickness", "2"));
        b.Refs(sh, "faces", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-end")[0]));
        b.Refs(sh, "faceThickness", b.FaceRef(r, PartBuilder.FacesOf(r, "cap-start")[0]), b.FaceRef(r, PartBuilder.FacesOf(r, "side", "S1.L1")[0]));
        b.Set(sh, "faceThickness", "e1; e2");
        double before = PartBuilder.Volume(b.Ok());
        b.Part.Variables[0] = new CadVariable("e1", "8");
        var after = b.Ok();
        Assert.True(after.Rebuilt > 0);
        Assert.Equal(before + 56 * 33 * 3, PartBuilder.Volume(after), 1);
    }

    [Fact]
    public void A_variable_in_radians_is_an_angle()
    {
        var values = VariableTable.Evaluate([("a", "pi / 2", "rad"), ("x", "sin(a) * 10", "mm")]);
        Assert.Empty(values.Errors);
        Assert.Equal(10, values.Values["x"].Value, 9);
        Assert.Equal(90, values.Values["a"].Value, 9);
    }

    // ---------------- Bocetos ----------------

    [Fact]
    public void A_fixed_arc_does_not_flip_to_the_mirrored_end()
    {
        var b = new SketchBuilder();
        string arc = b.Arc(0, 0, 10, 0, 0, 10);
        b.C(ConstraintKind.Fixed, arc);
        // Un punto fijo justo en el reflejo del fin: el arco fijo no puede ir hasta él.
        string p = b.Point(0, -10);
        b.Fix(p);
        b.C(ConstraintKind.Coincident, b.E(arc).C!, p);
        b.Solve();
        var end = b.E(b.E(arc).C!);
        Assert.Equal((0.0, 10.0), (Math.Round(end.X, 6), Math.Round(end.Y, 6)));
    }

    [Fact]
    public void The_arc_tool_does_not_tie_its_end_to_a_point_that_is_not_on_the_circle()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var s = editor.Sketch;
        s.SetTool(SketchTool.Point);
        s.Click(0, 20);
        string p = s.Sketch!.Entities.Single(e => e.Kind == SketchEntityKind.Point).Id;
        s.SetTool(SketchTool.Arc);
        s.Click(0, 0);
        s.Click(10, 0);
        s.Click(0, 20);
        var arc = s.Sketch!.Entities.Single(e => e.Kind == SketchEntityKind.Arc);
        // El fin queda donde el rayo corta la circunferencia de radio 10, no atado al punto de radio 20.
        Assert.DoesNotContain(s.Sketch.Constraints, c => c.Kind == ConstraintKind.Coincident && c.Refs.Contains(arc.C!) && c.Refs.Contains(p));
        Assert.Equal(10, s.Sketch.RadiusOf(arc), 6);
        Assert.Equal(20, s.Sketch.Find(p)!.Y, 6);
    }

    [Fact]
    public void A_closed_polygon_is_flattened_without_repeating_its_first_vertex()
    {
        var sk = new Sketch();
        new SketchDraw(sk).Rect(0, 0, 10, 20);
        var region = Assert.Single(SketchProfiles.Build(sk).Regions);
        Assert.Equal(4, region.Outer.Polygon.Count);
        Assert.Equal(200, Math.Abs(region.Outer.Area), 9);
    }

    // ---------------- Operaciones ----------------

    [OcctFact]
    public void Boss_up_to_next_follows_a_sloped_wall_instead_of_crossing_it()
    {
        // Placa inclinada 45° (z = 15 + x por debajo, 2 mm en z) de −10 a 10 en y; un cilindro Ø 10 desde z = 0 hasta ella.
        var b = new PartBuilder();
        string plate = b.Sketch(d => d.Polygon((-10, 5), (10, 25), (10, 27), (-10, 7)), TopoRef.Origin("xz"));
        b.Extrude(plate, 20, ("end", "midplane"));
        double wall = PartBuilder.Volume(b.Ok());
        Assert.Equal(20 * 2 * 20, wall, 3);
        string boss = b.Sketch(d => d.Circle(0, 0, 5));
        b.Extrude(boss, 1, ("end", "upToNext"));
        // Bajo un plano inclinado el cilindro mide de media lo que en su eje: 15.
        Assert.Equal(wall + Math.PI * 25 * 15, PartBuilder.Volume(b.Ok()), 1);
    }

    private static PartBuilder Bracket()
    {
        var b = new PartBuilder();
        string l = b.Sketch(d => d.Polygon((0, 0), (40, 0), (40, 5), (5, 5), (5, 40), (0, 40)), TopoRef.Origin("xz"));
        b.Extrude(l, 20, ("reverse", "true"));
        return b;
    }

    [OcctFact]
    public void A_rib_from_two_lines_drawn_in_opposite_senses_fills_the_same_corner()
    {
        var b = Bracket();
        string mid = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "-10"));
        b.Refs(mid, "plane", TopoRef.Origin("xz"));
        // La misma diagonal de (5, 30) a (30, 5), con su segunda mitad dibujada al revés.
        string line = b.Sketch(d => { d.Line(5, 30, 17.5, 17.5); d.Line(30, 5, 17.5, 17.5); }, TopoRef.OfFeature(mid, "plane"));
        string rib = b.Add(FeatureKinds.Rib, ("sketch", line), ("thickness", "3"), ("flip", "true"));
        var r = b.Regenerate();
        Assert.Equal(FeatureStatus.Ok, r.Of(rib)!.Status);
        Assert.Equal((40 * 5 + 35 * 5) * 20.0 + 25 * 25 / 2.0 * 3, PartBuilder.Volume(r), 1);
    }

    [OcctFact]
    public void A_rib_from_an_arc_normal_to_the_sketch_grows_from_the_arc_itself()
    {
        var b = new PartBuilder();
        string plate = b.Sketch(d => d.Rect(0, 0, 60, 40));
        b.Extrude(plate, 5);
        string up = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "20"));
        b.Refs(up, "plane", TopoRef.Origin("xy"));
        // Un cuarto de arco de radio 15: su cuerda pasa a 4,4 mm del arco, fuera de una banda de 2.
        string arc = b.Sketch(d => d.Arc(30, 20, 15, 0, 90), TopoRef.OfFeature(up, "plane"));
        string rib = b.Add(FeatureKinds.Rib, ("sketch", arc), ("thickness", "2"), ("direction", "normal"), ("flip", "true"));
        var r = b.Regenerate();
        Assert.Equal(FeatureStatus.Ok, r.Of(rib)!.Status);
        Assert.Equal(60 * 40 * 5 + Math.PI / 2 * 15 * 2 * 15, PartBuilder.Volume(r), 1);
    }

    // ---------------- Estudio de movimiento ----------------

    [Fact]
    public void A_linear_motor_on_a_nut_turns_the_screw_the_right_way_however_long_the_step()
    {
        // Tuerca a 20 mm/s sobre un husillo de paso 1,25: 16 vueltas en 1 s. En 10 pasos son 1,6 vueltas por paso.
        var m = AssemblySolverTests.Model(AssemblySolverTests.Part("G"), AssemblySolverTests.Part("S"), AssemblySolverTests.Part("N", 0, 20, 0));
        var y = new Point3d(0, 1, 0);
        MateRef Axis(string part) => new(part, MateGeometry.Axis, default, y);
        MateRef Plane(string part, Point3d n) => new(part, MateGeometry.Plane, default, n);
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("G")));
        m.Mates.Add(new Mate("CS", MateKind.Concentric, Axis("G"), Axis("S")));
        m.Mates.Add(new Mate("PS", MateKind.Coincident, MateRef.PlaneY("G"), MateRef.PlaneY("S", 0, down: true)));
        m.Mates.Add(new Mate("CN", MateKind.Concentric, Axis("G"), Axis("N")));
        m.Mates.Add(new Mate("QN", MateKind.Parallel, Plane("G", new Point3d(1, 0, 0)), Plane("N", new Point3d(1, 0, 0))));
        m.Mates.Add(new Mate("E", MateKind.Screw, MateRef.AxisY("S"), MateRef.AxisY("N")) { Value = 1.25 });
        MotionResult Run(int steps) => MotionRunner.Run(m, new MotionStudy("E1", "Husillo")
        {
            Motors = [new Motor("M1", MotorKind.Linear, MateRef.AxisY("N")) { Speed = 20 }], Duration = 1, Steps = steps,
            Plot = new MotionPlot(PlotKind.Turn, MateRef.AxisY("S")),
        });
        var fine = Run(400);
        var coarse = Run(10);
        Assert.True(fine.Converged && coarse.Converged);
        Assert.Equal(16 * 360, Math.Abs(fine.Plot[^1]), 3);
        Assert.Equal(fine.Plot[^1], coarse.Plot[^1], 3);
    }
}
