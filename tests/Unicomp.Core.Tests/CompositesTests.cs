// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>Compuestos: zener fijando la tensión en inversa, relé con histéresis y motor DC cogiendo velocidad.</summary>
public class CompositesTests
{
    private static void Run(Simulator sim, double dt, int steps)
    {
        for (int i = 0; i < steps; i++) sim.Step(dt);
    }

    [Fact]
    public void Zener_en_inversa_fija_la_tension_en_Vz()
    {
        // 10 V − 1 kΩ − zener de 5,1 V (cátodo arriba): en inversa conduce y fija ≈ 5,1 V;
        // la corriente es (10−5,1)/1k ≈ 4,9 mA.
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(10)));
        sim.Add(new Resistor(1, 2, 1000));
        var z = sim.Add(new Zener(2, 0, 5.1));
        sim.Step(1e-3);
        Assert.True(sim.Converged);

        Assert.InRange(sim.Voltage(2), 5.0, 5.2);
        Assert.InRange(z.Current, 4.6e-3, 5.2e-3);
    }

    [Fact]
    public void Zener_conduce_en_directa_con_corriente_terminal_negativa()
    {
        // Con −10 V en el cátodo es directa del conjunto: el nodo queda a ≈ −0,7 V.
        var rev = new Simulator(3);
        rev.Add(new VoltageSource(1, 0, new Dc(-10)));
        rev.Add(new Resistor(1, 2, 1000));
        var z = rev.Add(new Zener(2, 0, 5.1));
        rev.Step(1e-3);
        Assert.InRange(rev.Voltage(2), -0.8, -0.6);
        Assert.InRange(z.Current, -10e-3, -8e-3);
    }

    [Fact]
    public void Zener_bloqueado_por_debajo_de_Vz_no_conduce()
    {
        // 4 V con un zener de 5,1 V: ni en directa ni en inversa conduce → el nodo cae a 4 V sin corriente.
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(4)));
        sim.Add(new Resistor(1, 2, 1000));
        var z = sim.Add(new Zener(2, 0, 5.1));
        sim.Step(1e-3);

        Assert.Equal(4, sim.Voltage(2), 3);
        Assert.True(Math.Abs(z.Current) < 1e-9, $"por debajo de Vz conduce {z.Current} A");
    }

    [Fact]
    public void Rele_conmuta_al_pasar_la_bobina_su_umbral_y_vuelve_al_soltar()
    {
        // Bobina 70 Ω + 50 mH a 5 V: i(∞) = 71 mA > umbral de 40 mA → se energiza y cierra el contacto;
        // al quitar la alimentación cae por debajo de la mitad del umbral y suelta (histéresis).
        var sim = new Simulator(5);
        var source = sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var relay = sim.Add(new Relay(1, 0, 3, 4));
        Run(sim, 1e-4, 200); // 20 ms >> τ = L/R ≈ 0,71 ms

        Assert.True(relay.Energized);
        Assert.True(relay.ContactClosed);
        Assert.InRange(relay.Current, 60e-3, 80e-3);
        Assert.True(sim.MeasureResistance(3, 4) < 0.01, "el contacto cerrado mide miliohmios");

        source.Waveform = new Dc(0);
        Run(sim, 1e-4, 200);

        Assert.False(relay.Energized);
        Assert.False(relay.ContactClosed);
        Assert.True(sim.MeasureResistance(3, 4) > 1e6, "el contacto abierto mide abierto");
    }

    [Fact]
    public void Motor_coge_velocidad_alimentado_y_no_sin_alimentacion()
    {
        // 6 V sobre el motor (2 Ω, 1 mH, Ke = 0,01): arranca con I grande, gana velocidad y la fem la reduce.
        var sim = new Simulator(2);
        var motor = sim.Add(new DcMotor(1, 0));
        sim.Add(new VoltageSource(1, 0, new Dc(6)));
        Run(sim, 1e-3, 1000); // 1 s: la inercia 1e-5 con par Ke·I llega a régimen

        Assert.True(motor.Speed > 1, $"velocidad {motor.Speed} rad/s");
        Assert.True(motor.Current > 0);
        Assert.True(motor.Torque > 0);

        var idle = new Simulator(2);
        var off = idle.Add(new DcMotor(1, 0));
        idle.Add(new Resistor(1, 0, 1e6));
        idle.Step(1e-3);
        Assert.Equal(0, off.Speed);
        Assert.Equal(0, off.Current, 12);
    }
}
