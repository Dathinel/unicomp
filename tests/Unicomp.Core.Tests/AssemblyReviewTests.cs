// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Text.Json;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using Xunit.Abstractions;
using static Unicomp.Core.Tests.AssemblySolverTests;

namespace Unicomp.Core.Tests;

/// <summary>Los arreglos de la revisión de C4: cada uno con la prueba que antes fallaba.</summary>
public class AssemblyReviewTests(ITestOutputHelper output)
{
    private static readonly CommercialLibrary Library = MechanicsLibraryJson.ReadCommercials(File.ReadAllText(MechanicsLibraryTests.BuildFile("comerciales.json")));

    private static MateRef Shaft(string part, double radius) => new(part, MateGeometry.Axis, default, new Point3d(1, 0, 0)) { Radius = radius };

    /// <summary>Tangente entre un eje de r = 10 y un plano: el eje queda a 10 del plano, se den en el orden que se den.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Tangent_axis_plane_keeps_the_radius_in_both_orders(bool axisFirst)
    {
        var m = Model(Part("A"), Part("B", 0, 30, 0));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("A")));
        var (plane, axis) = (MateRef.PlaneY("A"), Shaft("B", 10));
        m.Mates.Add(axisFirst ? new Mate("T", MateKind.Tangent, axis, plane) : new Mate("T", MateKind.Tangent, plane, axis));
        var s = AssemblySolver.Solve(m);
        Assert.True(s.Converged, string.Join("; ", s.Issues.Select(i => i.Message)));
        Assert.Equal(10, s.Frames["B"].T.Y, 6);
    }

    /// <summary>Arrastrar una pieza sin relaciones por un punto a 50 mm de su origen la traslada (como SolidWorks), no la gira.</summary>
    [Fact]
    public void A_free_part_translates_when_dragged()
    {
        var m = Model(Part("P"));
        var s = AssemblySolver.Solve(m, new AssemblySolveOptions { Drags = [new AssemblyDrag("P", new Point3d(50, 0, 0), new Point3d(50, 20, 0))], Analyze = false });
        var f = s.Frames["P"];
        Assert.Equal(3, f[0, 0] + f[1, 1] + f[2, 2], 9);
        Assert.Equal(20, f.T.Y, 6);
        Assert.Equal(0, f.T.X, 6);
    }

    private static MechanicsModel GearPair(double ratio)
    {
        var m = Model(Part("G"), Part("A"), Part("B", 30));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("G")));
        m.Mates.Add(new Mate("CA", MateKind.Concentric, MateRef.AxisY("G"), MateRef.AxisY("A")));
        m.Mates.Add(new Mate("PA", MateKind.Coincident, MateRef.PlaneY("G"), MateRef.PlaneY("A", 0, down: true)));
        m.Mates.Add(new Mate("CB", MateKind.Concentric, new MateRef("G", MateGeometry.Axis, new Point3d(30, 0, 0), new Point3d(0, 1, 0)), MateRef.AxisY("B")));
        m.Mates.Add(new Mate("PB", MateKind.Coincident, MateRef.PlaneY("G"), MateRef.PlaneY("B", 0, down: true)));
        m.Mates.Add(new Mate("E", MateKind.Gear, MateRef.AxisY("A"), MateRef.AxisY("B")) { Value = Expr.Of(ratio) });
        return m;
    }

    private static double TurnY(Rigid f)
    {
        var x = f.Rotate(new Point3d(1, 0, 0));
        return Math.Atan2(-x.Z, x.X) * 180 / Math.PI;
    }

    /// <summary>Un motor de 200° de una vez con razón 0,5: la otra rueda gira −100°, no +80° (el giro se mide en (−180°, 180°]).</summary>
    [Fact]
    public void A_large_drive_is_split_so_the_gear_keeps_its_ratio()
    {
        var m = GearPair(0.5);
        var s = AssemblySolver.Solve(m, new AssemblySolveOptions { Drives = [new AssemblyDrive(MateRef.AxisY("A"), 200 * Math.PI / 180)], Analyze = false });
        Assert.True(s.Converged);
        Assert.Equal(-160, TurnY(s.Frames["A"]), 6);
        Assert.Equal(-100, TurnY(s.Frames["B"]), 6);
    }

    /// <summary>Con razón 4, un paso de 30° del motor lleva la rueda conducida a 120°: el estudio cuenta los subpasos con la razón.</summary>
    [Fact]
    public void A_fast_train_in_a_study_keeps_its_ratio()
    {
        var m = GearPair(4);
        var study = new MotionStudy("E", "Tren") { Motors = [new Motor("M", MotorKind.Rotary, MateRef.AxisY("A")) { Speed = 60 }], Duration = 0.25, Steps = 3, Plot = new MotionPlot(PlotKind.Turn, MateRef.AxisY("B")) };
        var r = MotionRunner.Run(m, study);
        Assert.True(r.Converged, r.Message);
        // 60 rpm durante 0,25 s: A gira 90°; B, −360°.
        Assert.Equal(-360, r.Plot[^1], 4);
    }

    /// <summary>Las variables del montaje (§4.4) entran en las relaciones: «holgura + 2» con holgura = 3 da 5 mm.</summary>
    [Fact]
    public void Mates_see_the_assembly_variables()
    {
        var m = Model(Part("A"), Part("B", 0, 20, 0));
        m.Variables.Add(new CadVariable("holgura", "3"));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("A")));
        m.Mates.Add(new Mate("D", MateKind.Distance, MateRef.PlaneY("A"), MateRef.PlaneY("B")) { Value = Expr.Parse("holgura + 2") });
        var s = AssemblySolver.Solve(m);
        Assert.Empty(s.Issues);
        Assert.Equal(5, s.Frames["B"].T.Y, 6);
    }

    /// <summary>Un montaje.json escrito a mano con un null dentro de la sección de ensamblaje se rechaza al leerlo, con su nombre.</summary>
    [Theory]
    [InlineData("\"XNAME\"", "mechanics.mates.name")]
    [InlineData("\"XB\"", "mechanics.mates.b.partId")]
    [InlineData("\"XFACE\"", "mechanics.mates.a.face")]
    [InlineData("\"XMOTOR\"", "mechanics.motionStudies.motors.id")]
    [InlineData("\"XAXIS\"", "mechanics.motionStudies.motors.axis.partId")]
    [InlineData("\"XSTEP\"", "mechanics.explode.id")]
    public void Nulls_in_the_assembly_are_rejected_on_read(string marker, string field)
    {
        var m = Model(Part("A"), Part("XB"), Part("XAXIS"));
        m.Mates.Add(new Mate("R1", MateKind.Coincident, MateRef.PlaneY("A") with { Face = "XFACE" }, MateRef.PlaneY("XB")) { Name = "XNAME" });
        m.MotionStudies.Add(new MotionStudy("E1", "Estudio") { Motors = [new Motor("XMOTOR", MotorKind.Rotary, MateRef.AxisY("XAXIS"))] });
        m.Explode.Add(new ExplodeStep("XSTEP", ["A"], new Point3d(0, 1, 0), 10));
        string json = AssemblyJson.Write(new Assembly { Mechanics = m });
        AssemblyJson.Read(json);
        // Solo la primera aparición: la de un partId de pieza va antes en «parts»; se busca la del campo.
        int at = field.EndsWith("partId", StringComparison.Ordinal) ? json.IndexOf("\"partId\": " + marker, StringComparison.Ordinal) + "\"partId\": ".Length : json.IndexOf(marker, StringComparison.Ordinal);
        if (field == "mechanics.mates.name") at = json.IndexOf("\"name\": " + marker, StringComparison.Ordinal) + "\"name\": ".Length;
        string broken = json[..at] + "null" + json[(at + marker.Length)..];
        var ex = Assert.Throws<JsonException>(() => AssemblyJson.Read(broken));
        Assert.Contains(field, ex.Message, StringComparison.Ordinal);
    }

    /// <summary>Un motor sobre una pieza que ya no está: el estudio lo dice y Solve con ese motor da un aviso, sin lanzar.</summary>
    [Fact]
    public void An_orphan_motor_is_a_message_not_an_exception()
    {
        var m = Model(Part("A"));
        var axis = MateRef.AxisY("NOPE");
        var r = MotionRunner.Run(m, new MotionStudy("E", "E") { Motors = [new Motor("M", MotorKind.Rotary, axis) { Speed = 10 }], Plot = new MotionPlot(PlotKind.Turn, MateRef.AxisY("NADA")) });
        Assert.False(r.Converged);
        Assert.Contains("NOPE", r.Message, StringComparison.Ordinal);
        var s = AssemblySolver.Solve(m, new AssemblySolveOptions { Drives = [new AssemblyDrive(axis, 0.1)] });
        Assert.Contains(s.Issues, i => i.Message.Contains("NOPE", StringComparison.Ordinal));
        // Una gráfica sobre una pieza que falta se quita; el estudio corre.
        var ok = MotionRunner.Run(m, new MotionStudy("E", "E") { Motors = [new Motor("M", MotorKind.Rotary, MateRef.AxisY("A")) { Speed = 10 }], Steps = 2, Plot = new MotionPlot(PlotKind.Turn, MateRef.AxisY("NADA")) });
        Assert.True(ok.Converged);
        Assert.Empty(ok.Plot);
    }

    /// <summary>Renombrar el KY-024 en el circuito (KY1 → KY2): el motor del estudio sigue leyéndolo.</summary>
    [Fact]
    public void Renaming_the_sensor_keeps_the_study_driven()
    {
        var m = StationMechanics.Mdf().Mechanics;
        Assert.Equal("KY1", m.MotionStudies[0].Motors[0].Sensor);
        m.RenameBody("KY1", "KY2");
        Assert.Equal("KY2", m.MotionStudies[0].Motors[0].Sensor);
    }

    /// <summary>D-015: sin comprobar las interferencias no se escribe nada; con el M8 × 80, el choque bloquea aunque no se haya pulsado I en la app.</summary>
    [Fact]
    public void Writing_needs_the_interference_check()
    {
        var m = StationMechanics.Mdf().Mechanics;
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-no-debe-existir-" + Guid.NewGuid().ToString("N"));
        var ex = Assert.Throws<FabricationBlockedException>(() => new FabricationExport(m, MechanicsLibraryTests.Materials(), Library).Write(dir));
        Assert.Contains(ex.Reasons, r => r.StartsWith("Faltan las interferencias", StringComparison.Ordinal));
        int i = m.Parts.FindIndex(p => p.Name == "Tornillo M8 × 60");
        m.Parts[i] = m.Parts[i] with { Name = "Tornillo M8 × 80", DefinitionId = "DIN933-M8x80" };
        var blocked = new FabricationExport(m, MechanicsLibraryTests.Materials(), Library) { Interference = Interference.Check(m, Library) };
        Assert.Contains(blocked.Blockers(), r => r.Contains("Cúpula del difusor", StringComparison.Ordinal));
        Assert.False(Directory.Exists(dir));
    }

    private static MechPart Rod(string id, double length, Pose pose) =>
        new(id, id, PartKind.Stock, pose) { DefinitionId = "pincho-3", MaterialId = "bambu-pincho", Section = new StockSection(SectionShape.Rod, 3), Length = length };

    /// <summary>Dos copias de una misma varilla que se solapan (1 mm entre ejes de Ø3) son un choque.</summary>
    [Fact]
    public void Overlapping_copies_of_one_part_clash()
    {
        var m = new MechanicsModel();
        m.Parts.Add(Rod("A", 40, default) with { Copies = [MechanicsMesh.PoseOf(1, 0, 0)] });
        var hit = Assert.Single(Interference.Check(m, Library).Interferences);
        Assert.Equal(("A", "A#2"), (hit.A, hit.B));
    }

    private static Drawing2D RoundedPlate(double w, double h, double r, int segments)
    {
        var points = new List<Vertex>();
        (double X, double Y, double From)[] corners = [(w - r, r, -90), (w - r, h - r, 0), (r, h - r, 90), (r, r, 180)];
        foreach (var (cx, cy, from) in corners)
            for (int k = 0; k <= segments; k++)
            {
                double a = (from + 90.0 * k / segments) * Math.PI / 180;
                points.Add(new Vertex(cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
            }
        var d = new Drawing2D();
        d.Polylines.Add(new Polyline(Layer.Cut, points, true));
        return d;
    }

    /// <summary>Una placa con esquinas redondeadas: los lados son planos y cada esquina un eje de r = 5; antes salía todo una «cara».</summary>
    [Fact]
    public void Rounded_corners_do_not_swallow_the_flat_sides()
    {
        var (_, faces) = MeshFaces.Segment(MechanicsMesh.Extrude(RoundedPlate(40, 20, 5, 6), 3, System.Numerics.Vector4.One));
        Assert.Equal(6, faces.Count(f => f.Kind == MateGeometry.Plane));
        var corners = faces.Where(f => f.Kind == MateGeometry.Axis).ToList();
        Assert.Equal(4, corners.Count);
        Assert.All(corners, c =>
        {
            Assert.Equal(5, c.Radius, 0.1);
            Assert.Equal(1, Math.Abs(c.Direction.Z), 6);
            Assert.False(c.Rough);
        });
        Assert.Single(faces, f => f.Kind == MateGeometry.Plane && f.Direction.X > 0.999);
    }

    /// <summary>Una esfera teselada no da un cilindro ni un plano grande: sus trozos no sirven de referencia o son facetas sueltas.</summary>
    [Fact]
    public void A_sphere_is_not_fitted_as_one_cylinder()
    {
        // Esfera UV de r = 10 mm (en metros, como las mallas del visor), 12 paralelos por 24 meridianos.
        var pos = new List<System.Numerics.Vector3>();
        var idx = new List<uint>();
        System.Numerics.Vector3 At(int i, int j)
        {
            double th = Math.PI * i / 12, ph = 2 * Math.PI * j / 24;
            return new System.Numerics.Vector3((float)(0.01 * Math.Sin(th) * Math.Cos(ph)), (float)(0.01 * Math.Cos(th)), (float)(0.01 * Math.Sin(th) * Math.Sin(ph)));
        }
        for (int i = 0; i < 12; i++)
            for (int j = 0; j < 24; j++)
                foreach (var v in new[] { At(i, j), At(i + 1, j), At(i + 1, j + 1), At(i, j), At(i + 1, j + 1), At(i, j + 1) })
                {
                    idx.Add((uint)pos.Count);
                    pos.Add(v);
                }
        var mesh = new Geometry.TriangleMesh(pos, [.. pos.Select(System.Numerics.Vector3.Normalize)], [.. pos.Select(_ => System.Numerics.Vector4.One)], idx);
        var (_, faces) = MeshFaces.Segment(mesh);
        Assert.DoesNotContain(faces, f => f.Kind == MateGeometry.Axis && !f.Rough && f.Area > 0.2 * 4 * Math.PI * 100);
        Assert.True(faces.Count > 20);
    }

    /// <summary>
    /// D-001: la relación guarda la cara (MeshFace), no los números. Al pasar la placa de 3 a 6 mm la referencia de su cara de arriba
    /// sube a 6, y la relación mueve la otra pieza; si la cara ya no está, la relación queda en rojo.
    /// </summary>
    [Fact]
    public void Mate_refs_follow_their_face_when_the_part_changes()
    {
        var thin = MechanicsMesh.Extrude(RoundedPlate(40, 20, 5, 6), 3, System.Numerics.Vector4.One);
        var thick = MechanicsMesh.Extrude(RoundedPlate(40, 20, 5, 6), 6, System.Numerics.Vector4.One);
        var top = MeshFaces.Segment(thin).Faces.Single(f => f.Kind == MateGeometry.Plane && f.Direction.Z > 0.99);
        var m = Model(Part("P"), Part("Q", 0, 0, 10));
        var a = MeshFaces.Ref("P", top)!;
        Assert.Equal(3, a.Origin.Z, 6);
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("P")));
        m.Mates.Add(new Mate("C", MateKind.Coincident, a, new MateRef("Q", MateGeometry.Plane, default, new Point3d(0, 0, -1))));
        Assert.Equal(3, AssemblySolver.Solve(m).Frames["Q"].T.Z, 6);

        Assert.Equal(1, MateRefresh.Apply(m, MateRefresh.Resolver(m, Library, p => p.Id == "P" ? thick : null)));
        Assert.Equal(6, m.Mates[1].A.Origin.Z, 6);
        Assert.Equal(6, AssemblySolver.Solve(m).Frames["Q"].T.Z, 6);
        Assert.Equal(0, MateRefresh.Apply(m, MateRefresh.Resolver(m, Library, p => p.Id == "P" ? thick : null)));

        // Una malla con menos caras: la cara 9 ya no está.
        var plain = MechanicsMesh.Extrude(new Drawing2D { Polylines = { new Polyline(Layer.Cut, [new(0, 0), new(40, 0), new(40, 20), new(0, 20)], true) } }, 6, System.Numerics.Vector4.One);
        m.Mates[1] = m.Mates[1] with { A = m.Mates[1].A with { MeshFace = 40 } };
        MateRefresh.Apply(m, MateRefresh.Resolver(m, Library, p => p.Id == "P" ? plain : null));
        Assert.True(m.Mates[1].A.Lost);
        Assert.Contains(AssemblySolver.Solve(m).Issues, i => i.MateId == "C" && i.Message.Contains("ya no existe", StringComparison.Ordinal));
    }

    /// <summary>
    /// §8.5: 20 relaciones al arrastrar en menos de 10 ms. Es la medida de experimentos.md §14: en Release
    /// (<c>dotnet test -c Release --filter Category=Medida</c>) se exige 10 ms de mediana; en Debug, con la carga de la suite, 50.
    /// </summary>
    [Fact]
    [Trait("Category", "Medida")]
    public void Twenty_mates_drag_median_is_under_10_ms_in_release()
    {
        var m = Model(Part("G"));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("G")));
        string previous = "G";
        for (int i = 1; i <= 10; i++)
        {
            string id = "L" + i;
            m.Parts.Add(Part(id, 0.3 * i, 10 * i + 0.2, 0.1, "", (System.Numerics.Vector3.UnitX, 1)));
            m.Mates.Add(new Mate("C" + i, MateKind.Concentric, MateRef.AxisY(previous), MateRef.AxisY(id)));
            m.Mates.Add(new Mate("P" + i, MateKind.Distance, MateRef.PlaneY(previous), MateRef.PlaneY(id)) { Value = Expr.Of(10) });
            previous = id;
        }
        var times = new List<double>();
        Dictionary<string, Rigid>? frames = null;
        for (int k = 0; k < 31; k++)
        {
            // Como el ratón: cada cuadro parte del anterior y el punto se mueve un poco.
            var drag = new AssemblySolveOptions { Start = frames, Drags = [new AssemblyDrag("L10", new Point3d(30, 0, 0), new Point3d(30 * Math.Cos(k * 0.05), 100, 30 * Math.Sin(k * 0.05)))], Analyze = false };
            var clock = Stopwatch.StartNew();
            var s = AssemblySolver.Solve(m, drag);
            times.Add(clock.Elapsed.TotalMilliseconds);
            Assert.True(s.Converged);
            frames = new Dictionary<string, Rigid>(s.Frames);
        }
        times.Sort();
        double median = times[times.Count / 2];
        output.WriteLine($"20 relaciones al arrastrar: mediana {median:0.00} ms, peor {times[^1]:0.00} ms (31 cuadros)");
#if DEBUG
        Assert.InRange(median, 0, 50);
#else
        Assert.InRange(median, 0, 10);
#endif
    }
}
