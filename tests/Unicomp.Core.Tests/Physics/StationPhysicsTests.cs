// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Physics;

/// <summary>La estación en la física (ronda F5): sus relaciones de C4 pasan a Jolt, el rotor gira en su bisagra y nada sale volando.</summary>
public sealed class StationPhysicsTests(ITestOutputHelper output)
{
    [JoltFact]
    public void The_station_rotor_turns_on_a_hinge_and_the_rest_stays_put()
    {
        var m = StationMechanics.Mdf().Mechanics;
        var start = AssemblySolver.Solve(m).Frames;
        using var s = PhysicsScene.Build(m, new PhysicsSceneOptions
        {
            Materials = MechanicsLibraryTests.Materials(),
            Commercials = MechanicsLibraryTests.Commercials(),
            Frames = start,
            Threads = 2,
        });
        output.WriteLine(s.ToString());
        foreach (var n in s.Notices) output.WriteLine($"{n.Code}: {n.Text}");
        foreach (var j in s.Joints) output.WriteLine($"{j.Kind} {j.BodyA} – {j.BodyB} ({string.Join(", ", j.From)})");
        var bearing = m.Parts.First(p => p.Name == "Rodamiento del spinner").Id;
        var rotor = s.BodyOf(bearing)!;
        Assert.Equal(BodyMotion.Dynamic, rotor.Motion);
        var hinge = Assert.Single(s.Joints, j => j.Kind == SceneJointKind.Hinge && (j.BodyA == rotor.Key || j.BodyB == rotor.Key));
        Assert.True(rotor.Mass > 0.005, $"rotor de {rotor.Mass} kg");

        // Un empujón al rotor: gira; lo demás no se mueve más de un milímetro.
        s.World.Motor(hinge.Index, MotorMode.Velocity, 20, limit: 0.5);
        for (int i = 0; i < 1000; i++) s.Advance(1e-3);
        var frames = s.Frames();
        Assert.True(Math.Abs(s.World.JointValue(hinge.Index)) > 1, $"el rotor giró {s.World.JointValue(hinge.Index)} rad");
        foreach (var p in m.Parts.Where(p => p.Group != "Rotor" && frames.ContainsKey(p.Id)))
            Assert.True(Unicomp.Core.Cad.Kernel.Vec.Distance(frames[p.Id].T, start[p.Id].T) < 1, $"{p.Name} se movió de {start[p.Id].T} a {frames[p.Id].T}");
        output.WriteLine($"{s.StepWall.TotalMilliseconds * 1000 / s.Steps:0} µs por paso");
    }
}
