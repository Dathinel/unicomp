// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>
/// Semiconductores contra la física esperada: caída del diodo, corte en inversa, Vf por color de LED, BJT en activa y
/// saturación (NPN y PNP con la polaridad invertida) y MOSFET por debajo y por encima del umbral, en ambos canales.
/// </summary>
public class SemiconductorsTests
{
    [Fact]
    public void Diodo_en_directa_cae_en_la_banda_de_una_union_de_silicio()
    {
        // 5 V − 1 kΩ − diodo: Vd = Vt·ln(I/Is) ≈ 0,02585·ln(4,3 mA/1e-14) ≈ 0,69 V → I ≈ 4,3 mA.
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 1000));
        var d = sim.Add(new Diode(2, 0));
        sim.Step(1e-3);
        Assert.True(sim.Converged);

        Assert.InRange(sim.Voltage(2), 0.6, 0.8);
        Assert.InRange(d.Current, 4.2e-3, 4.4e-3);
    }

    [Fact]
    public void Diodo_en_inversa_conduce_una_corriente_despreciable()
    {
        // −5 V en el ánodo: queda la corriente de saturación (Is = 1e-14 A).
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(-5)));
        sim.Add(new Resistor(1, 2, 1000));
        var d = sim.Add(new Diode(2, 0));
        sim.Step(1e-3);

        Assert.True(Math.Abs(d.Current) < 1e-9, $"En inversa conduce {d.Current} A");
        Assert.Equal(-5, sim.Voltage(2), 6);
    }

    [Fact]
    public void Led_rojo_queda_cerca_de_su_Vf()
    {
        // 5 V − 330 Ω − LED rojo (Vf 1,8 V a 20 mA): a ~10 mA cae ≈1,76 V.
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 330));
        var red = sim.Add(Diode.Led(2, 0, LedColor.Red));
        sim.Step(1e-3);

        Assert.InRange(sim.Voltage(2), 1.5, 2.0);
        Assert.InRange(red.Current, 9e-3, 11e-3);
    }

    // Regresión del bug del tope absoluto de SafeExp (x > 40): con Is minúsculo el punto de trabajo x = ln(I/Is) queda
    // por encima (verde 41,3 · azul 56,8 · blanco 60,7) y el LED convergía abierto a ~5 V sin conducir.
    [Theory]
    [InlineData(LedColor.Red, 1.8)]
    [InlineData(LedColor.Yellow, 2.0)]
    [InlineData(LedColor.Green, 2.2)]
    [InlineData(LedColor.Blue, 3.0)]
    [InlineData(LedColor.White, 3.2)]
    public void Cada_color_de_Led_queda_cerca_de_su_Vf_y_enciende(LedColor color, double vf)
    {
        // 5 V − 330 Ω − LED: a I ≈ 5-10 mA la caída es Vf menos unos 40-70 mV (nvt·ln(I/20 mA) con n = 2).
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 330));
        var led = sim.Add(Diode.Led(2, 0, color));
        sim.Step(1e-3);

        Assert.True(sim.Converged, $"{color} no converge: it={sim.LastIterations} V={sim.Voltage(2)} I={led.Current}");
        Assert.InRange(sim.Voltage(2), vf - 0.3, vf + 0.15);
        Assert.InRange(led.Current, 4e-3, 12e-3);
    }

    [Fact]
    public void Un_diodo_con_Is_minusculo_conduce_de_verdad()
    {
        // El principio del arreglo: el tope se calcula desde la corriente, no desde el exponente. Con Is = 1e-27 el
        // punto de trabajo x = ln(6 mA/1e-27) ≈ 56,9, por encima del viejo tope de 40: conduce miliamperios, no nada.
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 330));
        var d = sim.Add(new Diode(2, 0, saturationAmps: 1e-27, emission: 2));
        sim.Step(1e-3);

        Assert.True(sim.Converged, $"no converge: it={sim.LastIterations} V={sim.Voltage(2)} I={d.Current}");
        // nvt·ln(I/Is) con I ≈ (5−Vd)/330 resuelto a mano: Vd ≈ 2,9 V, I ≈ 6 mA.
        Assert.InRange(sim.Voltage(2), 2.5, 3.3);
        Assert.InRange(d.Current, 4e-3, 8e-3);
    }

    [Fact]
    public void Bjt_npn_en_activa_multiplica_la_base_por_beta()
    {
        // Emisor a tierra, base por 100 kΩ desde 5 V → Ib ≈ (5−0,7)/100k ≈ 43 µA; colector por 500 Ω →
        // si Ic ≈ β·Ib ≈ 4,3 mA, Vc = 5 − 4,3·0,5 ≈ 2,85 V: activa, lejos de saturar.
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(3, 0, new Dc(5)));
        sim.Add(new Resistor(3, 2, 100e3));
        sim.Add(new Resistor(3, 1, 500));
        var q = sim.Add(new Bjt(1, 2, 0, pnp: false, beta: 100));
        sim.Step(1e-3);
        Assert.True(sim.Converged);

        Assert.InRange(q.BaseCurrent, 35e-6, 50e-6);
        Assert.InRange(q.Current / q.BaseCurrent, 90, 110);
        Assert.InRange(sim.Voltage(1), 2, 4);
    }

    [Fact]
    public void Bjt_npn_en_saturacion_tiene_Vce_pequeno_y_no_llega_a_beta_por_Ib()
    {
        // Mismo circuito con base por 10 kΩ → Ib ≈ 0,43 mA y β·Ib ≈ 43 mA imposible con 1 kΩ a 5 V:
        // satura con Vce pequeño e Ic ≈ (5−Vce)/1k ≈ 4,8 mA.
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(3, 0, new Dc(5)));
        sim.Add(new Resistor(3, 2, 10e3));
        sim.Add(new Resistor(3, 1, 1000));
        var q = sim.Add(new Bjt(1, 2, 0, pnp: false, beta: 100));
        sim.Step(1e-3);
        Assert.True(sim.Converged);

        Assert.InRange(sim.Voltage(1), 0, 0.5);
        Assert.True(q.Current < 0.5 * q.Beta * q.BaseCurrent, $"Ic {q.Current} A no debería acercarse a β·Ib");
        Assert.InRange(q.Current, 4e-3, 5e-3);
    }

    [Fact]
    public void Bjt_pnp_conduce_con_la_polaridad_invertida()
    {
        // Espejo del NPN: emisor a +5 V, base por 100 kΩ a tierra (sale Ib ≈ 43 µA), colector por 1 kΩ a tierra:
        // Ic ≈ 4,3 mA sale del colector y Vc ≈ 4,3 V. El mismo circuito con un NPN no conduce.
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(3, 0, new Dc(5)));
        sim.Add(new Resistor(2, 0, 100e3));
        sim.Add(new Resistor(1, 0, 1000));
        var q = sim.Add(new Bjt(1, 2, 3, pnp: true, beta: 100));
        sim.Step(1e-3);
        Assert.True(sim.Converged);

        Assert.True(q.Current < 0, "el PNP saca corriente por el colector");
        Assert.True(q.BaseCurrent < 0, "la base del PNP saca corriente");
        Assert.InRange(Math.Abs(q.Current / q.BaseCurrent), 90, 110);
        Assert.InRange(sim.Voltage(1), 3.5, 4.5);

        var simN = new Simulator(4);
        simN.Add(new VoltageSource(3, 0, new Dc(5)));
        simN.Add(new Resistor(2, 0, 100e3));
        simN.Add(new Resistor(1, 0, 1000));
        var npn = simN.Add(new Bjt(1, 2, 3, pnp: false, beta: 100));
        simN.Step(1e-3);
        Assert.True(Math.Abs(npn.Current) < 1e-6, $"el NPN con polaridad inversa conduce {npn.Current} A");
    }

    [Fact]
    public void Mosfet_canal_n_no_conduce_bajo_el_umbral_y_si_por_encima()
    {
        // Vg = 1 V < Vt = 2 V: Id = 0. Vg = 5 V → vov = 3 V con Rd de 1 kΩ a 5 V queda en triodo con vds bajo.
        var off = new Simulator(4);
        off.Add(new VoltageSource(3, 0, new Dc(5)));
        off.Add(new VoltageSource(2, 0, new Dc(1)));
        off.Add(new Resistor(3, 1, 1000));
        var mOff = off.Add(new Mosfet(1, 2, 0, threshold: 2));
        off.Step(1e-3);
        Assert.True(Math.Abs(mOff.Current) < 1e-9, $"bajo el umbral conduce {mOff.Current} A");

        var on = new Simulator(4);
        on.Add(new VoltageSource(3, 0, new Dc(5)));
        on.Add(new VoltageSource(2, 0, new Dc(5)));
        on.Add(new Resistor(3, 1, 1000));
        var mOn = on.Add(new Mosfet(1, 2, 0, threshold: 2));
        on.Step(1e-3);

        // Triodo con vds ≈ 50 mV: Id ≈ kp·vov·vds ≈ 0,1·3·0,05 ≈ 15 mA acotado por la carga (5 mA máximo);
        // lo que es seguro: conduce miliamperios y el drenador cae cerca de tierra.
        Assert.InRange(mOn.Current, 3e-3, 5.2e-3);
        Assert.InRange(on.Voltage(1), 0, 0.5);
    }

    [Fact]
    public void Mosfet_canal_p_conduce_con_puerta_baja_y_no_con_puerta_alta()
    {
        // Fuente a +5 V, drenador por 1 kΩ a tierra: G a 0 V → vgs = −5 < −Vt conduce; G a 5 V → vgs = 0, cortado.
        var on = new Simulator(4);
        on.Add(new VoltageSource(3, 0, new Dc(5)));
        on.Add(new VoltageSource(2, 0, new Dc(0)));
        on.Add(new Resistor(1, 0, 1000));
        var mOn = on.Add(new Mosfet(1, 2, 3, pChannel: true, threshold: 2));
        on.Step(1e-3);

        Assert.InRange(on.Voltage(1), 4.5, 5.0);
        Assert.True(Math.Abs(mOn.Current) > 1e-3, $"canal P con puerta baja conduce {mOn.Current} A");

        var off = new Simulator(4);
        off.Add(new VoltageSource(3, 0, new Dc(5)));
        off.Add(new VoltageSource(2, 0, new Dc(5)));
        off.Add(new Resistor(1, 0, 1000));
        var mOff = off.Add(new Mosfet(1, 2, 3, pChannel: true, threshold: 2));
        off.Step(1e-3);

        Assert.True(Math.Abs(mOff.Current) < 1e-9, $"canal P con vgs = 0 conduce {mOff.Current} A");
        Assert.Equal(0, off.Voltage(1), 6);
    }
}
