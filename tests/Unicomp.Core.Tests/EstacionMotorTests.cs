// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>Arreglos del motor que destapó la estación meteorológica: punto de operación, continuación cuando Newton no llega, óhmetro sin tope y onda de archivo con búsqueda binaria.</summary>
public class EstacionMotorTests
{
    [Fact]
    public void Punto_de_operacion_deja_el_condensador_cargado_y_la_bobina_con_su_corriente()
    {
        // 5 V − 1 kΩ − nodo 2 con 100 µF y 1 kΩ a masa; y 5 V − 100 Ω − 1 H a masa.
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 1000));
        var c = sim.Add(new Capacitor(2, 0, 100e-6));
        sim.Add(new Resistor(2, 0, 1000));
        sim.Add(new Resistor(1, 3, 100));
        var l = sim.Add(new Inductor(3, 0, 1));

        Assert.True(sim.OperatingPoint());
        Assert.Equal(0, sim.Time);
        Assert.Equal(2.5, sim.Voltage(2), 6);
        Assert.Equal(0, c.Current, 9);
        Assert.Equal(0.05, l.Current, 6);
        // El transitorio sigue desde ahí: nada se mueve.
        for (int i = 0; i < 10; i++) sim.Step(1e-3);
        Assert.Equal(2.5, sim.Voltage(2), 6);
        Assert.Equal(0.05, l.Current, 6);
    }

    [Fact]
    public void Sin_punto_de_operacion_el_transitorio_sigue_arrancando_de_cero()
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Capacitor(2, 0, 100e-6));
        sim.Step(1e-3);
        Assert.InRange(sim.Voltage(2), 0.01, 0.1);
    }

    [Fact]
    public void Punto_de_operacion_fija_el_estado_de_lo_que_conmuta_al_aceptar_el_paso()
    {
        // Relé con la bobina alimentada: en continua ya está atraído y su contacto cerrado enciende la carga.
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var relay = sim.Add(new Relay(1, 0, 1, 2));
        sim.Add(new Resistor(2, 0, 100));
        Assert.True(sim.OperatingPoint());
        Assert.True(relay.Energized);
        Assert.Equal(5, sim.Voltage(2), 2);
    }

    private static (Simulator Sim, Func<int> Edges) Astable()
    {
        // Rb2 un 10 % más alta, como en la validación con ngspice: periodo ≈ 0,7·(R·C + R·C) = 0,15 s.
        var sim = new Simulator(6);
        sim.Add(new VoltageSource(1, 0, new Dc(9)));
        sim.Add(new Resistor(1, 2, 1000));
        sim.Add(new Resistor(1, 3, 1000));
        sim.Add(new Resistor(1, 4, 100e3));
        sim.Add(new Resistor(1, 5, 110e3));
        sim.Add(new Capacitor(2, 5, 1e-6));
        sim.Add(new Capacitor(3, 4, 1e-6));
        sim.Add(new Bjt(2, 4, 0));
        sim.Add(new Bjt(3, 5, 0));
        return (sim, () =>
        {
            int edges = 0;
            bool high = sim.Voltage(2) > 4.5;
            while (sim.Time < 1)
            {
                sim.Step(2e-5);
                Assert.True(sim.Converged);
                if (sim.Voltage(2) > 4.5 != high) { high = !high; edges++; }
            }
            return edges;
        });
    }

    /// <summary>Por esto LiveSimulation no arranca en el punto de operación de fábrica: el de un astable es un equilibrio exacto (los dos
    /// transistores conduciendo) y sin ruido no sale de él, ni con un empujón de microvoltios, porque el integrador implícito amortigua
    /// el modo regenerativo rápido. Desde cero, la propia carga desigual de los condensadores lo arranca.</summary>
    [Fact]
    public void Un_astable_de_dos_BJT_arranca_desde_cero_y_se_queda_quieto_desde_su_punto_de_operacion()
    {
        var (_, fromZero) = Astable();
        Assert.InRange(fromZero(), 10, 16);
        var (sim, fromOperatingPoint) = Astable();
        Assert.True(sim.OperatingPoint());
        Assert.Equal(0, fromOperatingPoint());
    }

    [Fact]
    public void LiveSimulation_arranca_de_cero_de_fabrica_y_en_el_punto_de_operacion_si_se_pide()
    {
        var catalog = Unicomp.Core.Catalog.CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var c = new Unicomp.Core.Circuit.Circuit();
        c.Components.Add(new("V1", "Bateria_9V_clip", 5));
        c.Components.Add(new("R1", "Resistencia_10k"));
        c.Components.Add(new("C1", "Ceramico_100nF", 100e-6));
        c.Connect(new("V1", "VCC"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("C1", "1"));
        c.Connect(new("C1", "2"), new("V1", "GND"));
        using var live = new Unicomp.Core.Editor.LiveSimulation(catalog);
        live.Set(c);
        // τ = 10 kΩ·100 µF = 1 s: a los 10 ms el condensador apenas ha empezado a cargarse.
        Assert.InRange(live.Advance(0.01).Voltage(new Unicomp.Core.Circuit.PinRef("C1", "1"))!.Value, 0.01, 0.1);
        live.StartAtOperatingPoint = true;
        live.Reset();
        Assert.Equal(5, live.Advance(0.01).Voltage(new Unicomp.Core.Circuit.PinRef("C1", "1"))!.Value, 3);
    }

    [Fact]
    public void Un_paso_que_no_converge_conserva_la_solucion_anterior()
    {
        // 1 mA contra un diodo en inversa: la solución está a millones de voltios y Newton avanza 10 V por vuelta.
        var sim = new Simulator(2) { MaxSubdivisions = 0 };
        sim.Add(new CurrentSource(0, 1, new Dc(-1e-3)));
        sim.Add(new Diode(1, 0));
        sim.Step(1e-3);
        Assert.False(sim.Converged);
        // Antes quedaba el último iterado (cientos de voltios); ahora la tensión del paso anterior.
        Assert.Equal(0, sim.Voltage(1), 6);
    }

    [Fact]
    public void El_ohmetro_lee_10_megaohmios_aunque_haya_una_pieza_no_lineal()
    {
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 330));
        sim.Add(Diode.Led(2, 0, LedColor.Red));
        sim.Add(new Resistor(3, 0, 10e6));
        // Con 1 mA de prueba y el recorte de 10 V por vuelta no pasaba de 2 MΩ.
        Assert.InRange(sim.MeasureResistance(3, 0), 9.99e6, 10.01e6);
        // Un LED sin polarizar no conduce: el óhmetro ve solo la resistencia de al lado, no el diodo.
        Assert.True(sim.MeasureResistance(2, 0) > 1e9);
        Assert.Equal(330, sim.MeasureResistance(1, 2), 3);
    }

    [Fact]
    public void Onda_a_trozos_de_un_millon_de_puntos_se_consulta_sin_recorrerla()
    {
        var points = new (double Time, double Value)[1_000_000];
        for (int i = 0; i < points.Length; i++) points[i] = (i * 1e-6, i % 2);
        var wave = new Piecewise(points);
        var clock = Stopwatch.StartNew();
        double sum = 0;
        for (int i = 0; i < 100_000; i++) sum += wave.Value(0.9 + i * 1e-6 + 0.25e-6);
        // Recorrer desde el principio en cada consulta eran 1e11 comparaciones (minutos).
        Assert.True(clock.Elapsed.TotalSeconds < 2, $"tardó {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(50_000, sum, 0);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(0.5, 1.5)]
    [InlineData(1, 2)]
    [InlineData(1.5, 3.5)]
    [InlineData(2, 5)]
    [InlineData(2.5, 7)]
    [InlineData(3, 7)]
    [InlineData(9, 7)]
    public void Onda_a_trozos_interpola_y_un_tiempo_repetido_es_un_escalon(double t, double expected)
    {
        var wave = new Piecewise([(0, 1), (1, 2), (2, 5), (2, 7), (3, 7)]);
        Assert.Equal(expected, wave.Value(t), 9);
    }
}
