// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;
using Unicomp.Core.Schematic;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Los modelos nuevos de la estación meteorológica, pieza a pieza y con la cuenta a mano: op-amp con offset, polarización
/// y sujeciones a los rieles, comparador de colector abierto, módulos Hall, leyes de los sensores, estímulo deshacible y catálogo.</summary>
public class EstacionModelosTests
{
    private static readonly string Extracto = Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json");
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Extracto);

    private static void Run(Simulator sim, double dt, int steps)
    {
        for (int i = 0; i < steps; i++) { sim.Step(dt); Assert.True(sim.Converged, $"No converge en el paso {i}"); }
    }

    // ---------- op-amp ----------

    [Fact]
    public void El_op_amp_de_seguidor_converge_sin_subdividir_y_sin_punto_de_operacion()
    {
        // Antes, al salir de la rampa la etapa de entrada saltaba de una saturación a la otra y con paso fijo estricto no se asentaba nunca.
        var s = new Simulator(4) { MaxSubdivisions = 0 };
        s.Add(new VoltageSource(1, 0, new Dc(5)));
        s.Add(new VoltageSource(2, 0, new Dc(0.7526)));
        s.Add(new OpAmp(2, 3, 3, 0, 0, 0, 1, 0));
        s.Add(new Resistor(3, 0, 30000));
        Run(s, LiveSimulation.StepSeconds, 100);
        Assert.Equal(0.7526, s.Voltage(3), 1e-4);
    }

    [Fact]
    public void El_op_amp_en_lazo_abierto_cambia_de_riel_en_un_paso()
    {
        // El nodo de ganancia se iba a ±40 V y tardaba unos 10 ms en volver: como comparador no conmutaba ni a 15 Hz.
        var s = new Simulator(5);
        s.Add(new VoltageSource(1, 0, new Dc(5)));
        var input = s.Add(new VoltageSource(2, 0, new Dc(1)));
        s.Add(new VoltageSource(3, 0, new Dc(2)));
        s.Add(new OpAmp(2, 3, 4, 0, 0, 0, 1, 0));
        s.Add(new Resistor(4, 0, 10000));
        Run(s, 1e-4, 50);
        Assert.InRange(s.Voltage(4), 0, 0.02);
        input.Waveform = new Dc(3);
        Run(s, 1e-4, 1);
        Assert.InRange(s.Voltage(4), 3.4, 3.5);
        input.Waveform = new Dc(1);
        Run(s, 1e-4, 1);
        Assert.InRange(s.Voltage(4), 0, 0.02);
    }

    [Fact]
    public void Offset_y_corriente_de_polarizacion_del_op_amp()
    {
        // Seguidor con 1 MΩ en serie con la entrada +: la salida sube el Vos (2 mV) y los 45 nA por 1 MΩ (45 mV).
        var s = new Simulator(5);
        s.Add(new VoltageSource(1, 0, new Dc(5)));
        s.Add(new VoltageSource(2, 0, new Dc(1)));
        s.Add(new Resistor(2, 3, 1e6));
        s.Add(new OpAmp(3, 4, 4, 0, 0, 0, 1, 0, vos: 0.002, biasAmps: 45e-9));
        Assert.True(s.OperatingPoint());
        Assert.Equal(1.045, s.Voltage(3), 1e-4);
        Assert.Equal(1.047, s.Voltage(4), 1e-4);
    }

    [Fact]
    public void Una_entrada_al_aire_con_polarizacion_sube_hacia_el_riel_y_no_a_kilovoltios()
    {
        var s = new Simulator(5);
        s.Add(new VoltageSource(1, 0, new Dc(5)));
        s.Add(new OpAmp(2, 3, 4, 0, 0, 0, 1, 0, biasAmps: 45e-9));
        Assert.True(s.OperatingPoint());
        Run(s, 1e-4, 20);
        Assert.InRange(s.Voltage(2), 4, 5);
        Assert.InRange(s.Voltage(3), 4, 5);
    }

    [Fact]
    public void El_op_amp_del_catalogo_toma_sus_parametros_de_la_pieza()
    {
        // LM358: Vos 2 mV y techo en VCC − 1 V. Un op-amp sin parámetros es el genérico (sin offset, VCC − 1,5 V).
        var lm358 = Catalog.Get("LM358");
        Assert.Equal(0.002, lm358.Electrical.Param("vos", 0));
        Assert.Equal(1.5, (lm358.Electrical with { Params = null }).Param("dropHi", 1.5));
        double Seguidor(ComponentDefinition def, double vin)
        {
            var s = new Simulator(4);
            s.Add(new VoltageSource(1, 0, new Dc(5)));
            s.Add(new VoltageSource(2, 0, new Dc(vin)));
            var pins = new Dictionary<string, int> { ["3"] = 2, ["2"] = 3, ["1"] = 3, ["5"] = 0, ["6"] = 0, ["7"] = 0, ["8"] = 1, ["4"] = 0 };
            s.Add(ModuleBehaviors.Create(def, name => pins[name], 0)!);
            s.Add(new Resistor(3, 0, 30000));
            Assert.True(s.OperatingPoint());
            return s.Voltage(3);
        }
        Assert.Equal(2.502, Seguidor(lm358, 2.5), 2e-4);
        Assert.Equal(3.988, Seguidor(lm358, 5), 2e-3);
        var generico = lm358 with { Electrical = lm358.Electrical with { Params = null } };
        Assert.Equal(2.5, Seguidor(generico, 2.5), 2e-4);
        Assert.Equal(3.494, Seguidor(generico, 5), 2e-3);
    }

    [Fact]
    public void El_consumo_en_reposo_del_LM358_sale_por_VCC()
    {
        var s = new Simulator(4);
        var supply = s.Add(new VoltageSource(1, 0, new Dc(5)));
        s.Add(new OpAmp(0, 2, 2, 0, 3, 3, 1, 0, quiescentAmps: 7e-4));
        Assert.True(s.OperatingPoint());
        // 0,7 mA de reposo; las salidas quedan en su suelo sin carga.
        Assert.Equal(-7e-4, supply.Current, 1e-5);
    }

    // ---------- comparador ----------

    private static (Simulator Sim, VoltageSource Pos, VoltageSource Supply) Comparador(double pos, double neg, double vos = 0, double response = 0, double vcc = 5)
    {
        // Nodo 4: salida con pull-up de 10 kΩ a VCC.
        var s = new Simulator(5);
        var supply = s.Add(new VoltageSource(1, 0, new Dc(vcc)));
        var p = s.Add(new VoltageSource(2, 0, new Dc(pos)));
        s.Add(new VoltageSource(3, 0, new Dc(neg)));
        s.Add(new Comparator(1, 0, [(2, 3, 4)], vos, ohmsOn: 40, responseSeconds: response));
        s.Add(new Resistor(1, 4, 10000));
        return (s, p, supply);
    }

    [Fact]
    public void El_comparador_de_colector_abierto_tira_a_masa_o_suelta_la_salida()
    {
        var (s, pos, _) = Comparador(1, 2);
        Assert.True(s.OperatingPoint());
        // + por debajo de −: salida en bajo, 5 V·40/(10 k + 40).
        Assert.Equal(5 * 40.0 / 10040, s.Voltage(4), 1e-5);
        pos.Waveform = new Dc(3);
        Run(s, 1e-4, 2);
        // Suelta: el pull-up la lleva a VCC (la fuga de 1 GΩ no se nota).
        Assert.Equal(5, s.Voltage(4), 1e-3);
    }

    [Fact]
    public void El_offset_del_comparador_va_en_serie_con_la_entrada_mas()
    {
        var (sin, _, _) = Comparador(2.000, 2.001);
        Assert.True(sin.OperatingPoint());
        Assert.True(sin.Voltage(4) < 0.1);
        var (con, _, _) = Comparador(2.000, 2.001, vos: 0.002);
        Assert.True(con.OperatingPoint());
        Assert.True(con.Voltage(4) > 4.9);
    }

    [Fact]
    public void El_comparador_espera_su_tiempo_de_respuesta()
    {
        var (s, pos, _) = Comparador(1, 2, response: 5e-6);
        Assert.True(s.OperatingPoint());
        pos.Waveform = new Dc(3);
        // Con paso de 1 µs y 5 µs de respuesta: sigue en bajo cuatro pasos y suelta al sexto (el quinto decide, el sexto lo sella).
        Run(s, 1e-6, 4);
        Assert.True(s.Voltage(4) < 0.1);
        Run(s, 1e-6, 2);
        Assert.True(s.Voltage(4) > 4.9);
    }

    [Fact]
    public void El_comparador_sin_alimentacion_deja_la_salida_suelta()
    {
        // VCC = 0 V y el pull-up a otra fuente de 3,3 V.
        var s = new Simulator(6);
        s.Add(new VoltageSource(1, 0, new Dc(0)));
        s.Add(new VoltageSource(2, 0, new Dc(1)));
        s.Add(new VoltageSource(3, 0, new Dc(2)));
        s.Add(new VoltageSource(5, 0, new Dc(3.3)));
        s.Add(new Comparator(1, 0, [(2, 3, 4)]));
        s.Add(new Resistor(5, 4, 10000));
        Assert.True(s.OperatingPoint());
        Assert.Equal(3.3, s.Voltage(4), 1e-3);
    }

    [Fact]
    public void La_polarizacion_del_comparador_sale_por_la_entrada_mas_baja()
    {
        // + a 1 V detrás de 1 MΩ y − a 2 V: la cola entera (2·25 nA) sale por +, que sube 50 mV.
        var s = new Simulator(6);
        s.Add(new VoltageSource(1, 0, new Dc(5)));
        s.Add(new VoltageSource(2, 0, new Dc(1)));
        s.Add(new Resistor(2, 5, 1e6));
        s.Add(new VoltageSource(3, 0, new Dc(2)));
        s.Add(new Comparator(1, 0, [(5, 3, 4)], biasAmps: 25e-9));
        s.Add(new Resistor(1, 4, 10000));
        Assert.True(s.OperatingPoint());
        Assert.Equal(1.05, s.Voltage(5), 1e-4);
    }

    [Fact]
    public void El_LM393_del_catalogo_son_dos_comparadores_con_el_patillaje_del_DIP8()
    {
        var def = Catalog.Get("LM393");
        Assert.Equal("comparator", def.Electrical.Behavior);
        // 1 OUT A, 2 IN−A, 3 IN+A, 4 GND, 5 IN+B, 6 IN−B, 7 OUT B, 8 VCC: A con + por debajo (bajo) y B con + por encima (suelto).
        var s = new Simulator(8);
        s.Add(new VoltageSource(1, 0, new Dc(5)));
        s.Add(new VoltageSource(2, 0, new Dc(1)));
        s.Add(new VoltageSource(3, 0, new Dc(2)));
        var pins = new Dictionary<string, int> { ["8"] = 1, ["4"] = 0, ["3"] = 2, ["2"] = 3, ["1"] = 4, ["5"] = 3, ["6"] = 2, ["7"] = 5 };
        var u = Assert.IsType<Comparator>(ModuleBehaviors.Create(def, name => pins[name], 0));
        s.Add(u);
        s.Add(new Resistor(1, 4, 10000));
        s.Add(new Resistor(1, 5, 10000));
        Assert.True(s.OperatingPoint());
        Assert.True(u.OutputLow(0));
        Assert.False(u.OutputLow(1));
        Assert.True(s.Voltage(4) < 0.1);
        Assert.True(s.Voltage(5) > 4.9);
    }

    // ---------- módulos Hall ----------

    [Fact]
    public void El_KY003_da_un_pulso_bajo_por_iman_con_su_LED()
    {
        var def = Catalog.Get("KY-003_A3144");
        // 5 V, S en el nodo 2 con el pull-up de 10 kΩ que pondría el micro.
        var s = new Simulator(3);
        s.Add(new VoltageSource(1, 0, new Dc(5)));
        var pins = new Dictionary<string, int> { ["+"] = 1, ["S"] = 2, ["−"] = 0 };
        var module = Assert.IsType<HallSwitchModule>(ModuleBehaviors.Create(def, name => pins[name], 0, new ComponentInstance("U1", def.Id, Stimulus: 15.16)));
        s.Add(module);
        s.Add(new Resistor(1, 2, 10000));
        Assert.True(s.OperatingPoint());
        Assert.Equal(5, s.Voltage(2), 0.01);
        var falls = new List<double>();
        bool low = false;
        double min = 5;
        double hz = 15.16;
        while (s.Time < 4 / hz)
        {
            s.Step(1e-4);
            Assert.True(s.Converged);
            min = Math.Min(min, s.Voltage(2));
            if (!low && s.Voltage(2) < 2.5) { low = true; falls.Add(s.Time); }
            else if (low && s.Voltage(2) > 2.5) low = false;
        }
        Assert.Equal(4, falls.Count);
        Assert.Equal(15.16, 3 / (falls[^1] - falls[0]), 0.05);
        // En bajo: los 25 Ω del A3144 con el LED (≈ 3,3 mA) y el pull-up.
        Assert.InRange(min, 0.05, 0.15);
        // Sin viento no hay imán y la salida se queda en alto.
        module.Stimulus = 0;
        Run(s, 1e-4, 2000);
        Assert.Equal(5, s.Voltage(2), 0.01);
    }

    [Fact]
    public void El_49E_es_ratiometrico()
    {
        // Sin imán la salida es VCC/2 detrás de sus 150 Ω, a 3,3 y a 5 V.
        foreach (double vcc in new[] { 3.3, 5.0 })
        {
            var s = new Simulator(3);
            s.Add(new VoltageSource(1, 0, new Dc(vcc)));
            s.Add(new HallSensor(2, 0, 1));
            s.Add(new Resistor(2, 0, 1e6));
            Assert.True(s.OperatingPoint());
            Assert.Equal(vcc / 2, s.Voltage(2), 1e-3);
        }
    }

    // ---------- leyes de los sensores ----------

    [Theory]
    [InlineData("Termistor_NTC_MF52", 10, 20170)]
    [InlineData("Termistor_NTC_MF52", 25, 10000)]
    [InlineData("Sonda_NTC_10k_B3950", 40, 5301)]
    [InlineData("Sonda_NTC_10k_B3950", 60, 2486)]
    [InlineData("LDR_GL5528", 10, 15000)]
    [InlineData("LDR_GL5528", 1000, 946.4)]
    [InlineData("LDR_GL5528", 10000, 237.7)]
    [InlineData("LDR_GL5528", 100000, 59.72)]
    [InlineData("LDR_GL5528", 0, 1e6)]
    [InlineData("LDR_GL5528", 0.001, 1e6)]
    [InlineData("LDR_GL5516", 10, 7500)]
    [InlineData("LDR_GL5516", 100, 2372)]
    [InlineData("LDR_GL5516", 0, 5e5)]
    public void Resistencia_del_sensor_para_su_magnitud(string id, double stimulus, double ohms)
    {
        Assert.Equal(ohms, SensorModels.Ohms(Catalog.Get(id), stimulus)!.Value, ohms * 5e-4);
    }

    [Fact]
    public void La_magnitud_del_sensor_se_rotula_sin_conocer_la_pieza()
    {
        string Label(string id, double? value = null)
        {
            var q = Catalog.Get(id).Electrical.Sensor!.Quantity;
            return q.Label(value ?? q.Default);
        }
        Assert.Equal("Temperatura 25 °C", Label("Termistor_NTC_MF52"));
        Assert.Equal("Luz 10 lx", Label("LDR_GL5528"));
        Assert.Equal("Imanes 15,2 Hz", Label("KY-024", 15.16));
        Assert.Equal("Temperatura 21,5 °C", Label("Sonda_NTC_10k_B3950", 21.5));
        Assert.Null(Catalog.Get("Resistencia_10k").Electrical.Sensor);
        Assert.Null(SensorModels.Ohms(Catalog.Get("Resistencia_10k"), 25));
        // Un sensor sin estímulo se simula en el valor de fábrica; si el alumno escribió su resistencia, esa manda hasta que mueva el estímulo.
        var ntc = Catalog.Get("Termistor_NTC_MF52");
        Assert.Equal(25, SensorModels.Stimulus(ntc, new ComponentInstance("R1", ntc.Id)));
        Assert.Equal(125, SensorModels.Stimulus(ntc, new ComponentInstance("R1", ntc.Id, Stimulus: 500)));
    }

    [Theory]
    [InlineData("LDR_GL5516", null, null, 7500)]
    [InlineData("LDR_GL5528", null, null, 15000)]
    [InlineData("LDR_GL5516", 20000.0, null, 20000)]
    [InlineData("LDR_GL5516", 20000.0, 100.0, 6325)]
    [InlineData("Termistor_NTC_MF52", 4700.0, 25.0, 4700)]
    [InlineData("Termistor_NTC_MF52", 4700.0, 60.0, 1168.6)]
    public void El_sensor_se_simula_con_lo_que_rotula_y_su_valor_es_la_referencia_de_la_ley(string id, double? value, double? stimulus, double ohms)
    {
        // El valor rotulado (esquema, inspector, lista de materiales) es el de la instancia o el del catálogo.
        var def = Catalog.Get(id);
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("S1", id, value, Stimulus: stimulus));
        var r = Assert.IsType<Resistor>(CircuitAnalysis.Simulation(c, Catalog).Elements["S1"]);
        Assert.Equal(ohms, r.Ohms, ohms * 5e-4);
        if (stimulus is null) Assert.Equal(SymbolShapes.ValueText(def, value), UnitValue.Format(r.Ohms, "Ω"));
        // En caliente, igual.
        using var live = new LiveSimulation(Catalog);
        c.Components[0] = c.Components[0] with { Stimulus = null };
        live.Set(c);
        live.Advance(1e-4);
        live.SetStimulus("S1", stimulus ?? SensorModels.Stimulus(def, null));
        var a = live.Node(new PinRef("S1", def.Pins[0].Name))!.Value;
        var b = live.Node(new PinRef("S1", def.Pins[1].Name))!.Value;
        Assert.Equal(ohms, live.Measure(a, b).Ohms!.Value, ohms * 5e-4);
    }

    // ---------- estímulo deshacible y archivo ----------

    [Fact]
    public void El_estimulo_se_cambia_en_caliente_desde_la_sesion_y_deja_un_paso_de_deshacer()
    {
        var s = new EditorSession(Catalog);
        string esp = s.Views.AddComponent("ESP32_DevKit_38P"), ntc = s.Views.AddComponent("Termistor_NTC_MF52"), r = s.Views.AddComponent("Resistencia_10k");
        s.Views.Connect(new PinRef(esp, "3V3"), new PinRef(ntc, "1"));
        s.Views.Connect(new PinRef(ntc, "2"), new PinRef(r, "1"));
        s.Views.Connect(new PinRef(r, "2"), new PinRef(esp, "GND"));
        s.ViewsChanged();
        s.Settle();
        var mid = new PinRef(r, "1");
        // 25 °C de fábrica: 10 kΩ contra 10 kΩ.
        Assert.Equal(25.0, s.StimulusOf(ntc));
        Assert.Equal(1.65, s.Live.Advance(0.01).Voltage(mid)!.Value, 1e-3);
        int rebuilds = s.Live.Rebuilds;

        // Arrastrando el deslizador: vivo, sin paso de deshacer todavía.
        Assert.True(s.SetStimulus(ntc, 60, commit: false));
        Assert.Equal(60.0, s.StimulusOf(ntc));
        Assert.Null(s.Views.Circuit.Component(ntc).Stimulus);
        Assert.Equal(3.3 * 10000 / (10000 + 2486), s.Live.Advance(0.01).Voltage(mid)!.Value, 2e-3);
        Assert.True(s.CommitStimulus());
        s.Settle();
        Assert.Equal(60.0, s.Views.Circuit.Component(ntc).Stimulus);
        Assert.Equal(rebuilds, s.Live.Rebuilds);
        Assert.False(s.CommitStimulus());

        // Fuera de rango se queda en el tope de la magnitud; una resistencia no es un sensor.
        Assert.True(s.SetStimulus(ntc, 900));
        Assert.Equal(125.0, s.Views.Circuit.Component(ntc).Stimulus);
        Assert.False(s.SetStimulus(r, 5));
        Assert.Null(s.StimulusOf(r));

        // Deshacer devuelve el estímulo anterior (y rearma, como cualquier edición).
        s.Undo();
        Assert.Equal(60.0, s.Views.Circuit.Component(ntc).Stimulus);
        s.Undo();
        Assert.Null(s.Views.Circuit.Component(ntc).Stimulus);
        s.Settle();
        Assert.Equal(1.65, s.Live.Advance(0.01).Voltage(mid)!.Value, 1e-3);
    }

    [Fact]
    public void Copiar_y_pegar_lleva_el_estimulo_del_sensor_y_el_trimmer_del_KY024()
    {
        var s = new EditorSession(Catalog);
        string ntc = s.Views.AddComponent("Termistor_NTC_MF52", new Geometry.Point2(10, 10)), ky = s.Views.AddComponent("KY-024", new Geometry.Point2(20, 10));
        s.Views.SetStimulus(ntc, 60);
        s.Views.SetStimulus(ky, 113.7);
        s.Views.SetPosition(ky, 0.5144);
        var pasted = s.Views.Paste(SchematicClipboard.From(s.Views, [ntc, ky]), new Geometry.Point2(0, 10));
        Assert.Equal(60, s.Views.Circuit.Component(pasted[0]).Stimulus);
        Assert.Equal((0.5144, 113.7), (s.Views.Circuit.Component(pasted[1]).Position, s.Views.Circuit.Component(pasted[1]).Stimulus));
    }

    [Fact]
    public void Un_estimulo_pendiente_sobrevive_a_otra_edicion_y_a_que_borren_la_pieza()
    {
        var s = new EditorSession(Catalog);
        string esp = s.Views.AddComponent("ESP32_DevKit_38P"), ntc = s.Views.AddComponent("Termistor_NTC_MF52"), r = s.Views.AddComponent("Resistencia_10k");
        s.Views.Connect(new PinRef(esp, "3V3"), new PinRef(ntc, "1"));
        s.Views.Connect(new PinRef(ntc, "2"), new PinRef(r, "1"));
        s.Views.Connect(new PinRef(r, "2"), new PinRef(esp, "GND"));
        s.ViewsChanged();
        s.Settle();
        // Otra edición eléctrica rearma la simulación con el estímulo aún pendiente: al confirmarlo, la simulación lo lleva.
        Assert.True(s.SetStimulus(ntc, 60, commit: false));
        s.Views.SetValue(r, 4700);
        s.ViewsChanged();
        s.Settle();
        Assert.True(s.CommitStimulus());
        s.Settle();
        Assert.Equal(3.3 * 4700 / (4700 + 2486), s.Live.Advance(0.01).Voltage(new PinRef(r, "1"))!.Value, 2e-3);
        // Con la pieza borrada, el pendiente se suelta sin lanzar.
        Assert.True(s.SetStimulus(ntc, 40, commit: false));
        s.Views.RemoveComponent(ntc);
        s.ViewsChanged();
        Assert.False(s.CommitStimulus());
        s.Undo();
    }

    [Fact]
    public void El_estimulo_va_y_vuelve_en_montaje_json_y_un_archivo_anterior_se_lee_sin_el()
    {
        var a = new Assembly();
        a.Circuit.Components.Add(new ComponentInstance("NTC1", "Termistor_NTC_MF52", Stimulus: 37.5));
        a.Circuit.Components.Add(new ComponentInstance("R1", "Resistencia_10k"));
        string json = AssemblyJson.Write(a);
        Assert.Contains("\"stimulus\": 37.5", json, StringComparison.Ordinal);
        var read = AssemblyJson.Read(json);
        Assert.Equal(37.5, read.Circuit.Component("NTC1").Stimulus);
        Assert.Null(read.Circuit.Component("R1").Stimulus);
        // Lo que no lo trae (cualquier montaje anterior) no lo escribe ni lo exige.
        Assert.Equal(json.IndexOf("stimulus", StringComparison.Ordinal), json.LastIndexOf("stimulus", StringComparison.Ordinal));
        var old = AssemblyJson.Read(json.Replace("\"stimulus\": 37.5", "\"notes\": null", StringComparison.Ordinal));
        Assert.Null(old.Circuit.Component("NTC1").Stimulus);
    }

    // ---------- catálogo ----------

    [Fact]
    public void Los_parametros_y_el_sensor_van_y_vuelven_en_catalogo_json()
    {
        string json = CatalogJson.Write(Catalog);
        Assert.DoesNotContain("\"quantity\"", json, StringComparison.Ordinal);
        var read = CatalogJson.Read(json);
        var ky = read.Get("KY-024");
        Assert.Equal("hall-module", ky.Electrical.Behavior);
        Assert.Equal(0.5, ky.DefaultPosition);
        Assert.Equal(0.005, ky.TurnStep);
        Assert.Equal(0.05, read.Get("Trimmer_3296").TurnStep);
        Assert.True(ky.HasCursor);
        Assert.True(ky.IsInteractive);
        Assert.Equal("hall", ky.Electrical.Sensor!.Kind);
        Assert.Equal(new SensorQuantity("Imanes", "Hz", 0, 200, 0), ky.Electrical.Sensor.Quantity);
        var esp = read.Get("ESP32_DevKit_38P");
        Assert.True(esp.Pin("G32").Adc);
        Assert.False(esp.Pin("G23").Adc);
        Assert.Equal(0.5, esp.Pin("3V3").MaxCurrent);
        Assert.Null(esp.Pin("G32").MaxCurrent);
        Assert.Null(read.Get("Resistencia_10k").Electrical.Params);
        Assert.False(read.Get("Resistencia_10k").HasCursor);
    }

    private static bool Matches(string key, string id) => key == "*" || key == id || (key.StartsWith("re:", StringComparison.Ordinal) && Regex.IsMatch(id, key[3..]));

    /// <summary>El catálogo de la app sale de build/electrico.json al exportar la biblioteca con Blender; el extracto de estas pruebas se
    /// escribió aparte. Si los números de un modelo cambian en un sitio y no en el otro, las pruebas dejarían de medir lo que la app simula.</summary>
    [Fact]
    public void El_extracto_de_la_estacion_lleva_el_behavior_los_parametros_y_el_sensor_de_electrico_json()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Unicomp.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var electrico = JsonNode.Parse(File.ReadAllText(Path.Combine(dir.FullName, "build", "electrico.json")))!.AsObject();
        var extracto = JsonNode.Parse(File.ReadAllText(Extracto))!["components"]!.AsArray();
        int found = 0;
        foreach (var component in extracto)
        {
            string id = component!["id"]!.GetValue<string>();
            foreach (string field in new[] { "behavior", "params", "sensor" })
            {
                // Como el exportador: las entradas que casan con el id se aplican en orden y la última gana.
                JsonNode? expected = null;
                foreach (var (key, entry) in electrico)
                    if (key != "_" && Matches(key, id) && entry![field] is { } value) expected = value;
                Assert.True(JsonNode.DeepEquals(expected, component["electrical"]![field]), $"{id}: «{field}» no coincide con build/electrico.json");
                if (expected is not null) found++;
            }
        }
        Assert.True(found >= 20, $"Solo {found} campos comparados.");
    }

    /// <summary>Lo mismo con el modelo, el valor, los puentes y los papeles y límites de cada pin, fundidos como en exportar-biblioteca.py:
    /// dos entradas con la misma clave de pin no se funden, la segunda sustituye a la primera. Las piezas cuyo modelo y pines
    /// define otra rama (aquí solo traen behavior y params) no se comparan.</summary>
    [Fact]
    public void El_extracto_de_la_estacion_lleva_el_modelo_y_los_pines_que_saldrian_de_electrico_json()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Unicomp.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var electrico = JsonNode.Parse(File.ReadAllText(Path.Combine(dir.FullName, "build", "electrico.json")))!.AsObject();
        var extracto = JsonNode.Parse(File.ReadAllText(Extracto))!["components"]!.AsArray();
        int compared = 0;
        foreach (var component in extracto)
        {
            string id = component!["id"]!.GetValue<string>();
            var merged = new Dictionary<string, JsonNode?>();
            var rules = new Dictionary<string, JsonNode>();
            foreach (var (key, entry) in electrico)
            {
                if (key == "_" || !Matches(key, id)) continue;
                foreach (var (field, value) in entry!.AsObject())
                {
                    if (field == "pins") foreach (var (pin, rule) in value!.AsObject()) rules[pin] = rule!;
                    else merged[field] = value;
                }
            }
            if (!merged.TryGetValue("model", out var model)) continue;
            Assert.True(JsonNode.DeepEquals(model, component["electrical"]!["model"]), $"{id}: «model» no coincide con build/electrico.json");
            if (merged.TryGetValue("value", out var value0)) Assert.Equal(value0!.GetValue<double>(), component["electrical"]!["value"]!.GetValue<double>());
            Assert.True(JsonNode.DeepEquals(merged.GetValueOrDefault("bonds"), component["bonds"]), $"{id}: «bonds» no coincide con build/electrico.json");
            foreach (var pin in component["pins"]!.AsArray())
            {
                string name = pin!["name"]!.GetValue<string>();
                var expected = new JsonObject();
                foreach (var (key, rule) in rules)
                    if (Matches(key, name)) foreach (var (field, value) in rule.AsObject()) expected[field] = value?.DeepClone();
                foreach (string field in new[] { "role", "maxVoltage", "nominalVoltage", "maxCurrent", "adc" })
                {
                    Assert.True(JsonNode.DeepEquals(expected[field], pin[field]), $"{id}.{name}: «{field}» es {pin[field]?.ToJsonString() ?? "nada"} y de build/electrico.json saldría {expected[field]?.ToJsonString() ?? "nada"}");
                    compared++;
                }
            }
        }
        Assert.True(compared >= 300, $"Solo {compared} campos de pin comparados.");
    }
}
