// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Arreglos de la revisión de la rama de simulación de la estación: cada prueba fallaba antes de su arreglo.</summary>
public class EstacionRevisionTests
{
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    private static Circuit.Circuit Montaje(IEnumerable<(string Reference, string Id, double? Value)> piezas, params string[][] redes)
    {
        var c = new Circuit.Circuit();
        foreach (var (reference, id, value) in piezas) c.Components.Add(new ComponentInstance(reference, id, value));
        foreach (var red in redes)
            foreach (string p in red.Skip(1)) c.Connect(GuideStep.ParsePin(red[0]), GuideStep.ParsePin(p));
        return c;
    }

    // ---------- Motor ----------

    [Fact]
    public void El_punto_de_operacion_de_un_motor_es_su_regimen_y_no_el_rotor_bloqueado()
    {
        var sim = new Simulator(2);
        var source = sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var motor = sim.Add(new DcMotor(1, 0));
        Assert.True(sim.OperatingPoint());
        // 5 V / (2 Ω + ke²/B = 10 Ω) = 417 mA; bloqueado serían 2,5 A.
        Assert.Equal(5.0 / 12, -source.Current, 1e-4);
        Assert.Equal(0.01 * motor.Current / 1e-5, motor.Speed, 1e-3);
        // La marcha sigue desde ahí sin moverse.
        for (int i = 0; i < 20; i++) sim.Step(1e-4);
        Assert.Equal(5.0 / 12, motor.Current, 1e-3);
    }

    [Fact]
    public void El_ohmetro_no_ve_el_consumo_ni_la_polarizacion_de_un_integrado_sin_alimentar()
    {
        // Divisor de 10 k + 10 k entre 5 V y masa con un LM358 de seguidor colgado: la resistencia de arriba lee 10 k.
        var c = Montaje(
            [("U3", "ESP32_DevKit_38P", null), ("U1", "LM358", null), ("RA", "Resistencia_10k", null), ("RB", "Resistencia_10k", null)],
            ["U3.5V", "U1.8", "RA.1"], ["U3.GND", "U1.4", "RB.2"], ["RA.2", "RB.1", "U1.3"], ["U1.1", "U1.2"]);
        var sim = CircuitAnalysis.Simulation(c, Catalog);
        Assert.Equal(10000, sim.Simulator.MeasureResistance(sim.Nodes.Node(new("RA", "1")), sim.Nodes.Node(new("RA", "2"))), 1.0);
        // Con el comparador tirando de su salida al parar, tampoco queda un camino a masa.
        var comparator = new Simulator(4);
        comparator.Add(new VoltageSource(1, 0, new Dc(5)));
        comparator.Add(new VoltageSource(2, 0, new Dc(1)));
        comparator.Add(new Comparator(1, 0, [(0, 2, 3)], quiescentAmps: 4.5e-4, biasAmps: 2.5e-8));
        comparator.Add(new Resistor(1, 3, 10000));
        for (int i = 0; i < 5; i++) comparator.Step(1e-4);
        Assert.True(comparator.Voltage(3) < 0.1);
        Assert.True(comparator.MeasureResistance(3, 0) > 1e8);
        Assert.True(comparator.MeasureResistance(1, 0) > 1e8);
    }

    [Fact]
    public void Una_fuente_de_2500_V_con_un_LED_converge()
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(2500)));
        sim.Add(new Resistor(1, 2, 100000));
        sim.Add(Diode.Led(2, 0, LedColor.Blue));
        sim.Step(1e-4);
        sim.Step(1e-4);
        Assert.True(sim.Converged);
        Assert.Equal(2500, sim.Voltage(1), 1e-6);
        Assert.InRange(sim.Voltage(2), 2.5, 4.5);
    }

    [Fact]
    public void Un_paso_que_no_converge_no_gasta_mas_vueltas_que_su_presupuesto()
    {
        // 1 mA contra un diodo en inversa: no hay solución; con el paso partido en 127 tramos eran decenas de miles de vueltas.
        var sim = new Simulator(2);
        sim.Add(new CurrentSource(0, 1, new Dc(-1e-3)));
        sim.Add(new Diode(1, 0));
        sim.Step(1e-3);
        Assert.False(sim.Converged);
        Assert.Equal(0, sim.Voltage(1), 6);
        Assert.InRange(sim.StepIterations, 1, sim.MaxStepIterations + 4000);
    }

    // ---------- LM358 frente a su macromodelo ----------

    /// <summary>Canal A del LM358 del catálogo: nodo 1 VCC, 2 IN+, 3 IN−, 4 salida; el canal B con las entradas a masa y la salida al aire.</summary>
    private static Simulator Lm358(double vcc, double pos, double? neg, out VoltageSource supply)
    {
        var sim = new Simulator(7);
        supply = sim.Add(new VoltageSource(1, 0, new Dc(vcc)));
        sim.Add(new VoltageSource(2, 0, new Dc(pos)));
        if (neg is double n) sim.Add(new VoltageSource(3, 0, new Dc(n)));
        var pins = new Dictionary<string, int> { ["8"] = 1, ["4"] = 0, ["3"] = 2, ["2"] = neg is null ? 4 : 3, ["1"] = 4, ["5"] = 0, ["6"] = 0, ["7"] = 5 };
        sim.Add(ModuleBehaviors.Create(Catalog.Get("LM358"), p => pins[p], 0)!);
        return sim;
    }

    private static double Asentado(Simulator sim, int node = 4)
    {
        for (int i = 0; i < 300; i++) { sim.Step(1e-4); Assert.True(sim.Converged); }
        return sim.Voltage(node);
    }

    /// <summary>Referencias de ngspice 38 con LM358_NS.lib (simulacion\modelos del proyecto de la estación), punto de operación.</summary>
    [Theory]
    // Saturado abajo en lazo abierto (V− 0,5 V sobre V+) con la carga a un riel: lo fija la corriente que hunde.
    [InlineData(5, 1.0, 1.5, 10000, 5, 0.05548)]
    [InlineData(5, 1.0, 1.5, 1000, 5, 0.18971)]
    [InlineData(5, 1.0, 1.5, 10000, 3.3, 0.04193)]
    // Saturado arriba con la carga a masa, a varias alimentaciones y cargas.
    [InlineData(3.3, 1.5, 1.0, 30000, 0, 2.3004)]
    [InlineData(4.5, 1.5, 1.0, 30000, 0, 3.4913)]
    [InlineData(5, 1.5, 1.0, 30000, 0, 3.9881)]
    [InlineData(12, 1.5, 1.0, 30000, 0, 10.9595)]
    [InlineData(5, 1.5, 1.0, 10000, 0, 3.9569)]
    [InlineData(5, 1.5, 1.0, 2000, 0, 3.8889)]
    [InlineData(5, 1.5, 1.0, 600, 0, 3.7822)]
    [InlineData(12, 1.5, 1.0, 2000, 0, 10.8020)]
    // Seguidor (neg = NaN) cerca de masa, con la carga a masa y a VCC.
    [InlineData(5, 0, double.NaN, 30000, 0, 0.02103)]
    [InlineData(5, 0, double.NaN, 2000, 0, 0.01974)]
    [InlineData(5, 0.05, double.NaN, 30000, 0, 0.05689)]
    [InlineData(5, 0.1, double.NaN, 30000, 0, 0.10273)]
    [InlineData(5, 0, double.NaN, 10000, 5, 0.06417)]
    [InlineData(5, 0, double.NaN, 1000, 5, 0.18978)]
    [InlineData(5, 0.05, double.NaN, 10000, 5, 0.08258)]
    [InlineData(5, 0.1, double.NaN, 10000, 5, 0.11250)]
    [InlineData(5, 1, double.NaN, 10000, 5, 1.00193)]
    public void El_LM358_da_el_nivel_de_su_macromodelo_con_cualquier_carga(double vcc, double pos, double neg, double load, double loadTo, double expected)
    {
        var sim = Lm358(vcc, pos, double.IsNaN(neg) ? null : neg, out _);
        if (loadTo > 0 && loadTo != vcc) { sim.Add(new VoltageSource(6, 0, new Dc(loadTo))); sim.Add(new Resistor(4, 6, load)); }
        else sim.Add(new Resistor(4, loadTo > 0 ? 1 : 0, load));
        Assert.Equal(expected, Asentado(sim), 0.002);
    }

    [Fact]
    public void El_LM358_saturado_abajo_no_baja_de_su_masa()
    {
        // El nodo de ganancia queda en −20 mV; el transistor que hunde no puede llevar la salida por debajo de su riel.
        var alAire = Lm358(5, 1.0, 1.5, out _);
        Assert.InRange(Asentado(alAire), 0, 0.001);
        var aMasa = Lm358(5, 1.0, 1.5, out _);
        aMasa.Add(new Resistor(4, 0, 100000));
        Assert.InRange(Asentado(aMasa), 0, 0.001);
        var pullUp = Lm358(5, 1.0, 1.5, out _);
        pullUp.Add(new Resistor(4, 1, 100000));
        Assert.InRange(Asentado(pullUp), 0, 0.003);
    }

    [Theory]
    // Seguidor de 5 V sobre 47 Ω a 12 V: antes 5,00 V y 106 mA; LM358_NS da 1,83 V y 39 mA.
    [InlineData(12, 5, double.NaN, 47, 0.039)]
    // Salida en corto a masa saturada arriba: antes 216 mA a 12 V y 78 mA a 5 V; LM358_NS 39,2 y 37,6 mA.
    [InlineData(12, 1.5, 1.0, 1, 0.039)]
    [InlineData(5, 1.5, 1.0, 1, 0.038)]
    public void El_LM358_no_entrega_mas_que_su_corriente_de_cortocircuito(double vcc, double pos, double neg, double load, double amps)
    {
        var sim = Lm358(vcc, pos, double.IsNaN(neg) ? null : neg, out _);
        var r = sim.Add(new Resistor(4, 0, load));
        Asentado(sim);
        Assert.Equal(amps, r.Current, 0.003);
    }

    [Fact]
    public void Las_patas_sin_usar_del_LM358_a_masa_no_drenan_mas_que_su_cortocircuito()
    {
        // Con Vos el canal satura arriba contra su propia salida: eran 78 mA de VCC.
        var sim = new Simulator(2);
        var supply = sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var pins = new Dictionary<string, int> { ["8"] = 1, ["4"] = 0, ["3"] = 0, ["2"] = 0, ["1"] = 0, ["5"] = 0, ["6"] = 0, ["7"] = 0 };
        sim.Add(ModuleBehaviors.Create(Catalog.Get("LM358"), p => pins[p], 0)!);
        for (int i = 0; i < 100; i++) sim.Step(1e-4);
        Assert.InRange(-supply.Current, 0.0007, 0.0007 + 2 * 0.0401);
    }

    [Fact]
    public void El_MCP6002_no_entrega_mas_de_23_mA()
    {
        var sim = new Simulator(6);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new VoltageSource(2, 0, new Dc(4)));
        var pins = new Dictionary<string, int> { ["8"] = 1, ["4"] = 0, ["3"] = 2, ["2"] = 4, ["1"] = 4, ["5"] = 0, ["6"] = 5, ["7"] = 5 };
        var def = Catalog.Get("LM358");
        sim.Add(ModuleBehaviors.Create(def with { Electrical = def.Electrical with { Params = new Dictionary<string, double> { ["dropHi"] = 0.025, ["dropLo"] = 0.025, ["isc"] = 0.023, ["isink"] = 0.023 } } }, p => pins[p], 0)!);
        var r = sim.Add(new Resistor(4, 0, 47));
        for (int i = 0; i < 100; i++) sim.Step(1e-4);
        Assert.Equal(0.023, r.Current, 1e-4);
    }

    [Fact]
    public void El_slew_del_operacional_no_mueve_la_curva_del_suelo()
    {
        // La corriente de las uniones es un parámetro propio: con la mitad de slew el seguidor a 0 V sigue en el mismo suelo.
        double Suelo(double inputRange)
        {
            var sim = new Simulator(4);
            sim.Add(new VoltageSource(1, 0, new Dc(5)));
            sim.Add(new OpAmp(0, 2, 2, 0, 0, 3, 1, 0, dropHi: 0.9755, dropLo: -0.0197, ohms: 17.5, vos: 0.002, knee: 0.02585, inputRange: inputRange, idleAmps: 3.84e-5, clampAmps: 1e-4));
            sim.Add(new Resistor(2, 0, 30000));
            for (int i = 0; i < 300; i++) sim.Step(1e-4);
            return sim.Voltage(2);
        }
        Assert.Equal(Suelo(0.1003), Suelo(0.0477), 1e-5);
        Assert.Equal(0.021, Suelo(0.0477), 0.002);
    }

    // ---------- Comparador ----------

    /// <summary>LM393 a 3,3 V con pull-up de 10 k, V− = 1,500 V y V+ desde una fuente detrás de 1 MΩ.</summary>
    private static (Simulator Sim, VoltageSource Vs) ComparadorConFuenteDeUnMega()
    {
        var sim = new Simulator(6);
        sim.Add(new VoltageSource(1, 0, new Dc(3.3)));
        sim.Add(new VoltageSource(2, 0, new Dc(1.5)));
        var vs = sim.Add(new VoltageSource(3, 0, new Dc(0)));
        sim.Add(new Resistor(3, 4, 1e6));
        sim.Add(new Resistor(1, 5, 10000));
        sim.Add(new Comparator(1, 0, [(4, 2, 5)], vos: 0.002, ohmsOn: 40, responseSeconds: 1.3e-6, biasAmps: 2.5e-8, quiescentAmps: 4.5e-4));
        return (sim, vs);
    }

    [Fact]
    public void El_comparador_con_una_fuente_de_alta_impedancia_tiene_un_solo_umbral_y_no_oscila()
    {
        // Con la cola entera cambiando de entrada según la salida, de 1,448 a 1,498 V ningún estado era estable: 5 kHz con continua.
        var (sim, vs) = ComparadorConFuenteDeUnMega();
        bool? previous = null;
        int flips = 0;
        double threshold = 0;
        for (double v = 1.40; v < 1.5501; v += 0.005)
        {
            vs.Waveform = new Dc(v);
            for (int i = 0; i < 20; i++) sim.Step(1e-4);
            bool high = sim.Voltage(5) > 1.65;
            for (int i = 0; i < 20; i++)
            {
                sim.Step(1e-4);
                Assert.True(sim.Voltage(5) > 1.65 == high, $"oscila con {v:0.000} V");
            }
            if (previous is { } p && p != high) { flips++; threshold = v; }
            previous = high;
        }
        Assert.Equal(1, flips);
        // LM393_TI en ngspice (sin Vos): bajo hasta 1,475 V y alto desde 1,480 V; los 2 mV de Vos lo bajan a 1,472 V.
        Assert.InRange(threshold, 1.469, 1.481);
    }

    [Fact]
    public void La_salida_del_LM393_no_hunde_mas_que_su_corriente_de_sumidero()
    {
        // 100 Ω a 5 V contra los 40 Ω de la salida eran 35,7 mA; el LM393 hunde 16 mA.
        var c = Montaje(
            [("U3", "ESP32_DevKit_38P", null), ("U2", "LM393", null), ("RP", "Resistencia_100", null)],
            ["U3.5V", "U2.8", "RP.1"], ["U3.GND", "U2.4", "U2.3"], ["U3.3V3", "U2.2"], ["RP.2", "U2.1"]);
        using var live = new LiveSimulation(Catalog);
        live.Set(c);
        var snap = live.Advance(0.01);
        Assert.True(snap.Converged);
        Assert.Equal(0.016, snap.Current("RP"), 1e-4);
        Assert.Equal(5 - 1.6, snap.Voltage(new PinRef("U2", "1"))!.Value, 0.01);
    }

    [Fact]
    public void El_punto_de_operacion_del_comparador_junto_al_umbral_es_el_mismo_que_el_de_la_marcha()
    {
        foreach (double v in new[] { 1.45, 1.46, 1.49, 1.495 })
        {
            var (sim, vs) = ComparadorConFuenteDeUnMega();
            vs.Waveform = new Dc(v);
            Assert.True(sim.OperatingPoint());
            double op = sim.Voltage(5);
            for (int i = 0; i < 10; i++) sim.Step(1e-4);
            Assert.Equal(op, sim.Voltage(5), 1e-3);
            Assert.Equal(v < 1.47, op < 0.1);
        }
    }
}
