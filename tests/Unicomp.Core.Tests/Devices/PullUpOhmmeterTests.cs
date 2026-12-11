// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Devices;

/// <summary>
/// El tiempo de subida del I²C (I2cBus) mide el pull-up hasta la masa de alterna: con las fuentes en corto. Antes medía con el
/// óhmetro del circuito apagado (fuentes quitadas) y un pull-up de 4,7 kΩ a 3V3 sin nada más en ese riel salía de cientos de
/// MΩ: «el pull-up es débil», NACK, y el LCD y el PCA9685 de F4 no contestaban.
/// </summary>
public class PullUpOhmmeterTests
{
    [Theory]
    [InlineData(MnaSolver.Dense)]
    [InlineData(MnaSolver.Sparse)]
    public void El_pull_up_a_3V3_del_micro_se_ve_de_4k7_con_las_fuentes_en_corto(MnaSolver kind)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("M1", "NodeMCU_32S"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_4k7", 4700));
        c.Connect(new PinRef("R1", "1"), new PinRef("M1", "G21"));
        c.Connect(new PinRef("R1", "2"), new PinRef("M1", "3V3"));
        var sim = CircuitAnalysis.Simulation(c, F4Catalog.Catalog, new HashSet<string> { "M1" });
        sim.Simulator.Solver = kind;
        sim.Simulator.Step(1e-4);
        int sda = sim.Nodes.Node(new PinRef("M1", "G21")), gnd = sim.Nodes.Node(new PinRef("M1", "GND"));
        Assert.Equal(4700, sim.Simulator.MeasureResistance(sda, gnd, shortSources: true), 0);
        // El óhmetro de la App sigue midiendo con el circuito apagado: la fuente de 3V3 quitada, sin camino a GND.
        Assert.True(sim.Simulator.MeasureResistance(sda, gnd) > 1e6);
    }
}
