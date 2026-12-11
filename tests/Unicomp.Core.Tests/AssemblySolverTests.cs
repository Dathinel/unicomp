// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

/// <summary>Relaciones de ensamblaje y resolvedor de cuerpo rígido (diseno-cad.md §4.6, ronda C4.1).</summary>
public class AssemblySolverTests
{
    internal static MechanicsModel Model(params MechPart[] parts)
    {
        var m = new MechanicsModel();
        m.Parts.AddRange(parts);
        return m;
    }

    internal static MechPart Part(string id, double x = 0, double y = 0, double z = 0, string group = "", params (System.Numerics.Vector3 Axis, double Degrees)[] turns) =>
        new(id, id, PartKind.Commercial, MechanicsMesh.PoseOf(x, y, z, turns)) { Group = group };

    private static readonly System.Numerics.Vector3 X = System.Numerics.Vector3.UnitX;

    /// <summary>Eje fijo (A) y un buje (B) movido y torcido: concéntrica y coincidente lo llevan a su sitio y le dejan 1 grado, el giro.</summary>
    [Fact]
    public void Concentric_plus_coincident_leaves_one_degree()
    {
        var m = Model(Part("A"), Part("B", 7, 30, -4, "", (X, 12)));
        m.Mates.Add(new Mate("M1", MateKind.Fixed, MateRef.AxisY("A")));
        m.Mates.Add(new Mate("M2", MateKind.Concentric, MateRef.AxisY("A"), MateRef.AxisY("B")));
        m.Mates.Add(new Mate("M3", MateKind.Coincident, MateRef.PlaneY("A", 20), MateRef.PlaneY("B", 0, down: true)));
        var s = AssemblySolver.Solve(m);
        Assert.True(s.Converged, string.Join("; ", s.Issues.Select(i => i.Message)));
        Assert.Empty(s.Issues);
        var b = s.Frames["B"];
        Assert.Equal(0, b.T.X, 9);
        Assert.Equal(20, b.T.Y, 9);
        Assert.Equal(0, b.T.Z, 9);
        Assert.Equal(1, Vec.Dot(b.Rotate(new Point3d(0, 1, 0)), new Point3d(0, 1, 0)), 9);
        var freedom = s.FreedomOf("B")!;
        Assert.Equal(1, freedom.Degrees);
        Assert.Equal("1 (gira en Y)", freedom.Text);
        Assert.Equal(0, s.FreedomOf("A")!.Degrees);
        Assert.Equal(1, s.Degrees);
        Assert.Equal(1, s.ApplyTo(m));
    }

    [Fact]
    public void Concentric_alone_leaves_turning_and_sliding()
    {
        var m = Model(Part("A"), Part("B", 3, 0, 1));
        m.Mates.Add(new Mate("M1", MateKind.Fixed, MateRef.AxisY("A")));
        m.Mates.Add(new Mate("M2", MateKind.Concentric, MateRef.AxisY("A"), MateRef.AxisY("B")));
        var s = AssemblySolver.Solve(m);
        Assert.Equal("2 (gira en Y y se desliza en Y)", s.FreedomOf("B")!.Text);
    }

    /// <summary>Un plano sobre otro deja 3 grados (desliza en el plano y gira en su normal); con un bloqueo, 0.</summary>
    [Fact]
    public void Plane_on_plane_leaves_three_and_lock_none()
    {
        var m = Model(Part("A"), Part("B", 5, 9, 2), Part("C", 40, 0, 0));
        m.Mates.Add(new Mate("M1", MateKind.Fixed, MateRef.AxisY("A")));
        m.Mates.Add(new Mate("M2", MateKind.Coincident, MateRef.PlaneY("A", 3), MateRef.PlaneY("B", 0, down: true)));
        m.Mates.Add(new Mate("M3", MateKind.Lock, MateRef.AxisY("A"), MateRef.AxisY("C")));
        var s = AssemblySolver.Solve(m);
        Assert.True(s.Converged);
        Assert.Equal(3, s.FreedomOf("B")!.Degrees);
        Assert.Equal(3, s.Frames["B"].T.Y, 9);
        Assert.Equal(0, s.FreedomOf("C")!.Degrees);
        Assert.Equal("0 (totalmente definido)", s.FreedomOf("C")!.Text);
    }

    /// <summary>Un grupo es un subensamblaje rígido: relacionar una de sus piezas mueve todas; si es flexible, cada una va suelta.</summary>
    [Fact]
    public void A_group_moves_as_one_body_unless_flexible()
    {
        var m = Model(Part("A"), Part("R1", 2, 10, 0, "Rotor"), Part("R2", 32, 10, 0, "Rotor"));
        m.Mates.Add(new Mate("M1", MateKind.Fixed, MateRef.AxisY("A")));
        m.Mates.Add(new Mate("M2", MateKind.Concentric, MateRef.AxisY("A"), MateRef.AxisY("R1")));
        var s = AssemblySolver.Solve(m);
        Assert.Equal(0, s.Frames["R1"].T.X, 9);
        Assert.Equal(30, s.Frames["R2"].T.X, 9);
        Assert.Equal(["R1", "R2"], s.FreedomOf("R2")!.Parts);
        Assert.Equal("Rotor", s.FreedomOf("R2")!.Name);

        m.FlexibleGroups.Add("Rotor");
        s = AssemblySolver.Solve(m);
        Assert.Equal(32, s.Frames["R2"].T.X, 6);
        Assert.Equal(6, s.FreedomOf("R2")!.Degrees);
    }

    [Fact]
    public void Contradicting_mates_are_named()
    {
        var m = Model(Part("A"), Part("B", 0, 10, 0));
        m.Mates.Add(new Mate("M1", MateKind.Fixed, MateRef.AxisY("A")));
        m.Mates.Add(new Mate("M2", MateKind.Distance, MateRef.PlaneY("A"), MateRef.PlaneY("B")) { Value = 10 });
        m.Mates.Add(new Mate("M3", MateKind.Distance, MateRef.PlaneY("A"), MateRef.PlaneY("B")) { Value = 14 });
        var s = AssemblySolver.Solve(m);
        Assert.False(s.Converged);
        Assert.Contains(s.Issues, i => i.MateId == "M2" && i.Message.Contains("Distancia M3", StringComparison.Ordinal));
        Assert.Contains(s.Issues, i => i.MateId == "M3");
    }

    [Fact]
    public void Orphan_and_misplaced_mates_are_reported_without_throwing()
    {
        var m = Model(Part("A"), Part("B"));
        m.Mates.Add(new Mate("M1", MateKind.Concentric, MateRef.AxisY("A"), MateRef.AxisY("P99")));
        m.Mates.Add(new Mate("M2", MateKind.Concentric, MateRef.PlaneY("A"), MateRef.PlaneY("B")));
        m.Mates.Add(new Mate("M3", MateKind.Distance, MateRef.PlaneY("A"), MateRef.PlaneY("B")) { Value = Expr.Parse("hueco") });
        var s = AssemblySolver.Solve(m);
        Assert.Equal(["M1", "M2", "M3"], s.Issues.Select(i => i.MateId));
        Assert.Contains("P99", s.Issues[0].Message, StringComparison.Ordinal);
    }

    /// <summary>Arrastrar el borde del rotor hacia un lado lo gira en su eje sin despegarlo; lo demás no se mueve.</summary>
    [Fact]
    public void Dragging_turns_the_part_within_its_freedom()
    {
        var m = Model(Part("A"), Part("B", 0, 20, 0), Part("Z", 300, 0, 0));
        m.Mates.Add(new Mate("M1", MateKind.Fixed, MateRef.AxisY("A")));
        m.Mates.Add(new Mate("M2", MateKind.Concentric, MateRef.AxisY("A"), MateRef.AxisY("B")));
        m.Mates.Add(new Mate("M3", MateKind.Coincident, MateRef.PlaneY("A", 20), MateRef.PlaneY("B", 0, down: true)));
        var s = AssemblySolver.Solve(m, new AssemblySolveOptions { Drags = [new AssemblyDrag("B", new Point3d(50, 0, 0), new Point3d(0, 25, -60))], Analyze = false });
        Assert.True(s.Converged);
        var tip = s.Frames["B"].Apply(new Point3d(50, 0, 0));
        Assert.Equal(20, tip.Y, 8);
        Assert.Equal(50, Math.Sqrt(tip.X * tip.X + tip.Z * tip.Z), 8);
        Assert.Equal(-90, Math.Atan2(tip.Z, tip.X) * 180 / Math.PI, 3);
        Assert.DoesNotContain("Z", s.Moved);
    }

    [Fact]
    public void Mates_round_trip_in_the_assembly_json()
    {
        var a = new Assembly();
        a.Mechanics.Parts.AddRange([Part("A"), Part("B")]);
        a.Mechanics.Mates.Add(new Mate("M1", MateKind.Distance, MateRef.PlaneY("A", 2), MateRef.AxisY("B") with { Radius = 4, Reference = new Point3d(1, 0, 0) })
        { Name = "Holgura", Flip = true, Value = Expr.Parse("T+1"), Min = 0, Max = 9, JointId = "J1", Params = new Dictionary<string, Expr> { ["radius"] = 20 } });
        a.Mechanics.FlexibleGroups.Add("Rotor");
        string json = AssemblyJson.Write(a);
        Assert.Equal(json, AssemblyJson.Write(AssemblyJson.Read(json)));
        Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(json.Replace("\"mates\": [", "\"mates\": [null,", StringComparison.Ordinal)));
    }

    /// <summary>§8.5: resolver 20 relaciones al arrastrar una pieza converge y no se dispara (holgura por la carga); la cifra de 10 ms la mide <c>AssemblyReviewTests.Twenty_mates_drag_median_is_under_10_ms_in_release</c>.</summary>
    [Fact]
    public void Twenty_mates_drag_fast()
    {
        var m = Model(Part("G"));
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("G")));
        string previous = "G";
        for (int i = 1; i <= 10; i++)
        {
            string id = "L" + i;
            m.Parts.Add(Part(id, 0.3 * i, 10 * i + 0.2, 0.1, "", (X, 1)));
            m.Mates.Add(new Mate("C" + i, MateKind.Concentric, MateRef.AxisY(previous), MateRef.AxisY(id)));
            m.Mates.Add(new Mate("P" + i, MateKind.Distance, MateRef.PlaneY(previous), MateRef.PlaneY(id)) { Value = 10 });
            previous = id;
        }
        var drag = new AssemblySolveOptions { Drags = [new AssemblyDrag("L10", new Point3d(30, 0, 0), new Point3d(0, 100, 30))], Analyze = false };
        AssemblySolver.Solve(m, drag);
        var clock = Stopwatch.StartNew();
        var s = AssemblySolver.Solve(m, drag);
        double ms = clock.Elapsed.TotalMilliseconds;
        Assert.True(s.Converged);
        Assert.InRange(ms, 0, 100);
    }
}
