// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Physics;

namespace Unicomp.Core.Tests.Physics;

/// <summary>El reloj de la física con el reloj virtual de la cosimulación (diseno-micros-fisica.md §5.5, ronda F5).</summary>
public sealed class PhysicsClockTests
{
    private sealed class Recorder(List<string>? log = null) : IPhysicsStepper
    {
        public List<double> Steps { get; } = [];
        public int Restarts { get; private set; }

        public void Advance(double seconds)
        {
            Steps.Add(seconds);
            log?.Add("F");
        }

        public void Restart() => Restarts++;
    }

    [Fact]
    public void Physics_goes_first_each_millisecond_then_ten_mna_steps()
    {
        var log = new List<string>();
        var clock = new PhysicsClock(new Recorder(log));
        for (int i = 0; i < 25; i++)
        {
            clock.BeforeWorldStep(100_000);
            log.Add("M");
        }
        Assert.Equal("FMMMMMMMMMMFMMMMMMMMMMFMMMMM", string.Concat(log));
        Assert.Equal(3, clock.Steps);
        Assert.Equal(2_500_000UL, clock.NowNs);
        Assert.Equal(3_000_000UL, clock.NextNs);
    }

    [Fact]
    public void Uneven_world_steps_do_not_drift()
    {
        var r = new Recorder();
        var clock = new PhysicsClock(r);
        // Pasos del MNA de 30 µs (un cuanto fino): en 1 s, 1000 pasos de física exactos.
        for (int i = 0; i < 33_334; i++) clock.BeforeWorldStep(30_000);
        Assert.Equal(1000, clock.Steps);
        Assert.All(r.Steps, s => Assert.Equal(1e-3, s));
    }

    [Fact]
    public void Live_simulation_steps_physics_with_its_virtual_time_and_rearming_restarts_it()
    {
        var r = new Recorder();
        using var live = new LiveSimulation(TestCatalog.Create());
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("R1", "resistencia_330"));
        c.Connect(new PinRef("V1", "+"), new PinRef("R1", "1"));
        c.Connect(new PinRef("R1", "2"), new PinRef("V1", "-"));
        live.Set(c);
        var clock = new PhysicsClock(r);
        live.Physics = clock;
        live.Advance(0.0105);
        // 105 pasos del MNA (0 a 10,4 ms): la física da los de 0, 1, …, 10 ms.
        Assert.Equal(11, clock.Steps);
        Assert.Equal(10_500_000UL, clock.NowNs);
        live.Set(c);
        Assert.Equal(1, r.Restarts);
        Assert.Equal(0, clock.Steps);
        live.Advance(0.001);
        Assert.Equal(1, clock.Steps);
    }
}
