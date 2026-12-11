// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using static Unicomp.Core.Tests.AssemblySolverTests;

namespace Unicomp.Core.Tests;

/// <summary>Relaciones mecánicas y límites (diseno-cad.md §4.6, ronda C4.2): razón exacta en 360° y topes.</summary>
public class MechanicalMatesTests
{
    private static MateRef Axis(string part, double x = 0, double y = 0, double z = 0, Point3d? dir = null) =>
        new(part, MateGeometry.Axis, new Point3d(x, y, z), dir ?? new Point3d(0, 1, 0));

    private static MateRef Plane(string part, Point3d normal, double y = 0) => new(part, MateGeometry.Plane, new Point3d(0, y, 0), normal);

    /// <summary>Un eje que gira sobre el suelo G en (x, 0, z): concéntrica y coincidente.</summary>
    private static void Spindle(MechanicsModel m, string part, double x = 0, double z = 0)
    {
        m.Mates.Add(new Mate("C" + part, MateKind.Concentric, Axis("G", x, 0, z), Axis(part)));
        m.Mates.Add(new Mate("P" + part, MateKind.Coincident, MateRef.PlaneY("G"), MateRef.PlaneY(part, 0, down: true)));
    }

    /// <summary>Una corredera sobre la recta de G por <paramref name="at"/> en <paramref name="dir"/>, sin girar.</summary>
    private static void Slider(MechanicsModel m, string part, Point3d at, Point3d dir)
    {
        m.Mates.Add(new Mate("C" + part, MateKind.Concentric, Axis("G", at.X, at.Y, at.Z, dir), Axis(part, 0, 0, 0, dir)));
        m.Mates.Add(new Mate("Q" + part, MateKind.Parallel, Plane("G", new Point3d(0, 1, 0)), Plane(part, new Point3d(0, 1, 0))));
        if (Math.Abs(dir.Y) > 0.5) m.Mates[^1] = m.Mates[^1] with { A = Plane("G", new Point3d(1, 0, 0)), B = Plane(part, new Point3d(1, 0, 0)) };
    }

    private static MechanicsModel Ground(params MechPart[] parts)
    {
        var m = Model([Part("G"), .. parts]);
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("G")));
        return m;
    }

    /// <summary>Gira <paramref name="motor"/> en <paramref name="steps"/> pasos iguales hasta <paramref name="degrees"/>, cada paso desde el anterior; devuelve los marcos de cada paso.</summary>
    private static List<Dictionary<string, Rigid>> Run(MechanicsModel m, MateRef motor, double degrees, int steps)
    {
        var frames = m.Parts.ToDictionary(p => p.Id, p => Rigid.FromPose(p.Pose), StringComparer.Ordinal);
        var all = new List<Dictionary<string, Rigid>> { frames };
        for (int i = 0; i < steps; i++)
        {
            var s = AssemblySolver.Solve(m, new AssemblySolveOptions { Start = frames, Drives = [new AssemblyDrive(motor, degrees / steps * Math.PI / 180)], Analyze = false });
            Assert.True(s.Converged, $"paso {i}: {string.Join("; ", s.Issues.Select(x => x.Message))}");
            frames = new Dictionary<string, Rigid>(s.Frames, StringComparer.Ordinal);
            all.Add(frames);
        }
        return all;
    }

    private static double Accumulated(List<Dictionary<string, Rigid>> frames, string part) =>
        frames.Zip(frames.Skip(1)).Sum(p => AssemblySolver.Turn(MateRef.AxisY(part), p.First[part], p.Second[part]));

    [Fact]
    public void A_gear_pair_keeps_its_exact_ratio_over_a_full_turn()
    {
        var m = Ground(Part("A"), Part("B", 30));
        Spindle(m, "A");
        Spindle(m, "B", 30);
        m.Mates.Add(new Mate("E", MateKind.Gear, MateRef.AxisY("A"), MateRef.AxisY("B")) { Value = Expr.Parse("20/40") });
        var s = AssemblySolver.Solve(m);
        Assert.Equal(1, s.Degrees);
        Assert.Equal(0, s.FreedomOf("B")!.Degrees);
        var frames = Run(m, MateRef.AxisY("A"), 360, 72);
        Assert.Equal(2 * Math.PI, Accumulated(frames, "A"), 9);
        Assert.Equal(-Math.PI, Accumulated(frames, "B"), 8);
    }

    [Fact]
    public void An_internal_gear_turns_the_same_way()
    {
        var m = Ground(Part("A"), Part("B", 15));
        Spindle(m, "A");
        Spindle(m, "B", 15);
        m.Mates.Add(new Mate("E", MateKind.Gear, MateRef.AxisY("A"), MateRef.AxisY("B")) { Value = 3, Flip = true });
        var frames = Run(m, MateRef.AxisY("A"), 360, 36);
        Assert.Equal(6 * Math.PI, Accumulated(frames, "B"), 8);
    }

    [Fact]
    public void A_rack_advances_the_pitch_circle_per_turn()
    {
        var m = Ground(Part("A"), Part("R", 0, 0, 10));
        Spindle(m, "A");
        Slider(m, "R", new Point3d(0, 0, 10), new Point3d(1, 0, 0));
        m.Mates.Add(new Mate("E", MateKind.RackPinion, MateRef.AxisY("A"), Axis("R", 0, 0, 0, new Point3d(1, 0, 0))) { Value = 10 });
        Assert.Equal("0 (totalmente definido)", AssemblySolver.Solve(m).FreedomOf("R")!.Text);
        var frames = Run(m, MateRef.AxisY("A"), 360, 36);
        Assert.Equal(2 * Math.PI * 10, frames[^1]["R"].T.X, 8);
        Assert.Equal(10, frames[^1]["R"].T.Z, 9);
    }

    [Fact]
    public void A_screw_advances_its_lead_per_turn()
    {
        var m = Ground(Part("S"), Part("N", 0, 20, 0));
        Spindle(m, "S");
        Slider(m, "N", default, new Point3d(0, 1, 0));
        m.Mates.Add(new Mate("E", MateKind.Screw, MateRef.AxisY("S"), MateRef.AxisY("N")) { Value = 1.25 });
        var frames = Run(m, MateRef.AxisY("S"), 720, 72);
        Assert.Equal(20 + 2 * 1.25, frames[^1]["N"].T.Y, 9);
        Assert.Equal(0, Accumulated(frames, "N"), 9);
    }

    /// <summary>Leva circular excéntrica (e = 5, R = 20) y seguidor de rodillo (r = 3) en línea: x(θ) = e·cos θ + √((R + r)² − e²·sin² θ).</summary>
    [Fact]
    public void A_cam_lifts_the_follower_along_its_exact_law()
    {
        var m = Ground(Part("C"), Part("F", 28));
        Spindle(m, "C");
        Slider(m, "F", default, new Point3d(1, 0, 0));
        m.Mates.Add(new Mate("E", MateKind.Cam, MateRef.AxisY("C") with { Reference = new Point3d(1, 0, 0) }, new MateRef("F", MateGeometry.Point, default, default))
        { Value = 5, Params = new Dictionary<string, Expr> { ["radius"] = 20, ["follower"] = 3 } });
        var frames = Run(m, MateRef.AxisY("C"), 360, 72);
        for (int i = 0; i < frames.Count; i++)
        {
            double t = i * 5 * Math.PI / 180;
            Assert.Equal(5 * Math.Cos(t) + Math.Sqrt(23 * 23 - 25 * Math.Sin(t) * Math.Sin(t)), frames[i]["F"].T.X, 8);
        }
        Assert.Equal(10, frames.Max(f => f["F"].T.X) - frames.Min(f => f["F"].T.X), 9);
    }

    [Fact]
    public void A_distance_limit_stops_a_drag()
    {
        var m = Ground(Part("B", 0, 10, 0));
        Slider(m, "B", default, new Point3d(0, 1, 0));
        m.Mates.Add(new Mate("L", MateKind.DistanceLimit, MateRef.PlaneY("G"), MateRef.PlaneY("B")) { Min = 0, Max = 30 });
        var s = AssemblySolver.Solve(m);
        Assert.Equal(1, s.FreedomOf("B")!.Degrees);
        s = AssemblySolver.Solve(m, new AssemblySolveOptions { Drags = [new AssemblyDrag("B", default, new Point3d(0, 50, 0))], Analyze = false });
        Assert.True(s.Converged);
        Assert.Equal(30, s.Frames["B"].T.Y, 6);
        s = AssemblySolver.Solve(m, new AssemblySolveOptions { Drags = [new AssemblyDrag("B", default, new Point3d(0, 22, 0))], Analyze = false });
        Assert.Equal(22, s.Frames["B"].T.Y, 6);
    }

    [Fact]
    public void An_angle_limit_stops_a_hinge()
    {
        var m = Ground(Part("H"));
        Spindle(m, "H");
        m.Mates.Add(new Mate("L", MateKind.AngleLimit, Plane("G", new Point3d(1, 0, 0)), Plane("H", new Point3d(1, 0, 0))) { Min = 0, Max = 60 });
        var s = AssemblySolver.Solve(m, new AssemblySolveOptions { Drags = [new AssemblyDrag("H", new Point3d(40, 0, 0), new Point3d(0, 0, -40))], Analyze = false });
        Assert.True(s.Converged);
        var tip = s.Frames["H"].Apply(new Point3d(40, 0, 0));
        Assert.Equal(60, Math.Atan2(-tip.Z, tip.X) * 180 / Math.PI, 4);
    }
}
