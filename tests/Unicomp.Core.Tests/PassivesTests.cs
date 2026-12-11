// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>Pasivos: ley de Ohm, divisores, serie/paralelo, C y L con compañero de Norton, interruptor, potenciómetro y fusible.</summary>
public class PassivesTests
{
    private static void Run(Simulator sim, double dt, int steps)
    {
        for (int i = 0; i < steps; i++) { sim.Step(dt); Assert.True(sim.Converged, $"No converge en el paso {i}"); }
    }

    [Fact]
    public void Ley_de_Ohm_12_V_sobre_1_kOhm_dan_12_mA()
    {
        var sim = new Simulator(2);
        sim.Add(new VoltageSource(1, 0, new Dc(12)));
        var r = sim.Add(new Resistor(1, 0, 1000));
        sim.Step(1e-3);

        Assert.Equal(12e-3, r.Current, 6);
        // P = V·I = 12 · 12 mA = 144 mW.
        Assert.Equal(0.144, r.Power, 6);
        Assert.Equal(-0.144, sim.Elements.OfType<VoltageSource>().Single().Power, 6);
    }

    [Fact]
    public void Divisor_9_V_con_1k_y_2k_da_6_V()
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(9)));
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Resistor(2, 0, 2000));
        sim.Step(1e-3);

        // V = 9 · 2k/(1k+2k) = 6 V.
        Assert.Equal(6, sim.Voltage(2), 6);
    }

    [Fact]
    public void Dos_de_1k_en_serie_dan_2k_y_en_paralelo_500()
    {
        var sim = new Simulator(4);
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Resistor(2, 3, 1000));
        // Medida con el circuito apagado: 1k + 1k = 2k.
        Assert.Equal(2000, sim.MeasureResistance(1, 3), 3);

        var par = new Simulator(2);
        par.Add(new Resistor(1, 0, 1000));
        par.Add(new Resistor(1, 0, 1000));
        // 1k || 1k = 500 Ω.
        Assert.Equal(500, par.MeasureResistance(1, 0), 3);
    }

    [Theory]
    [InlineData(IntegrationMethod.BackwardEuler)]
    [InlineData(IntegrationMethod.Trapezoidal)]
    public void Condensador_carga_al_63_por_ciento_en_tau(IntegrationMethod method)
    {
        // RC: a t = RC la tensión exacta es V·(1−e^-1) ≈ 63,2 %. Con dt = RC/100 Euler da
        // (1−1/100)^100 ≈ 0,634 y trapezoidal ≈ 0,632: banda de ±1 % para los dos.
        var sim = new Simulator(3) { Method = method };
        sim.Add(new VoltageSource(1, 0, new Dc(10)));
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Capacitor(2, 0, 1e-3));
        Run(sim, 1e-2, 100); // RC = 1 s

        Assert.InRange(sim.Voltage(2), 10 * 0.622, 10 * 0.642);
    }

    [Fact]
    public void Condensador_con_trapezoidal_termina_cargado_a_la_fuente()
    {
        // A t = 5·RC el condensador está cargado al 99,3 %: con la fuente en continua debe leer Vf.
        var sim = new Simulator(3) { Method = IntegrationMethod.Trapezoidal };
        sim.Add(new VoltageSource(1, 0, new Dc(10)));
        sim.Add(new Resistor(1, 2, 1000));
        var c = sim.Add(new Capacitor(2, 0, 1e-3));
        Run(sim, 1e-2, 800); // 8·RC = 8 s: la carga exacta es 0,9997·Vf (trapezoidal con dt=RC/100 queda un pelín por debajo)

        Assert.InRange(sim.Voltage(2), 9.99, 10.0);
        Assert.True(Math.Abs(c.Current) < 1e-4, $"cargado sigue chupando {c.Current} A");
    }

    [Fact]
    public void Inductor_con_tension_constante_rampa_di_dt_igual_V_sobre_L()
    {
        // Con V fija el compañero de Euler del inductor es exacto: i(n·dt) = V·t/L.
        var sim = new Simulator(2) { Method = IntegrationMethod.BackwardEuler };
        var l = sim.Add(new Inductor(1, 0, 0.5));
        sim.Add(new VoltageSource(1, 0, new Dc(2)));
        Run(sim, 1e-3, 40); // t = 40 ms → i = 2·0,04/0,5 = 0,16 A

        Assert.Equal(0.16, l.Current, 9);
    }

    [Fact]
    public void Interruptor_abierto_no_conduce_y_cerrado_si()
    {
        var sim = new Simulator(2);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var sw = sim.Add(new Switch(1, 0));
        sim.Step(1e-3);
        Assert.True(Math.Abs(sw.Current) < 1e-6, $"abierto conduce {sw.Current} A");

        sw.Closed = true;
        sim.Step(1e-3);
        // Cerrado es 1 mΩ: 5 V / 1 mΩ = 5000 A de corto (así se modela el contacto).
        Assert.True(sw.Current > 1000);
    }

    [Fact]
    public void Potenciometro_a_la_mitad_parte_la_resistencia_en_dos_iguales()
    {
        // Cursor a la mitad de 10 k: A→W = W→B = 5 k; entre A y B siempre 10 k.
        var sim = new Simulator(4);
        sim.Add(new Potentiometer(1, 2, 3, 10000, 0.5));
        Assert.Equal(5000, sim.MeasureResistance(1, 2), 2);
        Assert.Equal(5000, sim.MeasureResistance(2, 3), 2);
        Assert.Equal(10000, sim.MeasureResistance(1, 3), 1);
    }

    [Fact]
    public void Fusible_se_abre_al_superar_su_corriente_nominal()
    {
        var sim = new Simulator(2);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var fuse = sim.Add(new Fuse(1, 0, ratedAmps: 0.5));
        sim.Step(1e-3);
        // 5 V sobre 10 mΩ son 500 A >> 0,5 A: salta y queda en abierto.
        Assert.True(fuse.Blown);
        sim.Step(1e-3);
        Assert.True(Math.Abs(fuse.Current) < 1e-6, $"fundido conduce {fuse.Current} A");
    }
}
