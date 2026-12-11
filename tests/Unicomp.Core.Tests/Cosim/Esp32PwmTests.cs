// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Cosim;

public sealed class Esp32PwmTests
{
    [Theory]
    [InlineData(71, true)]
    [InlineData(78, true)]
    [InlineData(79, true)]
    [InlineData(86, true)]
    [InlineData(71, false)]
    [InlineData(78, false)]
    [InlineData(79, false)]
    [InlineData(86, false)]
    public void N6_LEDC_al_parar_aplica_el_nuevo_reposo_sin_PIN_STATE(int signal, bool idle)
    {
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new ComponentInstance("U1", "ESP32_DevKit_38P"));
        var sim = CircuitAnalysis.Simulation(circuit, EstacionMeteoTests.Catalog, new HashSet<string> { "U1" });
        var port = new CircuitMcuPort(sim, "U1");
        port.ApplyPinState(0, PinState.Create(25, PinMode.PeripheralOutput, !idle, signal: signal));
        var pwm = new PwmDescriptor(25, (signal - 71) % 8, signal >= 79, 1_000_000_000, 250_000_000, 0, 8, 1);
        port.ApplyPwm(0, pwm);
        sim.Simulator.Step(0.001);
        int node = sim.Nodes.Node(new("U1", "G25"));
        Assert.InRange(sim.Simulator.Voltage(node), 0.80, 0.85);

        port.ApplyPwm(1_000_000, pwm with { Flags = idle ? 2u : 0u });
        sim.Simulator.Step(0.001);
        Assert.InRange(sim.Simulator.Voltage(node), idle ? 3.29 : -0.01, idle ? 3.31 : 0.01);
    }
}
