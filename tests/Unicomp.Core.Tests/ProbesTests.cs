// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>Sondas (voltímetro, amperímetro, óhmetro), búfer del osciloscopio y el nodo que no existe.</summary>
public class ProbesTests
{
    [Fact]
    public void Voltimetro_lee_la_tension_entre_los_dos_nodos_que_punta()
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(9)));
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Resistor(2, 0, 2000));
        sim.Step(1e-3);

        // V(2) = 6 V entre 2 y tierra, y 3 V entre la fuente y el punto medio.
        Assert.Equal(6, new Voltmeter(2, 0).Read(sim), 6);
        Assert.Equal(3, new Voltmeter(1, 2).Read(sim), 6);
        Assert.Equal(-3, new Voltmeter(2, 1).Read(sim), 6);
    }

    [Fact]
    public void Amperimetro_y_potencia_cuadran_con_V_por_I()
    {
        var sim = new Simulator(3);
        var ammeter = sim.Add(new Ammeter(1, 2));
        var r = sim.Add(new Resistor(2, 0, 500));
        sim.Add(new VoltageSource(1, 0, new Dc(6)));
        sim.Step(1e-3);

        // I = 6/500 = 12 mA, P disipada en R = 12 mA·6 V = 72 mW; el amperímetro cae 0 V.
        Assert.Equal(12e-3, ammeter.Current, 9);
        Assert.Equal(72e-3, r.Power, 6);
        Assert.Equal(sim.Voltage(2) * r.Current, r.Power, 9); // P = V·I
    }

    [Fact]
    public void Ohmetro_mide_la_resistencia_con_el_circuito_apagado()
    {
        var sim = new Simulator(4);
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Resistor(2, 0, 500));
        // Entre 1 y 0 quedan 1k + 500 = 1500 Ω en serie; el nodo 3 no conecta con nada → abierto.
        Assert.Equal(1500, sim.MeasureResistance(1, 0), 3);
        Assert.Equal(0, sim.MeasureResistance(1, 1), 3);
        Assert.True(sim.MeasureResistance(3, 0) > 1e9, "el nodo suelto mide abierto, no 0");
    }

    [Fact]
    public void Un_nodo_que_no_existe_se_senala_y_no_devuelve_cero()
    {
        var sim = new Simulator(2);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Step(1e-3);

        // Pedir la tensión del nodo 9 en un circuito de 2 nodos es una violación de contrato: se señala, no da un 0 silencioso.
        Assert.Throws<ArgumentOutOfRangeException>(() => new Voltmeter(9, 0).Read(sim));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Voltmeter(-1, 0).Read(sim));
    }

    [Fact]
    public void ScopeBuffer_guarda_en_orden_y_descarta_lo_mas_viejo()
    {
        var buf = new ScopeBuffer(2, 4);
        for (int i = 0; i < 6; i++) buf.Push([i, -i]);

        // Capacidad 4 con 6 escritas: quedan las últimas cuatro, 2 a 5, en orden.
        Assert.Equal(4, buf.Count);
        Assert.Equal(2, buf[0, 0]);
        Assert.Equal(5, buf[0, 3]);
        Assert.Equal(-2, buf[1, 0]);
        Assert.Equal(-5, buf[1, 3]);
        Assert.Throws<ArgumentOutOfRangeException>(() => buf[0, 4]);

        buf.Clear();
        Assert.Equal(0, buf.Count);
    }
}
