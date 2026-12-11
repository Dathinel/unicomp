// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>Fuentes independientes y controladas: valor mantenido, amperímetro y las cuatro fuentes dependientes.</summary>
public class SourcesTests
{
    [Fact]
    public void Fuente_de_continua_mantiene_su_valor_paso_a_paso()
    {
        var sim = new Simulator(2);
        sim.Add(new VoltageSource(1, 0, new Dc(7.5)));
        sim.Add(new Resistor(1, 0, 1000));
        for (int i = 0; i < 10; i++)
        {
            sim.Step(1e-3);
            Assert.Equal(7.5, sim.Voltage(1), 9);
        }
    }

    [Fact]
    public void Fuente_senoidal_cambia_la_tension_en_el_tiempo()
    {
        // 10·sen(2π·50·t): en t = 5 ms (cuarto de periodo) vale el pico, +10 V.
        var sim = new Simulator(2);
        sim.Add(new VoltageSource(1, 0, new Sine(10, 50)));
        sim.Add(new Resistor(1, 0, 1000));
        sim.Step(5e-3);
        Assert.Equal(10, sim.Voltage(1), 6);
    }

    [Fact]
    public void Amperimetro_en_serie_lee_la_corriente_sin_cargar()
    {
        var sim = new Simulator(3);
        var ammeter = sim.Add(new Ammeter(1, 2));
        sim.Add(new Resistor(2, 0, 1000));
        sim.Add(new VoltageSource(1, 0, new Dc(10)));
        sim.Step(1e-3);

        // 10 V / 1 kΩ = 10 mA; el amperímetro es una fuente de 0 V: la tensión no cae en él.
        Assert.Equal(10e-3, ammeter.Current, 9);
        Assert.Equal(10, sim.Voltage(1), 6);
        Assert.Equal(10, sim.Voltage(2), 9);
    }

    [Fact]
    public void Fuente_de_corriente_impone_la_suya()
    {
        var sim = new Simulator(2);
        var source = sim.Add(new CurrentSource(0, 1, new Dc(5e-3)));
        var r = sim.Add(new Resistor(1, 0, 1000));
        sim.Step(1e-3);

        // 5 mA sobre 1 kΩ → 5 V; la corriente de la fuente es la suya.
        Assert.Equal(5, sim.Voltage(1), 6);
        Assert.Equal(5e-3, source.Current, 9);
        Assert.Equal(5e-3, r.Current, 9);
    }

    [Fact]
    public void Vcvs_multiplica_la_tension_de_control()
    {
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(2)));
        sim.Add(new Vcvs(3, 0, 1, 0, gain: 4));
        var r = sim.Add(new Resistor(3, 0, 1000));
        sim.Step(1e-3);

        // V(3) = 4·V(1) = 8 V.
        Assert.Equal(8, sim.Voltage(3), 6);
        Assert.Equal(8e-3, r.Current, 9);
    }

    [Fact]
    public void Vccs_convierte_tension_en_corriente()
    {
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(2)));
        var vccs = sim.Add(new Vccs(0, 3, 1, 0, transconductance: 5e-3));
        sim.Add(new Resistor(3, 0, 100));
        sim.Step(1e-3);

        // I = gm·V(1) = 5 mS·2 V = 10 mA hacia el nodo 3 → V(3) = 10 mA·100 Ω = 1 V.
        Assert.Equal(10e-3, vccs.Current, 9);
        Assert.Equal(1, sim.Voltage(3), 6);
    }

    [Fact]
    public void Cccs_multiplica_la_corriente_de_control()
    {
        var sim = new Simulator(4);
        var control = sim.Add(new VoltageSource(1, 0, new Dc(4)));
        sim.Add(new Resistor(1, 0, 1000));
        var cccs = sim.Add(new Cccs(0, 3, control, gain: 2));
        sim.Add(new Resistor(3, 0, 100));
        sim.Step(1e-3);

        // La fuente entrega 4 mA (el signo de la rama es entrando al +, −4 mA; I(a→b) = Gain·I(control) = −8 mA,
        // es decir 8 mA de b a a: 8 mA por la resistencia de 100 Ω = 0,8 V).
        Assert.Equal(0.8, Math.Abs(sim.Voltage(3)), 6);
        Assert.Equal(8e-3, Math.Abs(cccs.Current), 9);
    }

    [Fact]
    public void Ccvs_convierte_corriente_en_tension()
    {
        var sim = new Simulator(4);
        var control = sim.Add(new VoltageSource(1, 0, new Dc(4)));
        sim.Add(new Resistor(1, 0, 1000));
        sim.Add(new Ccvs(3, 0, control, transresistance: -250));
        sim.Add(new Resistor(3, 0, 100));
        sim.Step(1e-3);

        // I(control) = −4 mA; V(3) = rm·I = −250·(−4 mA) = 1 V.
        Assert.Equal(1, sim.Voltage(3), 6);
    }
}
