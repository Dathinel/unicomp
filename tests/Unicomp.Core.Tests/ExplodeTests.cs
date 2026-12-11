// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests;

/// <summary>Vista explosionada con pasos y animación (diseno-cad.md §4.5, ronda C4.5): la API que lee el plano de conjunto (M3.6).</summary>
public class ExplodeTests(ITestOutputHelper output)
{
    private static MechanicsModel TwoSteps()
    {
        var m = AssemblySolverTests.Model(AssemblySolverTests.Part("A"), AssemblySolverTests.Part("B", 0, 10), AssemblySolverTests.Part("C", 0, 20));
        m.Explode.Add(new ExplodeStep("X1", ["B", "C"], new Point3d(0, 2, 0), 30) { Name = "B arriba" });
        m.Explode.Add(new ExplodeStep("X2", ["C"], new Point3d(1, 0, 0), 15));
        return m;
    }

    [Fact]
    public void Steps_add_up_and_animate_one_after_another()
    {
        var m = TwoSteps();
        var off = ExplodedView.Offsets(m);
        Assert.False(off.ContainsKey("A"));
        Assert.Equal(new Point3d(0, 30, 0), off["B"]);
        Assert.Equal(new Point3d(15, 30, 0), off["C"]);
        Assert.Equal(new Point3d(0, 30, 0), ExplodedView.Offsets(m, 1)["C"]);

        Assert.Equal(20, ExplodedView.Frames(m, 0)["C"].T.Y, 9);
        // A la mitad, el primer paso acabó y el segundo no empezó; a 3/4, el segundo va por la mitad (arranque y frenada suaves).
        var half = ExplodedView.Frames(m, 0.5);
        Assert.Equal((0.0, 50.0), (half["C"].T.X, half["C"].T.Y));
        Assert.Equal(7.5, ExplodedView.Frames(m, 0.75)["C"].T.X, 9);
        Assert.Equal(new Point3d(15, 50, 0), ExplodedView.Frames(m, 1)["C"].T);
        Assert.Equal(new Point3d(0, 0, 0), ExplodedView.Frames(m, 1)["A"].T);

        var trails = ExplodedView.Trails(m).ToDictionary(t => t.PartId);
        Assert.Equal([new Point3d(0, 10, 0), new Point3d(0, 40, 0)], trails["B"].Points);
        Assert.Equal(3, trails["C"].Points.Count);
    }

    [Fact]
    public void Explode_steps_round_trip()
    {
        var a = new Assembly { Mechanics = TwoSteps() };
        string json = AssemblyJson.Write(a);
        Assert.Contains("\"explode\"", json, StringComparison.Ordinal);
        Assert.Equal(json, AssemblyJson.Write(AssemblyJson.Read(json)));
    }

    /// <summary>
    /// La estación sale de dentro afuera por sus uniones: primero el rotor del 608 (por el eje Y de J14), luego la punta del tapón
    /// (J13), el mástil de la base y los muros y frontones de la base; los techos salen de sus frontones. Todo lo del rotor se mueve junto.
    /// </summary>
    [Fact]
    public void The_station_explodes_along_its_joints()
    {
        var m = StationMechanics.Mdf().Mechanics;
        string Id(string name) => m.Parts.First(p => p.Name == name).Id;
        var steps = m.Explode;
        output.WriteLine(string.Join("\n", steps.Select(s => $"{s.Id} {s.Name} ({s.From}): {s.Parts.Count} piezas hacia ({s.Direction.X:0.##}; {s.Direction.Y:0.##}; {s.Direction.Z:0.##})")));
        var rotor = steps.Single(s => s.From == "J14");
        Assert.Equal(new Point3d(0, 1, 0), rotor.Direction);
        Assert.True(m.Parts.Where(p => p.Group == "Rotor").Select(p => p.Id).ToHashSet().SetEquals(rotor.Parts));
        var punta = steps.Single(s => s.From == "J13");
        Assert.True(steps.IndexOf(rotor) < steps.IndexOf(punta));
        Assert.Contains(Id("Cúpula del difusor"), punta.Parts);
        Assert.Contains(Id("Techo 1"), steps.Single(s => s.From == "J5").Parts);
        Assert.Equal(Id("Techo 1"), steps.Single(s => s.From == "J5").Parts[0]);
        // El rotor acaba arriba: lo suyo, más lo de la punta, más lo del mástil.
        var off = ExplodedView.Offsets(m)[Id("Rodamiento del spinner")];
        Assert.True(off.Y >= 60, $"{off}");
        Assert.DoesNotContain(Id("Base"), ExplodedView.Offsets(m).Keys);
        // Lo fijo que no tiene uniones (las plantillas) no se mueve.
        Assert.DoesNotContain(m.Parts.First(p => p.Group == "Plantillas").Id, ExplodedView.Offsets(m).Keys);
    }
}
