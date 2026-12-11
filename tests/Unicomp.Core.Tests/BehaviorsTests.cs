// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Los behaviors de los módulos (Simulation\Behaviors.cs) contra teoría calculada a mano y contra el despacho por
/// electrical.behavior en CircuitAnalysis con un catálogo mínimo local.</summary>
public class BehaviorsTests
{
    private static readonly Vector3 Down = new(0, -1, 0);

    private static PinDefinition Dip(string name, PinRole role = PinRole.Passive, double? nomV = null, double? maxV = null) =>
        new(name, PinKind.Leg, new(0, 0, 0), Down, Role: role, NominalVoltage: nomV, MaxVoltage: maxV);

    private static ComponentDefinition Module(string id, string behavior, PinDefinition[] pins, double value = 0, double maxI = 0, string[][]? bonds = null) =>
        new(id, id, "modulos", "U", pins, new(ElectricalModel.Module, value, 0, maxI, Behavior: behavior), new(SymbolKind.Module)) { Bonds = bonds };

    private static ComponentCatalog Catalog()
    {
        var t = TestCatalog.Create();
        var rgb = Module("led_rgb", "rgb-led",
            [Dip("R", PinRole.Anode), Dip("G", PinRole.Anode), Dip("B", PinRole.Anode), Dip("C", PinRole.Cathode)], maxI: 0.02);
        var seg = Module("display_7seg", "seven-segment",
            [.. Enumerable.Range(1, 10).Select(n => Dip(n.ToString(System.Globalization.CultureInfo.InvariantCulture), n is 3 or 8 ? PinRole.Anode : PinRole.Cathode))],
            maxI: 0.02, bonds: [["3", "8"]]);
        var ldo = Module("regulador_7805", "ldo",
            [Dip("IN", PinRole.PowerIn, maxV: 35), Dip("GND", PinRole.Ground), Dip("OUT", PinRole.PowerOut, nomV: 5)], value: 5);
        var buck = Module("buck_lm2596", "buck",
            [Dip("IN+", PinRole.PowerIn, maxV: 40), Dip("IN-", PinRole.Ground), Dip("OUT+", PinRole.PowerOut, nomV: 5), Dip("OUT-", PinRole.Ground)],
            value: 5, maxI: 3, bonds: [["IN-", "OUT-"]]);
        var xor = Module("74hc86", "xor-gate",
            [.. Enumerable.Range(1, 14).Select(n => Dip(n.ToString(System.Globalization.CultureInfo.InvariantCulture),
                n switch { 14 => PinRole.PowerIn, 7 => PinRole.Ground, 3 or 6 or 8 or 11 => PinRole.Output, _ => PinRole.Input }))]);
        var l298 = Module("L298N", "hbridge",
            [Dip("12V", PinRole.PowerIn), Dip("GND", PinRole.Ground), Dip("5V", PinRole.PowerOut, nomV: 5), Dip("ENA", PinRole.Input), Dip("ENB", PinRole.Input),
             Dip("IN1", PinRole.Input), Dip("IN2", PinRole.Input), Dip("IN3", PinRole.Input), Dip("IN4", PinRole.Input),
             Dip("OUT1", PinRole.Output), Dip("OUT2", PinRole.Output), Dip("OUT3", PinRole.Output), Dip("OUT4", PinRole.Output)], maxI: 2);
        var l293 = Module("L293D", "hbridge",
            [.. Enumerable.Range(1, 16).Select(n => Dip(n.ToString(System.Globalization.CultureInfo.InvariantCulture),
                n switch { 16 or 8 => PinRole.PowerIn, 4 or 5 or 12 or 13 => PinRole.Ground, 3 or 6 or 11 or 14 => PinRole.Output, _ => PinRole.Input }))],
            maxI: 0.6, bonds: [["4", "5", "12", "13"]]);
        var tb = Module("TB6612FNG", "hbridge",
            [Dip("VM", PinRole.PowerIn), Dip("VCC", PinRole.PowerIn), Dip("GND_L", PinRole.Ground), Dip("GND_P", PinRole.Ground), Dip("GND_P2", PinRole.Ground),
             Dip("STBY", PinRole.Input), Dip("PWMA", PinRole.Input), Dip("PWMB", PinRole.Input),
             Dip("AIN1", PinRole.Input), Dip("AIN2", PinRole.Input), Dip("BIN1", PinRole.Input), Dip("BIN2", PinRole.Input),
             Dip("AO1", PinRole.Output), Dip("AO2", PinRole.Output), Dip("BO1", PinRole.Output), Dip("BO2", PinRole.Output)],
            maxI: 1.2, bonds: [["GND_L", "GND_P", "GND_P2"]]);
        return new ComponentCatalog(1,
            [t.Get("fuente_dc"), t.Get("resistencia_330"), t.Get("led_5mm_rojo"), t.Get("esp32_devkit_30p"), t.Get("fc-51"), rgb, seg, ldo, buck, xor, l298, l293, tb]);
    }

    private static void Run(Simulator sim, double dt, int steps)
    {
        for (int i = 0; i < steps; i++) sim.Step(dt);
    }

    // ---------- despacho por CircuitAnalysis ----------

    [Fact]
    public void Rgb_led_cada_canal_conduce_a_traves_de_su_resistencia()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("V1", "fuente_dc"));
        c.Components.Add(new("L1", "led_rgb"));
        c.Components.Add(new("R1", "resistencia_330"));
        c.Components.Add(new("R2", "resistencia_330"));
        c.Components.Add(new("R3", "resistencia_330"));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("L1", "R"));
        c.Connect(new("V1", "+"), new("R2", "1"));
        c.Connect(new("R2", "2"), new("L1", "G"));
        c.Connect(new("V1", "+"), new("R3", "1"));
        c.Connect(new("R3", "2"), new("L1", "B"));
        c.Connect(new("L1", "C"), new("V1", "-"));
        var s = CircuitAnalysis.Simulation(c, Catalog());
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        // i ≈ (5−vd)/330 con vd = Vf + 0,0517·ln(i/0,02) a mano: R ≈ 9,2 mA, G ≈ 8,9 mA, B ≈ 6,2 mA (Vf 2,0/2,1/3,0).
        var rgb = Assert.IsType<RgbLed>(s.Elements["L1"]);
        Assert.Equal(3, rgb.Parts.Count);
        Assert.InRange(rgb.Parts[0].Current, 9.0e-3, 9.4e-3);
        Assert.InRange(rgb.Parts[1].Current, 8.7e-3, 9.1e-3);
        Assert.InRange(rgb.Parts[2].Current, 6.0e-3, 6.5e-3);
    }

    [Fact]
    public void Display_7seg_enciende_solo_el_segmento_con_cathode_a_tierra()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("V1", "fuente_dc"));
        c.Components.Add(new("U1", "display_7seg"));
        c.Components.Add(new("R1", "resistencia_330"));
        c.Connect(new("V1", "+"), new("U1", "3"));   // ánodo común (3 y 8 van unidos por bonds)
        c.Connect(new("V1", "+"), new("U1", "8"));
        c.Connect(new("U1", "7"), new("R1", "1"));   // pin 7 = segmento A
        c.Connect(new("R1", "2"), new("V1", "-"));
        var s = CircuitAnalysis.Simulation(c, Catalog());
        s.Simulator.Step(1e-3);
        var seg = Assert.IsType<SevenSegment>(s.Elements["U1"]);
        // Partes en orden E, D, C, DP, B, A, F, G: el segmento A es la sexta (índice 5), Vf 2,0 → ≈ 9,2 mA.
        Assert.Equal(8, seg.Parts.Count);
        Assert.InRange(seg.Parts[5].Current, 9.0e-3, 9.4e-3);
        foreach (var (p, i) in seg.Parts.Select((p, i) => (p, i)))
            if (i != 5) Assert.True(Math.Abs(p.Current) < 1e-9, $"segmento {i} conduce {p.Current} A");
    }

    [Fact]
    public void Regulador_7805_despacha_un_ldo_y_no_una_fuente_rigida()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("V1", "fuente_dc", Value: 12));
        c.Components.Add(new("U1", "regulador_7805"));
        c.Components.Add(new("R1", "resistencia_330", Value: 1000));
        c.Connect(new("V1", "+"), new("U1", "IN"));
        c.Connect(new("V1", "-"), new("U1", "GND"));
        c.Connect(new("U1", "OUT"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("V1", "-"));
        var s = CircuitAnalysis.Simulation(c, Catalog());
        s.Simulator.Step(1e-3);
        Assert.IsType<Ldo>(s.Elements["U1"]);
        int vOut = s.Nodes.Node(new("U1", "OUT"));
        // Con carga de 1 kΩ: i = 5 mA; caída del modelo 0,2 Ω·5 mA ≈ 1 mV → ≈ 4,999 V; la fuente consume ≈ 10 mA (5 de carga + 5 en vacío).
        Assert.InRange(s.Simulator.Voltage(vOut), 4.9, 5.01);
        Assert.InRange(s.Elements["V1"].Current, -11e-3, -9e-3);
        Assert.InRange(s.Elements["R1"].Current, 4.9e-3, 5.01e-3);
    }

    [Fact]
    public void Buck_alimenta_el_esp32_con_su_propio_modelo_y_marca_la_red_alimentada()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("V1", "fuente_dc", Value: 12));
        c.Components.Add(new("B1", "buck_lm2596"));
        c.Components.Add(new("U1", "esp32_devkit_30p"));
        c.Components.Add(new("R1", "resistencia_330", Value: 100));
        c.Components.Add(new("R2", "resistencia_330", Value: 100));
        c.Connect(new("V1", "+"), new("B1", "IN+"));
        c.Connect(new("V1", "-"), new("B1", "IN-"));
        c.Connect(new("B1", "OUT+"), new("U1", "VIN"));
        c.Connect(new("B1", "OUT-"), new("U1", "GND"));
        c.Connect(new("U1", "3V3"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("U1", "GND"));
        c.Connect(new("B1", "OUT+"), new("R2", "1"));
        c.Connect(new("R2", "2"), new("B1", "OUT-"));
        var s = CircuitAnalysis.Simulation(c, Catalog());
        s.Simulator.Step(1e-3);
        Assert.IsType<Buck>(s.Elements["B1"]);
        // La red 3V3 quedó alimentada por propagación en punto fijo (el buck no recibe la fuente rígida de 5 V).
        Assert.InRange(s.Elements["R1"].Current, 30e-3, 36e-3);
        int vOut = s.Nodes.Node(new("B1", "OUT+"));
        Assert.InRange(s.Simulator.Voltage(vOut), 4.9, 5.01);
        // Y el buck consume Pout/(0,9·Vin): con R2 = 100 Ω, Pout ≈ 5·0,05 = 0,25 W → ≈ 23 mA por IN+.
        Assert.InRange(s.Elements["B1"].Current, 15e-3, 32e-3);
    }

    [Fact]
    public void Modulo_sin_behavior_queda_inerte_como_antes()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("U1", "fc-51"));
        var s = CircuitAnalysis.Simulation(c, Catalog());
        Assert.DoesNotContain("U1", s.Elements.Keys);
    }

    // ---------- LDO ----------

    [Theory]
    [InlineData(12, 4.99, 5.001)]   // regulando: clamp(12−2,0,5) = 5 menos la caída de 0,2 Ω
    [InlineData(6, 3.9, 4.01)]      // dropout: 6−2 = 4
    [InlineData(1.5, -0.05, 0.05)]  // por debajo de la caída: apagado
    public void Ldo_sigue_la_curva_clamp_con_carga_de_1k(double vin, double min, double max)
    {
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(vin)));
        sim.Add(new Ldo(1, 0, 2, limitAmps: 1, ohms: 0.2));
        sim.Add(new Resistor(2, 0, 1000));
        sim.Step(1e-3);
        Assert.True(sim.Converged);
        Assert.InRange(sim.Voltage(2), min, max);
    }

    [Fact]
    public void Ldo_limita_a_un_amperio_y_drena_5_mA_en_vacio()
    {
        // Carga de 2 Ω: sin límite pediría 2,5 A → el 7805 la recorta a ≈ 1 A y la salida cae a ≈ 2 V.
        // El recorte se decide al aceptar el paso: uno para pedirla y otro para sellarla.
        var sim = new Simulator(3);
        sim.Add(new VoltageSource(1, 0, new Dc(12)));
        var ldo = sim.Add(new Ldo(1, 0, 2, limitAmps: 1, ohms: 0.2));
        sim.Add(new Resistor(2, 0, 2));
        Run(sim, 1e-3, 3);
        Assert.InRange(sim.Voltage(2), 1.8, 2.2);
        Assert.InRange(ldo.Current, 0.9, 1.1);
        // Sin carga entran solo los ≈ 5 mA de reposo.
        var idle = new Simulator(3);
        var src = idle.Add(new VoltageSource(1, 0, new Dc(12)));
        idle.Add(new Ldo(1, 0, 2, limitAmps: 1, ohms: 0.2));
        idle.Add(new Resistor(2, 0, 1e6));
        idle.Step(1e-3);
        Assert.InRange(-src.Current, 4e-3, 6.5e-3);
        Assert.InRange(idle.Voltage(2), 4.9, 5.01);
    }

    // ---------- Buck ----------

    [Fact]
    public void Buck_regula_5_V_y_la_entrada_absorbe_P_sobre_0_9_Vin()
    {
        // Carga de 10 Ω a ≈5 V: I≈0,5 A, Pout≈2,5 W → Iin ≈ 2,5/(0,9·12) ≈ 0,23 A.
        var sim = new Simulator(4);
        var src = sim.Add(new VoltageSource(1, 0, new Dc(12)));
        sim.Add(new Buck(1, 0, 2, 0, vset: 5, limitAmps: 3));
        sim.Add(new Resistor(2, 0, 10));
        Run(sim, 1e-3, 3);
        Assert.InRange(sim.Voltage(2), 4.85, 5.0);
        Assert.InRange(-src.Current, 0.20, 0.26);
    }

    [Fact]
    public void Buck_cae_a_vin_menos_1_2_por_debajo_del_ajuste()
    {
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Buck(1, 0, 2, 0, vset: 5, limitAmps: 3));
        sim.Add(new Resistor(2, 0, 10));
        sim.Step(1e-3);
        Assert.InRange(sim.Voltage(2), 3.7, 3.81); // min(5, 5−1,2) = 3,8 menos la caída
    }

    // ---------- lógica ----------

    [Fact]
    public void Schmitt_guarda_histeresis_entre_sus_dos_umbrales()
    {
        // Vcc = 5 V: VT+ = 2,75 V y VT− = 1,75 V; la salida invierte al cruzar cada uno.
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var inv = sim.Add(new SchmittInverters(1, 0, [2], [3]));
        var vin = sim.Add(new VoltageSource(2, 0, new Dc(0)));
        sim.Add(new Resistor(3, 0, 1e5));
        Run(sim, 1e-3, 2);
        Assert.True(sim.Voltage(3) > 4.9, $"entrada baja → {sim.Voltage(3)} V");
        vin.Waveform = new Dc(2.5);
        Run(sim, 1e-3, 2);
        Assert.True(sim.Voltage(3) > 4.9, "entre umbrales mantiene el alto");
        vin.Waveform = new Dc(3);
        Run(sim, 1e-3, 2);
        Assert.True(sim.Voltage(3) < 0.1, $"por encima de VT+ → {sim.Voltage(3)} V");
        vin.Waveform = new Dc(2.5);
        Run(sim, 1e-3, 2);
        Assert.True(sim.Voltage(3) < 0.1, "entre umbrales sigue baja");
        vin.Waveform = new Dc(1.5);
        Run(sim, 1e-3, 2);
        Assert.True(sim.Voltage(3) > 4.9, $"por debajo de VT− → {sim.Voltage(3)} V");
        Assert.True(inv.Current < 1e-3, "sin carga no circula corriente");
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 5, true)]
    [InlineData(5, 0, true)]
    [InlineData(5, 5, false)]
    public void Xor_sigue_la_tabla_de_verdad(double a, double b, bool high)
    {
        var sim = new Simulator(5);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new XorGates(1, 0, [(2, 3, 4)]));
        sim.Add(new VoltageSource(2, 0, new Dc(a)));
        sim.Add(new VoltageSource(3, 0, new Dc(b)));
        sim.Add(new Resistor(4, 0, 1e5));
        Run(sim, 1e-3, 3); // el estado se evalúa al aceptar: un paso para leer, otro para sellar
        Assert.True(sim.Converged);
        if (high) Assert.True(sim.Voltage(4) > 4.9, $"XOR({a},{b}) = {sim.Voltage(4)} V");
        else Assert.True(sim.Voltage(4) < 0.1, $"XOR({a},{b}) = {sim.Voltage(4)} V");
    }

    [Fact]
    public void Circuit_despacha_la_xor_por_su_behavior()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("V1", "fuente_dc"));
        c.Components.Add(new("U1", "74hc86"));
        c.Connect(new("V1", "+"), new("U1", "14"));
        c.Connect(new("V1", "+"), new("U1", "1"));
        c.Connect(new("V1", "-"), new("U1", "7"));
        c.Connect(new("V1", "-"), new("U1", "2"));
        var s = CircuitAnalysis.Simulation(c, Catalog());
        Run(s.Simulator, 1e-3, 3);
        Assert.IsType<XorGates>(s.Elements["U1"]);
        // XOR(5, 0) = 1 en el pin 3.
        Assert.True(s.Simulator.Voltage(s.Nodes.Node(new("U1", "3"))) > 4.9);
    }

    // ---------- optoacoplador ----------

    [Fact]
    public void Opto_drena_la_salida_solo_con_la_entrada_encendida()
    {
        // Canal suelto: colector a 12 V por 1 kΩ. Entrada apagada → ≈12 V; encendida → 12·80/1080 ≈ 0,89 V.
        var sim = new Simulator(4);
        sim.Add(new VoltageSource(1, 0, new Dc(12)));
        sim.Add(new Resistor(1, 3, 1000));
        var sw = sim.Add(new OptoSwitch(2, 3, 0));
        var vin = sim.Add(new VoltageSource(2, 0, new Dc(0)));
        sim.Step(1e-3);
        Assert.False(sw.On);
        Assert.InRange(sim.Voltage(3), 11.9, 12.1);
        vin.Waveform = new Dc(2.5);
        sim.Step(1e-3);
        Assert.True(sw.On);
        Assert.InRange(sim.Voltage(3), 0.7, 1.1);
    }

    [Fact]
    public void Optocouplers_integra_el_led_de_entrada_con_su_resistencia()
    {
        // El compuesto: 5 V → 330 Ω → IN: por el LED (Vf 1,15 + 68 Ω) caen ≈ 9-10 mA → OUT drena a ≈0,9 V.
        var sim = new Simulator(5);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Resistor(1, 2, 330));
        sim.Add(new VoltageSource(3, 0, new Dc(12)));
        sim.Add(new Resistor(3, 4, 1000));
        var pc = sim.Add(new Optocouplers(0, [(2, 4)]));
        Run(sim, 1e-3, 3);
        var led = Assert.IsType<Diode>(pc.Parts[1]);
        Assert.InRange(led.Current, 8e-3, 11e-3);
        Assert.True(Assert.IsType<OptoSwitch>(pc.Parts[2]).On);
        Assert.InRange(sim.Voltage(4), 0.7, 1.1);
    }

    // ---------- puentes H ----------

    [Fact]
    public void L298n_sigue_sus_entradas_con_la_saturacion_bipolar()
    {
        var sim = new Simulator(8);
        sim.Add(new VoltageSource(1, 0, new Dc(12)));
        sim.Add(new HBridge(1, 0, vcc: -1, stby: -1, aux: 7,
            [new(2, -1, 3, 4, 5, 6)], satHi: 1.35, satLo: 1.2, ohms: 0.5, limitAmps: 2, inputVolts: 2, HBridgeStyle.Bipolar));
        sim.Add(new VoltageSource(2, 0, new Dc(5)));           // ENA
        sim.Add(new VoltageSource(3, 0, new Dc(5)));           // IN1 alto
        var i2 = sim.Add(new VoltageSource(4, 0, new Dc(0)));  // IN2 bajo
        Run(sim, 1e-3, 3);
        // OUT1 = 12−1,35 = 10,65; OUT2 = 1,2; el 5V auxiliar regula.
        Assert.InRange(sim.Voltage(5), 10.6, 10.7);
        Assert.InRange(sim.Voltage(6), 1.15, 1.25);
        Assert.InRange(sim.Voltage(7), 4.9, 5.01);
        // Motor de 10 Ω entre OUT1 y OUT2: I = (10,65−1,2)/(10+1) ≈ 0,86 A y las salidas caen por su resistencia.
        sim.Add(new Resistor(5, 6, 10));
        Run(sim, 1e-3, 3);
        Assert.InRange(sim.Voltage(5), 10.0, 10.4);
        Assert.InRange(sim.Voltage(6), 1.5, 1.8);
        // Las dos entradas altas → las dos salidas al riel alto (freno).
        i2.Waveform = new Dc(5);
        Run(sim, 1e-3, 3);
        Assert.InRange(sim.Voltage(5), 10.6, 10.7);
        Assert.InRange(sim.Voltage(6), 10.6, 10.7);
    }

    [Fact]
    public void Puente_en_alta_impedancia_no_arrastra_carga()
    {
        // EN a 0: las salidas quedan en Z y un pull-down las lleva a 0 V.
        var sim = new Simulator(8);
        sim.Add(new VoltageSource(1, 0, new Dc(12)));
        sim.Add(new HBridge(1, 0, vcc: -1, stby: -1, aux: -1,
            [new(2, -1, 3, 4, 5, 6)], satHi: 1.35, satLo: 1.2, ohms: 0.5, limitAmps: 2, inputVolts: 2, HBridgeStyle.Bipolar));
        sim.Add(new VoltageSource(2, 0, new Dc(0)));   // EN apagado
        sim.Add(new VoltageSource(3, 0, new Dc(5)));
        sim.Add(new VoltageSource(4, 0, new Dc(5)));
        sim.Add(new Resistor(5, 0, 1000));
        Run(sim, 1e-3, 3);
        Assert.InRange(sim.Voltage(5), -0.05, 0.05);
    }

    [Fact]
    public void L293d_y_tb6612_despachan_su_mapa_de_pines()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("V1", "fuente_dc", Value: 12));
        c.Components.Add(new("V2", "fuente_dc", Value: 5));
        c.Components.Add(new("U1", "L293D"));
        c.Connect(new("V1", "+"), new("U1", "8"));    // VM
        c.Connect(new("V2", "+"), new("U1", "16"));   // VCC lógica
        c.Connect(new("V2", "+"), new("U1", "1"));    // EN
        c.Connect(new("V2", "+"), new("U1", "2"));    // IN1 alto, IN2 queda al aire (0)
        c.Connect(new("V1", "-"), new("U1", "4"));
        c.Connect(new("V2", "-"), new("U1", "4"));
        var s = CircuitAnalysis.Simulation(c, Catalog());
        Run(s.Simulator, 1e-3, 3);
        Assert.IsType<HBridge>(s.Elements["U1"]);
        // Bipolar de 1,3/1,5 V: OUT1 ≈ 10,7 (12−1,3), OUT2 ≈ 1,5.
        Assert.InRange(s.Simulator.Voltage(s.Nodes.Node(new("U1", "3"))), 10.5, 10.9);
        Assert.InRange(s.Simulator.Voltage(s.Nodes.Node(new("U1", "6"))), 1.3, 1.7);

        var t = new Circuit.Circuit();
        t.Components.Add(new("V1", "fuente_dc", Value: 12));
        t.Components.Add(new("V2", "fuente_dc", Value: 5));
        t.Components.Add(new("U1", "TB6612FNG"));
        t.Components.Add(new("R1", "resistencia_330", Value: 10));
        t.Connect(new("V1", "+"), new("U1", "VM"));
        t.Connect(new("V2", "+"), new("U1", "VCC"));
        t.Connect(new("V2", "+"), new("U1", "STBY"));
        t.Connect(new("V2", "+"), new("U1", "PWMA"));
        t.Connect(new("V2", "+"), new("U1", "AIN1"));
        t.Connect(new("V1", "-"), new("U1", "GND_L"));
        t.Connect(new("V2", "-"), new("U1", "GND_L"));
        t.Connect(new("U1", "AO1"), new("R1", "1"));
        t.Connect(new("R1", "2"), new("U1", "AO2"));
        var s2 = CircuitAnalysis.Simulation(t, Catalog());
        Run(s2.Simulator, 1e-3, 3);
        // MOSFET rdsOn 0,5 Ω por lado: I = 12/(10+1) ≈ 1,09 A → AO1 ≈ 11,45, AO2 ≈ 0,55.
        int ao1 = s2.Nodes.Node(new("U1", "AO1")), ao2 = s2.Nodes.Node(new("U1", "AO2"));
        Assert.InRange(s2.Simulator.Voltage(ao1), 11.2, 11.7);
        Assert.InRange(s2.Simulator.Voltage(ao2), 0.35, 0.75);
        Assert.InRange(s2.Elements["R1"].Current, 0.95, 1.2);
    }

    // ---------- 555 ----------

    [Fact]
    public void Ne555_astable_marca_la_frecuencia_y_el_ciclo_de_la_formula()
    {
        // RA = 1 kΩ (VCC→DIS), RB = 10 kΩ (DIS→C), C = 1 µF, TRIG y THR en el condensador:
        // f = 1,44/((RA+2·RB)·C) = 68,6 Hz → T ≈ 14,6 ms; ciclo alto = (RA+RB)/(RA+2·RB) ≈ 52,4 %.
        var sim = new Simulator(8);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new Timer555(1, 0, trig: 2, @out: 3, reset: 4, ctrl: 5, thr: 2, dis: 6));
        sim.Add(new Resistor(1, 6, 1000));
        sim.Add(new Resistor(6, 2, 10000));
        sim.Add(new Capacitor(2, 0, 1e-6));
        const double dt = 1e-4;
        var high = new List<bool>();
        var rises = new List<double>();
        for (int i = 0; i < 4000; i++)
        {
            sim.Step(dt);
            bool h = sim.Voltage(3) > 2.5;
            if (h && high.Count > 0 && !high[^1]) rises.Add(sim.Time);
            high.Add(h);
        }
        Assert.True(rises.Count >= 10, $"solo {rises.Count} subidas");
        double period = (rises[^1] - rises[0]) / (rises.Count - 1);
        Assert.InRange(period, 14.55e-3 * 0.93, 14.55e-3 * 1.07);
        // Ciclo útil en la ventana entre la primera y la última subida.
        int first = (int)Math.Round(rises[0] / dt), last = (int)Math.Round(rises[^1] / dt);
        double duty = high.Skip(first).Take(last - first).Average(h => h ? 1.0 : 0);
        Assert.InRange(duty, 0.50, 0.55);
    }

    [Fact]
    public void Ne555_monoestable_da_un_pulso_de_1_1_rc()
    {
        // R = 10 kΩ (VCC→RC), C = 1 µF; TRIG se dispara con un pulso bajo: T = 1,1·R·C = 11 ms.
        var sim = new Simulator(8);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        var trig = sim.Add(new VoltageSource(3, 0, new Dc(5)));
        var t555 = sim.Add(new Timer555(1, 0, trig: 3, @out: 4, reset: 5, ctrl: 6, thr: 2, dis: 2));
        sim.Add(new Resistor(1, 2, 10000));
        sim.Add(new Capacitor(2, 0, 1e-6));
        const double dt = 2e-4;
        Run(sim, dt, 100); // 20 ms de reposo: OUT baja y DIS mantiene el condensador descargado
        Assert.True(sim.Voltage(4) < 0.5);
        trig.Waveform = new Dc(0);
        Run(sim, dt, 3);   // pulso bajo de 0,6 ms > el instante de comparación
        trig.Waveform = new Dc(5);
        int high = 0;
        for (int i = 0; i < 200; i++)
        {
            sim.Step(dt);
            if (sim.Voltage(4) > 2.5) high++;
        }
        Assert.InRange(high * dt, 10e-3, 12e-3);
        Assert.True(sim.Voltage(4) < 0.5, "el pulso ya acabó y la salida volvió a baja");
        Assert.False(t555.OutputHigh);
    }

    // ---------- op-amp ----------

    [Fact]
    public void Opamp_seguidor_replica_la_entrada()
    {
        // + = 2,5 V, − alambrada a la salida (seguidor): la salida sigue a ~1e-5 de error.
        var sim = new Simulator(5);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new VoltageSource(2, 0, new Dc(2.5)));
        sim.Add(new OpAmp(posA: 2, negA: 3, outA: 3, posB: 0, negB: 0, outB: 4, vcc: 1, gnd: 0));
        sim.Add(new Resistor(3, 0, 1e4));
        Run(sim, 1e-3, 20);
        Assert.InRange(sim.Voltage(3), 2.49, 2.51);
    }

    [Fact]
    public void Opamp_inversor_con_polarizacion_da_ganancia_menos_dos()
    {
        // Pos a 2,5 V; entrada 3 V por R1 = 10 kΩ, realimentación R2 = 20 kΩ: salida = 2,5·(1+R2/R1) − 3·R2/R1 = 1,5 V.
        var sim = new Simulator(7);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new VoltageSource(2, 0, new Dc(3)));
        sim.Add(new VoltageSource(5, 0, new Dc(2.5)));
        sim.Add(new OpAmp(posA: 5, negA: 4, outA: 3, posB: 0, negB: 0, outB: 6, vcc: 1, gnd: 0));
        sim.Add(new Resistor(2, 4, 10000));
        sim.Add(new Resistor(4, 3, 20000));
        Run(sim, 1e-3, 20);
        Assert.InRange(sim.Voltage(3), 1.45, 1.55);
    }

    [Fact]
    public void Opamp_satura_al_riel_menos_la_caida()
    {
        // Seguidor con la entrada en el riel: el LM358 no llega arriba (5−1,5 = 3,5) ni abajo (~0,01).
        var sim = new Simulator(5);
        var vin = sim.Add(new VoltageSource(2, 0, new Dc(5)));
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new OpAmp(2, 3, 3, 0, 0, 4, 1, 0));
        sim.Add(new Resistor(3, 0, 1e4));
        Run(sim, 1e-3, 20);
        Assert.InRange(sim.Voltage(3), 3.4, 3.6);
        vin.Waveform = new Dc(0);
        Run(sim, 1e-3, 20);
        Assert.InRange(sim.Voltage(3), 0, 0.05);
        // El MCP6002 (rail-to-rail, caída 0,1 V) sí llega a 4,9.
        var rr = new Simulator(5);
        rr.Add(new VoltageSource(1, 0, new Dc(5)));
        rr.Add(new VoltageSource(2, 0, new Dc(5)));
        rr.Add(new OpAmp(2, 3, 3, 0, 0, 4, 1, 0, dropHi: 0.1));
        rr.Add(new Resistor(3, 0, 1e4));
        Run(rr, 1e-3, 20);
        Assert.InRange(rr.Voltage(3), 4.8, 4.95);
    }

    [Fact]
    public void Opamp_integra_la_entrada_diferencial_con_su_polo()
    {
        // Lazo abierto con 1 µV de diferencia: el nodo amplificado crece hacia Avol·vin = 0,1 V con τ = 1/(2π·10 Hz) ≈ 15,9 ms.
        var sim = new Simulator(6);
        sim.Add(new VoltageSource(1, 0, new Dc(5)));
        sim.Add(new VoltageSource(2, 0, new Dc(1.000001)));
        sim.Add(new VoltageSource(4, 0, new Dc(1.0)));
        sim.Add(new OpAmp(posA: 2, negA: 4, outA: 3, posB: 0, negB: 0, outB: 5, vcc: 1, gnd: 0));
        sim.Method = IntegrationMethod.Trapezoidal;
        Run(sim, 1e-3, 50); // 50 ms ≈ 3,1·τ → ~0,096 V
        Assert.InRange(sim.Voltage(3), 0.085, 0.105);
    }
}
