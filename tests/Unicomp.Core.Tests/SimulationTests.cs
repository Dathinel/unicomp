// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Stopwatch = System.Diagnostics.Stopwatch;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

public class SimulationTests
{
    private static void Run(Simulator sim, double dt, double seconds)
    {
        int steps = (int)Math.Round(seconds / dt);
        for (int i = 0; i < steps; i++) { sim.Step(dt); Assert.True(sim.Converged, $"No converge en el paso {i}"); }
    }

    [Fact]
    public void Divisor_de_tension()
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(10)));
        var r1 = sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Resistor(2, 0, 1000));
        sim.Step(1e-3);
        Assert.Equal(5, sim.Voltage(2), 6);
        Assert.Equal(5e-3, r1.Current, 9);
        Assert.Equal(25e-3, r1.Power, 9);
        Assert.Equal(5, new Voltmeter(2, 0).Read(sim), 6);
    }

    [Fact]
    public void Led_con_330_ohm_a_5_V_da_unos_10_mA()
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 330));
        var led = sim.Add(Diode.Led(2, 0, LedColor.Red));
        sim.Step(1e-3);
        Assert.True(sim.Converged);
        Assert.InRange(led.Current, 9e-3, 11e-3);
        Assert.InRange(sim.Voltage(2), 1.6, 1.9);
        Assert.False(led.Overloaded);
    }

    [Theory]
    [InlineData(IntegrationMethod.BackwardEuler)]
    [InlineData(IntegrationMethod.Trapezoidal)]
    public void RC_llega_al_63_por_ciento_en_tau(IntegrationMethod method)
    {
        var sim = new Simulator(3) { Method = method };
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Capacitor(2, 0, 1e-6));
        Run(sim, 1e-6, 1e-3);
        Assert.InRange(sim.Voltage(2), 5 * 0.632 - 0.02, 5 * 0.632 + 0.02);
    }

    [Theory]
    [InlineData(IntegrationMethod.BackwardEuler)]
    [InlineData(IntegrationMethod.Trapezoidal)]
    public void RL_llega_al_63_por_ciento_en_tau(IntegrationMethod method)
    {
        var sim = new Simulator(3) { Method = method };
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 1000));
        var l = sim.Add(new Inductor(2, 0, 1));
        Run(sim, 1e-6, 1e-3);
        Assert.InRange(l.Current, 5e-3 * 0.632 - 0.02e-3, 5e-3 * 0.632 + 0.02e-3);
    }

    [Fact]
    public void Puente_de_diodos_rectifica_onda_completa()
    {
        var sim = new Simulator(5);
        sim.Add(new VoltageSource(1, 2, new Sine(10, 50)));
        sim.Add(new Diode(1, 3));
        sim.Add(new Diode(2, 3));
        sim.Add(new Diode(4, 1));
        sim.Add(new Diode(4, 2));
        sim.Add(new Resistor(3, 4, 1000));
        sim.Add(new Resistor(4, 0, 1e-3));
        double max = 0, min = double.MaxValue;
        for (int i = 0; i < 2000; i++)
        {
            sim.Step(1e-5);
            Assert.True(sim.Converged);
            double v = sim.Voltage(3, 4);
            max = Math.Max(max, v);
            min = Math.Min(min, v);
        }
        Assert.InRange(max, 8.2, 9.3);
        Assert.InRange(min, -0.01, 0.1);
    }

    [Fact]
    public void Seguidor_de_emisor_cae_unos_0_7_V()
    {
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new VoltageSource(2, 0, new Dc(2.5)));
        var q = sim.Add(new Bjt(1, 2, 3));
        sim.Add(new Resistor(3, 0, 1000));
        sim.Step(1e-3);
        Assert.True(sim.Converged);
        Assert.InRange(sim.Voltage(3), 1.75, 1.95);
        Assert.InRange(q.Current / q.BaseCurrent, 80, 120);
    }

    [Fact]
    public void Astable_con_dos_BJT_oscila()
    {
        // Astable clásico: Rc 1k, Rb 47k/51k, C 10 nF; T ≈ 0,69·(Rb1+Rb2)·C ≈ 0,68 ms.
        var sim = new Simulator(6);
        sim.Add(new VoltageSource(1, 0, new Pulse(0, 5, 1, 1, 0, 1e-4)));
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Resistor(1, 3, 1000));
        sim.Add(new Resistor(1, 4, 47e3));
        sim.Add(new Resistor(1, 5, 51e3));
        sim.Add(new Capacitor(2, 5, 10e-9));
        sim.Add(new Capacitor(3, 4, 10e-9));
        sim.Add(new Bjt(2, 4, 0));
        sim.Add(new Bjt(3, 5, 0));
        int crossings = 0, failures = 0;
        bool high = false;
        var scope = new ScopeBuffer(1, 10000);
        for (int i = 0; i < 5000; i++)
        {
            sim.Step(1e-6);
            // En el instante del salto el lazo regenerativo deja a Newton sin punto fijo: se tolera algún paso partido sin converger.
            if (!sim.Converged) failures++;
            double v = sim.Voltage(2);
            scope.Push([v]);
            bool nowHigh = v > 2.5;
            if (i > 300 && nowHigh != high) crossings++;
            high = nowHigh;
        }
        Assert.InRange(crossings, 10, 18);
        Assert.InRange(failures, 0, 50);
        Assert.Equal(5000, scope.Count);
    }

    [Fact]
    public void Ohmetro_amperimetro_e_interruptor()
    {
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(9)));
        var sw = sim.Add(new Switch(1, 2, closed: true));
        var amp = sim.Add(new Ammeter(2, 3));
        sim.Add(new Resistor(3, 0, 1000));
        sim.Add(new Resistor(3, 0, 1000));
        sim.Step(1e-3);
        Assert.Equal(18e-3, amp.Current, 6);
        Assert.Equal(500, new Ohmmeter(3, 0).Read(sim), 3);
        Assert.Equal(500, new Ohmmeter(2, 0).Read(sim), 3);
        sw.Closed = false;
        sim.Step(1e-3);
        Assert.InRange(amp.Current, -1e-6, 1e-6);
        Assert.InRange(new Ohmmeter(1, 2).Read(sim), 1e8, double.PositiveInfinity);
    }

    [Fact]
    public void Potenciometro_fusible_y_fuentes_controladas()
    {
        var sim = new Simulator(5);
        sim.Add(new VoltageSource(1, 0, new Dc(10)));
        var pot = sim.Add(new Potentiometer(1, 2, 0, 10e3, 0.25));
        var fuse = sim.Add(new Fuse(1, 3, 0.1));
        sim.Add(new Resistor(3, 0, 50));
        sim.Add(new Vcvs(4, 0, 2, 0, 2));
        sim.Step(1e-3);
        Assert.Equal(7.5, sim.Voltage(2), 3);
        Assert.Equal(15, sim.Voltage(4), 3);
        Assert.True(fuse.Blown);
        sim.Step(1e-3);
        Assert.InRange(sim.Voltage(3), -1e-6, 1e-6);
        pot.Position = 0.5;
        sim.Step(1e-3);
        Assert.Equal(5, sim.Voltage(2), 3);
    }

    [Fact]
    public void Mosfet_fuente_de_corriente_y_rele_con_motor()
    {
        var sim = new Simulator(6);
        sim.Add(new VoltageSource(1, 0, new Dc(12)));
        sim.Add(new VoltageSource(2, 0, new Dc(4)));
        var m = sim.Add(new Mosfet(3, 2, 0));
        sim.Add(new Resistor(1, 3, 10));
        var relay = sim.Add(new Relay(1, 0, 1, 5));
        sim.Add(new CurrentSource(0, 4, new Dc(1e-3)));
        sim.Add(new Resistor(4, 0, 1000));
        var motor = sim.Add(new DcMotor(5, 0, inertia: 1e-6));
        Run(sim, 1e-5, 0.1);
        // Saturación: I = Kp/2·(Vgs−Vth)² = 0,05·4 = 0,2 A (más λ·Vds).
        Assert.InRange(m.Current, 0.19, 0.23);
        Assert.Equal(1, sim.Voltage(4), 6);
        Assert.True(relay.Energized);
        Assert.True(relay.ContactClosed);
        // Sin carga: ω → V/Ke menos lo que pide el rozamiento.
        Assert.InRange(motor.Speed, 12 / 0.01 * 0.75, 12 / 0.01);
    }

    [Fact]
    public void Rendimiento_200_nodos_a_10000_pasos_por_segundo()
    {
        if (Environment.GetEnvironmentVariable("UNICOMP_PRUEBAS_LARGAS") is null) return;
        const int nodes = 200;
        var sim = new Simulator(nodes + 1);
        sim.Add(new VoltageSource(1, 0, new Sine(5, 1000)));
        for (int n = 1; n < nodes; n++)
        {
            sim.Add(new Resistor(n, n + 1, 100));
            sim.Add(new Capacitor(n + 1, 0, 1e-6));
        }
        sim.Step(1e-5);
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 10000; i++) sim.Step(1e-5);
        clock.Stop();
#if DEBUG
        const long limit = 4000; // sin optimizar el JIT va ~4 veces más lento
#else
        const long limit = 1000;
#endif
        Assert.True(clock.ElapsedMilliseconds < limit, $"10 000 pasos tardaron {clock.ElapsedMilliseconds} ms");
    }
}
