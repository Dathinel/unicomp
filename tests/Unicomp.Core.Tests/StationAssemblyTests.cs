// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests;

/// <summary>El ensamblaje de la estación (ronda C4): relaciones de las uniones, el rotor como único grado y el estudio de movimiento con el KY-024.</summary>
public class StationAssemblyTests(ITestOutputHelper output)
{
    private static string Find(MechanicsModel m, string name) => m.Parts.First(p => p.Name == name).Id;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_station_has_one_degree_left_the_rotor_turning(bool cardboard)
    {
        var m = (cardboard ? StationMechanics.Cardboard() : StationMechanics.Mdf()).Mechanics;
        var s = AssemblySolver.Solve(m);
        Assert.True(s.Converged, string.Join("; ", s.Issues.Select(i => i.Message)));
        Assert.Empty(s.Issues);
        Assert.Empty(s.Moved);
        Assert.Equal(1, s.Degrees);
        var rotor = s.FreedomOf(Find(m, "Rodamiento del spinner"))!;
        Assert.Equal(("Rotor", "1 (gira en Y)"), (rotor.Name, rotor.Text));
        Assert.All(s.Bodies.Where(b => b.Name != "Rotor"), b => Assert.Equal(0, b.Degrees));
        output.WriteLine(string.Join("\n", s.Bodies.Select(b => $"{b.Name}: {b.Text}")));
    }

    /// <summary>
    /// C4.3: el estudio «Rotor con el viento del KY-024» toma la velocidad del KY1 del circuito (113,7 Hz a 150 km/h, 3 imanes): los
    /// imanes pasan sobre el 49E a la frecuencia a la que la simulación eléctrica hace pulsar DO. Lo que se comprueba: la velocidad
    /// sale del estímulo del sensor (SensorHz = estímulo · hzPerUnit, la misma entrada que su modelo eléctrico), y la cinemática y la
    /// simulación están de acuerdo (los pasos de imán y los flancos de DO simulados dan la misma frecuencia). La igualdad
    /// rpm = 60 · Hz / 3 se cumple por construcción; lo que no lo es son los pasos (Passes) y los flancos de DO, que se miden.
    /// </summary>
    [Fact]
    public void The_rotor_turns_with_the_KY024_pulsing_at_its_frequency()
    {
        var circuit = EstacionMeteoTests.EstacionConKy024(150);
        var catalog = EstacionMeteoTests.Catalog;
        var m = StationMechanics.Mdf().Mechanics;
        double hz = MotionRunner.SensorHz(circuit, catalog, "KY1")!.Value;
        Assert.Equal(150 * EstacionMeteoTests.HzPorKmh, hz, 9);

        var study = m.MotionStudies.Single();
        var r = MotionRunner.Run(m, study, id => MotionRunner.SensorHz(circuit, catalog, id));
        Assert.True(r.Converged, r.Message);
        Assert.Equal(60 * hz / 3, r.Speeds["MT1"].Speed, 9);
        Assert.Contains("KY1", r.Speeds["MT1"].Source, StringComparison.Ordinal);
        Assert.Equal(360 * hz / 3 * study.Duration, r.Plot[^1], 6);

        // Los imanes pasan sobre el 49E, en el disco bajo el imán 1 tal como está al empezar.
        string[] magnets = [.. m.Parts.Where(p => p.Name.StartsWith("Imán", StringComparison.Ordinal)).Select(p => p.Id)];
        var axis = Rigid.FromPose(m.Parts.First(p => p.Name == "Rodamiento del spinner").Pose).T;
        var first = Rigid.FromPose(m.Parts.First(p => p.Id == magnets[0]).Pose).T;
        var passes = r.Passes(magnets, new Point3d(first.X, first.Y - 8, first.Z), axis, new Point3d(0, 1, 0));
        double passHz = (passes.Count - 1) / (passes[^1] - passes[0]);
        Assert.Equal(hz, passHz, 6);
        Assert.Equal((int)(hz * study.Duration), passes.Count);
        Assert.True(r.Moving.SetEquals(m.Parts.Where(p => p.Group == "Rotor").Select(p => p.Id)));

        // La simulación eléctrica del mismo circuito: DO baja una vez por imán.
        var sim = CircuitAnalysis.Simulation(circuit, catalog);
        Assert.True(sim.Simulator.OperatingPoint());
        int dout = sim.Nodes.Node(new Circuit.PinRef("U3", "G27"));
        var falls = new List<double>();
        bool high = false;
        while (sim.Simulator.Time < 5.2 / hz)
        {
            sim.Simulator.Step(1e-5);
            double v = sim.Simulator.Voltage(dout);
            if (!high && v > 1.65) high = true;
            else if (high && v < 1.65) { high = false; falls.Add(sim.Simulator.Time); }
        }
        double doHz = (falls.Count - 1) / (falls[^1] - falls[0]);
        Assert.Equal(passHz, doHz, passHz * 0.002);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{r.Speeds["MT1"].Source}; {passes.Count} pasos de imán en {study.Duration} s = {passHz:0.000} Hz; DO de la simulación {doHz:0.000} Hz"));
    }

    [Fact]
    public void Without_the_sensor_the_study_uses_its_fixed_speed()
    {
        var m = StationMechanics.Mdf().Mechanics;
        var r = MotionRunner.Run(m, m.MotionStudies[0] with { Steps = 12 });
        Assert.Equal(2274, r.Speeds["MT1"].Speed);
        Assert.Contains("no está en el circuito", r.Speeds["MT1"].Source, StringComparison.Ordinal);
    }

    [Fact]
    public void Joint_proposals_are_not_repeated()
    {
        var m = StationMechanics.Mdf().Mechanics;
        Assert.Empty(MateProposals.FromJoints(m));
        Assert.Equal(2, m.Mates.Count(x => x.JointId == "J14"));
        var json = AssemblyJson.Write(new Assembly { Mechanics = m });
        Assert.Contains("\"motionStudies\"", json, StringComparison.Ordinal);
    }
}
