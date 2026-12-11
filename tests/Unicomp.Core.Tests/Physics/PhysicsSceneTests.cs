// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;
using GVec = Unicomp.Core.Geometry.Vector3;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests.Physics;

/// <summary>De Mechanics y de las relaciones de C4 a los cuerpos y uniones de Jolt (diseno-micros-fisica.md §5.2, ronda F5).</summary>
public sealed class PhysicsSceneTests
{
    /// <summary>Una caja cerrada de sx × sy × sz mm centrada en el origen, en metros (como las mallas de MechanicsMesh).</summary>
    internal static TriangleMesh Box(double sx, double sy, double sz)
    {
        float x = (float)(sx / 2000), y = (float)(sy / 2000), z = (float)(sz / 2000);
        Vec3[] v = [new(-x, -y, -z), new(x, -y, -z), new(x, y, -z), new(-x, y, -z), new(-x, -y, z), new(x, -y, z), new(x, y, z), new(-x, y, z)];
        uint[] faces = [0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6, 1, 2, 6, 1, 6, 5, 0, 4, 7, 0, 7, 3];
        var positions = faces.Select(i => v[i]).ToList();
        var normals = new List<Vec3>();
        for (int t = 0; t < positions.Count; t += 3)
        {
            var n = Vec3.Normalize(Vec3.Cross(positions[t + 1] - positions[t], positions[t + 2] - positions[t]));
            normals.AddRange([n, n, n]);
        }
        return new TriangleMesh(positions, normals, [.. Enumerable.Repeat(System.Numerics.Vector4.One, positions.Count)], [.. Enumerable.Range(0, positions.Count).Select(i => (uint)i)]);
    }

    private static MechPart Part(string id, double x, double y, double z, string? material = "mdf") =>
        new(id, id, PartKind.Imported, new Pose(new GVec((float)x, (float)y, (float)z))) { MaterialId = material };

    /// <summary>Una base fija de 200 × 10 × 200 mm con su cara de arriba en y = 0.</summary>
    private static MechanicsModel Base()
    {
        var m = new MechanicsModel();
        m.Parts.Add(Part("BASE", 0, -5, 0));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("BASE")));
        return m;
    }

    private static readonly Dictionary<string, TriangleMesh> Meshes = new(StringComparer.Ordinal)
    {
        ["BASE"] = Box(200, 10, 200),
        ["PALETA"] = Box(60, 10, 3),
        ["RUEDA1"] = Box(20, 4, 20),
        ["RUEDA2"] = Box(40, 4, 40),
        ["CAJA"] = Box(20, 20, 20),
    };

    private static PhysicsScene Scene(MechanicsModel m, bool floor = false, int threads = 0) => PhysicsScene.Build(m, new PhysicsSceneOptions
    {
        Mesh = p => Meshes.GetValueOrDefault(p.Id.Split('-')[0]),
        Materials = MechanicsLibraryTests.Materials(),
        Floor = floor,
        Threads = threads,
    });

    private static void Run(PhysicsScene s, double seconds)
    {
        for (int i = 0; i < (int)Math.Round(seconds / 1e-3); i++) s.Advance(1e-3);
    }

    private static MateRef Axis(string part, double x, double y, double z, Point3d dir) => new(part, MateGeometry.Axis, new Point3d(x, y, z), dir);

    private static MateRef Plane(string part, double x, double y, double z, Point3d normal) => new(part, MateGeometry.Plane, new Point3d(x, y, z), normal);

    [JoltFact]
    public void Concentric_and_coincident_make_a_hinge_that_swings_like_the_book_pendulum()
    {
        // Paleta de 60 × 10 × 3 mm colgada de un extremo por un eje z a 100 mm sobre la base: péndulo compuesto.
        var m = Base();
        // La paleta va de largo en x: girada 90° en z cuelga a lo largo de y, con su extremo (x = 30) en el eje.
        m.Parts.Add(Part("PALETA", 0, 75, 0) with { Pose = MechanicsMesh.PoseOf(0, 75, 0, (Vec3.UnitZ, 90)) });
        var z = new Point3d(0, 0, 1);
        m.Mates.Add(new Mate("C", MateKind.Concentric, Axis("BASE", 0, 110, 0, z), Axis("PALETA", 30, 0, 0, z)));
        m.Mates.Add(new Mate("P", MateKind.Coincident, Plane("BASE", 0, 110, 0, z), Plane("PALETA", 0, 0, 0, z)));
        using var s = Scene(m);
        var hinge = Assert.Single(s.Joints);
        Assert.Equal(SceneJointKind.Hinge, hinge.Kind);
        Assert.Equal(["C", "P"], hinge.From);
        var paddle = s.BodyOf("PALETA")!;
        // MDF 770 kg/m³ · 1,8 cm³.
        Assert.Equal(770 * 60 * 10 * 3 * 1e-9, paddle.Mass, 6);
        var start = s.Frames()["PALETA"];
        Assert.Equal(75, start.T.Y, 3);

        // Se suelta a 5°: T = 2π·√(I/(m·g·d)), I = m(L² + h²)/12 + m·d², d = 30 mm.
        s.World.SetVelocity(paddle.Index, Vec3.Zero, new Vec3(0, 0, 0.3f));
        var angles = new List<double>();
        for (int i = 0; i < 2000; i++)
        {
            s.Advance(1e-3);
            angles.Add(s.World.JointValue(hinge.Index));
        }
        var crossings = Enumerable.Range(1, angles.Count - 1).Where(i => angles[i - 1] > 0 && angles[i] <= 0).ToList();
        double period = (crossings[^1] - crossings[0]) * 1e-3 / (crossings.Count - 1);
        double L = 0.06, h = 0.01, d = 0.03;
        double book = 2 * Math.PI * Math.Sqrt(((L * L + h * h) / 12 + d * d) / (9.81 * d));
        Assert.InRange(period, book * 0.99, book * 1.01);
        // El punto del eje no se mueve.
        var frame = s.Frames()["PALETA"];
        var pivot = frame.Apply(new Point3d(30, 0, 0));
        Assert.Equal(105, pivot.Y, 1);
        Assert.Equal(0, pivot.X, 1);
    }

    [JoltFact]
    public void Concentric_alone_is_cylindrical_and_slides_down_its_axis()
    {
        var m = Base();
        m.Parts.Add(Part("CAJA", 0, 100, 0));
        var y = new Point3d(0, 1, 0);
        m.Mates.Add(new Mate("C", MateKind.Concentric, Axis("BASE", 0, 0, 0, y), Axis("CAJA", 0, 0, 0, y)));
        using var s = Scene(m);
        Assert.Equal(SceneJointKind.Cylindrical, Assert.Single(s.Joints).Kind);
        Run(s, 0.1);
        var f = s.Frames()["CAJA"];
        Assert.True(f.T.Y < 60, $"y = {f.T.Y}");
        Assert.Equal(0, f.T.X, 2);
        Assert.Equal(0, f.T.Z, 2);
    }

    [JoltFact]
    public void Two_crossed_planes_make_a_slider()
    {
        var m = Base();
        m.Parts.Add(Part("CAJA", 0, 10, 0));
        m.Mates.Add(new Mate("A", MateKind.Coincident, Plane("BASE", 0, 5, 0, new Point3d(0, 1, 0)), Plane("CAJA", 0, -10, 0, new Point3d(0, -1, 0))));
        m.Mates.Add(new Mate("B", MateKind.Coincident, Plane("BASE", 0, 0, -10, new Point3d(0, 0, 1)), Plane("CAJA", 0, 0, -10, new Point3d(0, 0, 1))));
        using var s = Scene(m);
        var j = Assert.Single(s.Joints);
        Assert.Equal(SceneJointKind.Slider, j.Kind);
        s.World.SetVelocity(s.BodyOf("CAJA")!.Index, new Vec3(0.1f, 0.1f, 0.1f), new Vec3(1, 1, 1));
        Run(s, 0.1);
        var f = s.Frames()["CAJA"];
        Assert.Equal(10, f.T.X, 0);
        Assert.Equal(10, f.T.Y, 1);
        Assert.Equal(0, f.T.Z, 1);
        Assert.Equal(1, f[0, 0], 3);
    }

    [JoltFact]
    public void Lock_and_bolted_joints_are_fixed_and_a_loose_part_falls_to_the_floor()
    {
        var m = Base();
        m.Parts.Add(Part("CAJA", 0, 10, 0));
        m.Parts.Add(Part("CAJA-2", 50, 10, 0));
        m.Parts.Add(Part("CAJA-3", -50, 40, 0, material: null));
        m.Mates.Add(new Mate("L", MateKind.Lock, MateRef.AxisY("BASE"), MateRef.AxisY("CAJA")));
        m.Joints.Add(new MechJoint("J1", JointKind.Bolted, ["BASE", "CAJA-2"]));
        // Una relación que solo orienta no quita la unión atornillada.
        m.Mates.Add(new Mate("P", MateKind.Parallel, MateRef.AxisY("BASE"), MateRef.AxisY("CAJA-2")));
        using var s = Scene(m, floor: true);
        Assert.Equal([SceneJointKind.Fixed, SceneJointKind.Fixed], s.Joints.Select(j => j.Kind));
        Assert.Contains(s.Notices, n => n.Code == "FISICA_RELACION");
        Assert.Equal(["J1"], s.JointFrom("J1")!.From);
        Assert.Contains(s.Notices, n => n.Code == "FISICA_SIN_MATERIAL" && n.Text.Contains("CAJA-3", StringComparison.Ordinal));
        Run(s, 0.6);
        var f = s.Frames();
        Assert.Equal(10, f["CAJA"].T.Y, 2);
        Assert.Equal(10, f["CAJA-2"].T.Y, 2);
        // La suelta cae hasta la base (cara de arriba en y = 0): su centro, a 10 mm.
        Assert.InRange(f["CAJA-3"].T.Y, 9.5, 10.5);
    }

    [JoltFact]
    public void Gear_mate_turns_the_wheels_by_the_teeth_ratio()
    {
        var m = Base();
        m.Parts.Add(Part("RUEDA1", 0, 2, 0, "pla-fdm"));
        m.Parts.Add(Part("RUEDA2", 60, 2, 0, "pla-fdm"));
        var y = new Point3d(0, 1, 0);
        foreach (var (id, x) in new[] { ("RUEDA1", 0.0), ("RUEDA2", 60.0) })
        {
            m.Mates.Add(new Mate("C" + id, MateKind.Concentric, Axis("BASE", x, 0, 0, y), Axis(id, 0, 0, 0, y)));
            m.Mates.Add(new Mate("P" + id, MateKind.Coincident, Plane("BASE", 0, 5, 0, y), Plane(id, 0, -2, 0, new Point3d(0, -1, 0))));
        }
        // z₁/z₂ = 0,5: RUEDA2 gira la mitad y al revés.
        m.Mates.Add(new Mate("G", MateKind.Gear, Axis("RUEDA1", 0, 0, 0, y), Axis("RUEDA2", 0, 0, 0, y)) { Value = 0.5 });
        using var s = Scene(m);
        var gear = s.JointFrom("G")!;
        Assert.Equal(SceneJointKind.Gear, gear.Kind);
        var h1 = s.JointFrom("CRUEDA1")!;
        var h2 = s.JointFrom("CRUEDA2")!;
        s.World.Motor(h1.Index, MotorMode.Velocity, 2, limit: 0.1);
        Run(s, 0.5);
        double a1 = s.World.JointValue(h1.Index), a2 = s.World.JointValue(h2.Index);
        Assert.InRange(a1, 0.8, 1.1);
        Assert.Equal(-0.5, a2 / a1, 2);
    }

    [JoltFact]
    public void Angle_limit_stops_the_hinge()
    {
        var m = Base();
        m.Parts.Add(Part("PALETA", 30, 10, 0));
        var y = new Point3d(0, 1, 0);
        m.Mates.Add(new Mate("C", MateKind.Concentric, Axis("BASE", 0, 0, 0, y), Axis("PALETA", -30, 0, 0, y)));
        m.Mates.Add(new Mate("P", MateKind.Coincident, Plane("BASE", 0, 5, 0, y), Plane("PALETA", 0, -5, 0, new Point3d(0, -1, 0))));
        // El largo de la paleta (su x) contra el x de la base: de 0° a 45°.
        m.Mates.Add(new Mate("L", MateKind.AngleLimit, Plane("BASE", 0, 0, 0, new Point3d(1, 0, 0)), Plane("PALETA", 0, 0, 0, new Point3d(1, 0, 0))) { Min = 0, Max = 45 });
        using var s = Scene(m);
        var hinge = s.JointFrom("C")!;
        Assert.Equal(["C", "P", "L"], hinge.From);
        s.World.Motor(hinge.Index, MotorMode.Velocity, 3, limit: 0.05);
        Run(s, 0.6);
        Assert.Equal(Math.PI / 4, Math.Abs(s.World.JointValue(hinge.Index)), 2);
        s.World.Motor(hinge.Index, MotorMode.Velocity, -3, limit: 0.05);
        Run(s, 0.8);
        Assert.Equal(0, s.World.JointValue(hinge.Index), 2);
    }

    [JoltFact]
    public void Same_model_gives_the_same_frames_bit_for_bit_with_two_threads()
    {
        static Dictionary<string, Rigid> Once(int threads)
        {
            var m = Base();
            for (int i = 0; i < 6; i++) m.Parts.Add(Part($"CAJA-{i}", i * 7 - 20, 30 + i * 25, i * 3, "pla-fdm"));
            using var s = Scene(m, threads: threads);
            Run(s, 0.8);
            return s.Frames();
        }

        var a = Once(0);
        var b = Once(2);
        foreach (var (id, f) in a)
        {
            Assert.Equal(f.T, b[id].T);
            Assert.Equal(f.ToMatrix12(), b[id].ToMatrix12());
        }
    }

    [JoltFact]
    public void Dragging_a_part_pulls_it_with_a_spring_and_a_fixed_one_does_not_move()
    {
        var m = Base();
        m.Parts.Add(Part("CAJA", 0, 10, 0, "pla-fdm"));
        using var s = Scene(m);
        Assert.False(s.BeginDrag("BASE", new Point3d(0, 0, 0)));
        Assert.True(s.BeginDrag("CAJA", new Point3d(0, 20, 0)));
        s.MoveDrag(new Point3d(40, 60, 0));
        Run(s, 1.5);
        var f = s.Frames()["CAJA"];
        Assert.InRange(f.T.X, 30, 50);
        Assert.InRange(f.T.Y, 40, 60);
        s.EndDrag();
        Assert.False(s.Dragging);
        Run(s, 1);
        Assert.InRange(s.Frames()["CAJA"].T.Y, 9, 11);
    }

    [JoltFact]
    public void Thin_fast_parts_get_ccd_and_restart_goes_back_to_the_start()
    {
        var m = Base();
        m.Parts.Add(Part("PALETA", 0, 50, 0, "pla-fdm"));
        m.Parts.Add(Part("CAJA", 50, 50, 0, "pla-fdm"));
        using var s = Scene(m);
        Assert.True(s.BodyOf("PALETA")!.Ccd);
        Assert.False(s.BodyOf("CAJA")!.Ccd);
        Run(s, 0.2);
        Assert.True(s.Frames()["CAJA"].T.Y < 40);
        s.Restart();
        Assert.Equal(0, s.Time);
        Assert.Equal(50, s.Frames()["CAJA"].T.Y, 3);
    }

    [JoltFact]
    public void Pairs_without_a_row_are_noted()
    {
        var m = Base();
        m.Parts.Add(Part("CAJA", 0, 10, 0, "bambu-pincho"));
        using var s = Scene(m);
        Assert.Contains(s.Notices, n => n.Code == "FISICA_PAR" && n.Text.Contains("bambú", StringComparison.OrdinalIgnoreCase));
    }
}
