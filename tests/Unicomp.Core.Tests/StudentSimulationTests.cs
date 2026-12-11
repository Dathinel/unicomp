// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

public class StudentSimulationTests
{
    private static void AssertFinite(Simulator simulator, int nodes)
    {
        for (int node = 0; node < nodes; node++) Assert.True(double.IsFinite(simulator.Voltage(node)), $"El nodo {node} tiene {simulator.Voltage(node)} V.");
        Assert.All(simulator.Elements, element =>
        {
            Assert.True(double.IsFinite(element.Current), $"{element.GetType().Name}: corriente {element.Current}.");
            Assert.True(double.IsFinite(element.Power), $"{element.GetType().Name}: potencia {element.Power}.");
        });
    }

    private static void AssertWithinOnePercent(double expected, double actual) => Assert.InRange(actual, expected - Math.Abs(expected) * 0.01 - 1e-15, expected + Math.Abs(expected) * 0.01 + 1e-15);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1e-9)]
    [InlineData(0, 1e12)]
    [InlineData(1, 0)]
    [InlineData(1, 1e-9)]
    [InlineData(1, 1e12)]
    [InlineData(1e6, 0)]
    [InlineData(1e6, 1e-9)]
    [InlineData(1e6, 1e12)]
    public void Extreme_resistance_and_supply_obey_ohms_law(double volts, double ohms)
    {
        var sim = new Simulator(2);
        sim.Add(new VoltageSource(1, 0, new Dc(volts)));
        var resistor = sim.Add(new Resistor(1, 0, ohms));
        sim.Step(1e-4);
        AssertFinite(sim, 2);
        Assert.True(sim.Converged);
        AssertWithinOnePercent(volts, sim.Voltage(1));
        AssertWithinOnePercent(volts / Math.Max(ohms, 1e-9), resistor.Current);
        AssertWithinOnePercent(volts * volts / Math.Max(ohms, 1e-9), resistor.Power);
    }

    [Theory]
    [InlineData(1e-9, 2e-9)]
    [InlineData(1e-3, 1e6)]
    [InlineData(1e6, 1e-3)]
    [InlineData(1e10, 1e10)]
    public void Extreme_divider_matches_the_analytical_ratio(double upper, double lower)
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(12)));
        sim.Add(new Resistor(1, 2, upper));
        sim.Add(new Resistor(2, 0, lower));
        sim.Step(1e-4);
        AssertFinite(sim, 3);
        Assert.True(sim.Converged);
        AssertWithinOnePercent(12 * lower / (upper + lower), sim.Voltage(2));
    }

    [Fact]
    public void Above_ten_gigaohms_the_node_leak_loads_the_divider_like_ngspice_rshunt()
    {
        // Cada nodo lleva una fuga Gmin = 1e-12 S a tierra para que un nodo al aire no deje la matriz singular (ngspice lo rechaza):
        // el 1 % se garantiza hasta 10 GΩ por rama. Con 1e12 Ω la fuga carga el divisor a 4 V, lo mismo que ngspice con
        // .options rshunt=1e12 (sin rshunt da 6 V). Bajar Gmin rompe los nodos flotantes y el relé (probado con 1e-15).
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(12)));
        sim.Add(new Resistor(1, 2, 1e12));
        sim.Add(new Resistor(2, 0, 1e12));
        sim.Step(1e-4);
        Assert.True(sim.Converged);
        AssertWithinOnePercent(12 * 1e-12 / (2e-12 + sim.Gmin), sim.Voltage(2));
    }

    [Theory]
    [InlineData(1e-15, IntegrationMethod.BackwardEuler)]
    [InlineData(1e-15, IntegrationMethod.Trapezoidal)]
    [InlineData(1e6, IntegrationMethod.BackwardEuler)]
    [InlineData(1e6, IntegrationMethod.Trapezoidal)]
    public void Extreme_capacitance_preserves_the_RC_time_constant(double farads, IntegrationMethod method)
    {
        var sim = new Simulator(3) { Method = method };
        sim.Add(new VoltageSource(1, 0, new Dc(3.3)));
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Capacitor(2, 0, farads));
        for (int i = 0; i < 400; i++)
        {
            sim.Step(1000 * farads / 400);
            AssertFinite(sim, 3);
            Assert.True(sim.Converged);
        }
        AssertWithinOnePercent(3.3 * (1 - Math.Exp(-1)), sim.Voltage(2));
    }

    [Theory]
    [InlineData(1e-15)]
    [InlineData(1e-9)]
    [InlineData(1e6)]
    [InlineData(1e12)]
    public void Extreme_inductance_preserves_the_RL_time_constant(double henries)
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(12)));
        sim.Add(new Resistor(1, 2, 1000));
        var inductor = sim.Add(new Inductor(2, 0, henries));
        for (int i = 0; i < 400; i++)
        {
            sim.Step(henries / 1000 / 400);
            AssertFinite(sim, 3);
            Assert.True(sim.Converged);
        }
        AssertWithinOnePercent(0.012 * (1 - Math.Exp(-1)), inductor.Current);
    }

    [Theory]
    [InlineData(3.3, 180, 1.8)]
    [InlineData(12, 1000, 1.8)]
    [InlineData(24, 4700, 3.2)]
    [InlineData(1000, 100000, 3)]
    public void Led_with_series_resistance_matches_Shockley_and_Kirchhoff(double volts, double ohms, double forward)
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(volts)));
        sim.Add(new Resistor(1, 2, ohms));
        var led = sim.Add(Diode.Led(2, 0, forward));
        sim.Step(1e-4);
        AssertFinite(sim, 3);
        Assert.True(sim.Converged);
        double low = 0, high = volts;
        double saturation = 0.02 / (Math.Exp(forward / 0.0517) - 1);
        for (int i = 0; i < 120; i++)
        {
            double middle = (low + high) / 2;
            if (saturation * (Math.Exp(middle / 0.0517) - 1) > (volts - middle) / ohms) high = middle;
            else low = middle;
        }
        AssertWithinOnePercent((volts - (low + high) / 2) / ohms, led.Current);
        Assert.False(led.Burnt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Floating_load_and_unused_node_settle_to_zero(bool floatingSource)
    {
        var sim = new Simulator(4);
        sim.Add(new Resistor(1, 2, 1000));
        if (floatingSource) sim.Add(new VoltageSource(1, 2, new Dc(5)));
        sim.Step(1e-4);
        AssertFinite(sim, 4);
        Assert.True(sim.Converged);
        Assert.Equal(0, sim.Voltage(3));
        AssertWithinOnePercent(floatingSource ? 5 : 0, sim.Voltage(1, 2));
        Assert.InRange(sim.Voltage(1) + sim.Voltage(2), -1e-5, 1e-5);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(5, false)]
    [InlineData(12, false)]
    [InlineData(0, true)]
    [InlineData(5, true)]
    public void Singular_source_loops_report_failure_without_poisoning_readings(double secondVolts, bool loop)
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        if (loop)
        {
            sim.Add(new VoltageSource(1, 2, new Dc(5)));
            sim.Add(new VoltageSource(2, 0, new Dc(secondVolts)));
        }
        else sim.Add(new VoltageSource(1, 0, new Dc(secondVolts)));
        sim.Step(1e-4);
        Assert.False(sim.Converged);
        AssertFinite(sim, 3);
        // Sin solución no queda una lectura a medias: todo a cero, también en el paso siguiente.
        sim.Step(1e-4);
        Assert.False(sim.Converged);
        for (int node = 0; node < 3; node++) Assert.Equal(0, sim.Voltage(node));
    }

    [Fact]
    public void An_ill_conditioned_floating_circuit_reports_failure_without_poisoning_readings()
    {
        // Sin fuentes y con un condensador enorme entre nodos al aire (C/dt ≈ 3e5 S frente a Gmin = 1e-12 S) la matriz no llega
        // a pivote cero, pero la LU da basura que desborda las exponenciales: antes Newton publicaba NaN en todo el circuito.
        var sim = new Simulator(6);
        sim.Add(new Capacitor(2, 5, 296));
        sim.Add(new Zener(4, 1, 1.22));
        sim.Add(new Diode(2, 1));
        sim.Add(new Inductor(0, 1, 1.9e-6));
        for (int i = 0; i < 3; i++)
        {
            sim.Step(1e-3);
            AssertFinite(sim, 6);
        }
    }
}
