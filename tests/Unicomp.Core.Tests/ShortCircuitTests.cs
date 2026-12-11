// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>D-013: un corto detiene la simulación y dice dónde está; una pieza que pasa de su límite dice cuál, cuánto y por qué.</summary>
public class ShortCircuitTests
{
    private static readonly Vector3 Up = new(0, 1, 0);

    private static PinDefinition Pin(string name, PinRole role = PinRole.Passive, double? nominal = null) => new(name, PinKind.Leg, Vector3.Zero, Up, Role: role, NominalVoltage: nominal);

    private static ComponentDefinition Def(string id, ElectricalSpec spec, params PinDefinition[] pins) => new(id, id, "pruebas", "X", pins, spec, new(SymbolKind.Module));

    private static ComponentCatalog Catalog() => new(1, [.. TestCatalog.Create().Components,
        Def("bc547", new(ElectricalModel.Bjt, 200, 45, 0.1), Pin("C"), Pin("B", PinRole.Input), Pin("E")),
        Def("irlz44n", new(ElectricalModel.Mosfet, 2, 55, 47), Pin("D"), Pin("G", PinRole.Input), Pin("S")),
        Def("electrolitico", new(ElectricalModel.Capacitor, 100e-6, 25, Polarized: true), Pin("+", PinRole.Positive), Pin("-", PinRole.Negative)),
        Def("bateria_9v", new(ElectricalModel.Supply, 9), Pin("VCC", PinRole.PowerOut, 9), Pin("GND", PinRole.Ground)),
        Def("zener", new(ElectricalModel.Diode, 5.1, 5.1, 0.18, Zener: true), Pin("A", PinRole.Anode), Pin("K", PinRole.Cathode))]);

    private static Circuit.Circuit With(params (string Reference, string Definition, double? Value)[] parts)
    {
        var c = new Circuit.Circuit();
        foreach (var (reference, definition, value) in parts) c.Components.Add(new ComponentInstance(reference, definition, value));
        return c;
    }

    private static LiveSimulation Live(Circuit.Circuit circuit)
    {
        var live = new LiveSimulation(Catalog());
        live.Set(circuit);
        return live;
    }

    [Fact]
    public void Un_cable_de_5V_a_GND_detiene_la_simulacion_y_dice_que_cable_lo_cierra()
    {
        var c = With(("V1", "fuente_dc", null), ("R1", "resistencia_330", null));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("V1", "-"));
        c.Connect(new("V1", "+"), new("V1", "-"));
        using var live = Live(c);
        var snap = live.Advance(0.01);
        var fault = Assert.IsType<ShortCircuit>(snap.Fault);
        Assert.Equal("w3", fault.Culprit);
        Assert.Null(fault.Amps);
        Assert.StartsWith("Corto: V1.+ (5,00 V) y V1.- (0 V) están en la misma red por el cable w3 (V1.+–V1.-)", fault.Message, StringComparison.Ordinal);
        Assert.Equal([new("V1", "+"), new("V1", "-")], fault.Path);
        // Detenida: ni avanza ni arranca hasta una edición.
        Assert.Equal(0, live.Advance(0.01).Time);
        live.Run();
        Assert.False(live.Running);
        c.Wires.RemoveAt(2);
        live.Set(c);
        Assert.Null(live.Advance(0.01).Fault);
    }

    [Fact]
    public void El_camino_del_corto_se_resalta_como_una_red_mientras_no_haya_nada_elegido()
    {
        var session = new EditorSession(Catalog());
        string v = session.Views.AddComponent("fuente_dc");
        string s = session.Views.AddComponent("pulsador");
        session.Views.Connect(new(v, "+"), new(s, "1"));
        session.Views.Connect(new(s, "2"), new(v, "-"));
        session.ViewsChanged();
        using var live = session.Live;
        live.Set(session.Views.Circuit);
        Assert.Empty(session.HighlightedNet());
        live.SetClosed(s, true);
        Assert.NotNull(live.Advance(0.01).Fault);
        Assert.Equal(new HashSet<PinRef> { new(v, "+"), new(s, "1"), new(s, "2"), new(v, "-") }, session.HighlightedNet());
        Assert.Contains(session.Wires(), w => w.Highlighted);
    }

    [Fact]
    public void Dos_fuentes_ideales_en_paralelo_se_explican_en_vez_de_quedar_sin_converger()
    {
        var c = With(("V1", "fuente_dc", null), ("U1", "esp32_devkit_30p", null));
        c.Connect(new("V1", "+"), new("U1", "VIN"));
        c.Connect(new("V1", "+"), new("U1", "3V3"));
        c.Connect(new("V1", "-"), new("U1", "GND"));
        using var live = Live(c);
        var fault = live.Advance(0.01).Fault!;
        Assert.StartsWith("Dos fuentes ideales en paralelo: V1.+ (5,00 V) y U1.3V3 (3,30 V) quedan unidas por el cable w2", fault.Message, StringComparison.Ordinal);
        Assert.Contains(new PinRef("U1", "3V3"), fault.Path);

        var two = With(("V1", "fuente_dc", null), ("V2", "bateria_9v", null));
        two.Connect(new("V1", "+"), new("V2", "VCC"));
        two.Connect(new("V1", "-"), new("V2", "GND"));
        using var batteries = Live(two);
        Assert.StartsWith("Dos fuentes ideales en paralelo: V1.+ (5,00 V) y V2.VCC (9,00 V)", batteries.Advance(0.01).Fault!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_pulsador_que_cierra_un_corto_en_marcha_para_en_el_ultimo_estado_bueno()
    {
        var c = With(("V1", "fuente_dc", null), ("R1", "resistencia_330", null), ("D1", "led_5mm_rojo", null), ("S1", "pulsador", null));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("D1", "A"));
        c.Connect(new("D1", "K"), new("V1", "-"));
        c.Connect(new("V1", "+"), new("S1", "1"));
        c.Connect(new("S1", "2"), new("V1", "-"));
        using var live = Live(c);
        var good = live.Advance(0.01);
        Assert.Null(good.Fault);
        live.SetClosed("S1", true);
        var stopped = live.Advance(0.01);
        var fault = stopped.Fault!;
        Assert.Equal("S1", fault.Culprit);
        Assert.True(fault.Amps > 1000, $"{fault.Amps}");
        Assert.InRange(fault.Time, 0.0102, 0.0104);
        Assert.StartsWith("Corto entre V1.+ (5,00 V) y V1.- (0,00 V): pasan ", fault.Message, StringComparison.Ordinal);
        Assert.Contains("por V1.+ → S1 (1 → 2) → V1.-, sin ninguna carga, y V1.+ da como mucho 3,00 A. Lo cierra S1.", fault.Message, StringComparison.Ordinal);
        Assert.Equal([new("V1", "+"), new("S1", "1"), new("S1", "2"), new("V1", "-")], fault.Path);
        // Se queda con lo de antes del corto: el LED encendido a los 10 ms.
        Assert.Equal(good.Time, stopped.Time);
        Assert.Equal(LedState.On, stopped.Leds["D1"].State);
        Assert.Same(stopped, live.Advance(0.01));
        Assert.Same(fault, live.Fault);
    }

    [Theory]
    [InlineData("bc547", "Q1", "colector", "C", "E", "B")]
    [InlineData("irlz44n", "M1", "drenador", "D", "S", "G")]
    public void Un_transistor_que_conduce_a_masa_sin_carga_es_un_corto(string definition, string reference, string terminal, string top, string bottom, string control)
    {
        var c = With(("V1", "fuente_dc", null), (reference, definition, null), ("R1", "resistencia_330", null));
        c.Connect(new("V1", "+"), new(reference, top));
        c.Connect(new(reference, bottom), new("V1", "-"));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("R1", "2"), new(reference, control));
        using var live = Live(c);
        var snap = live.Advance(0.01);
        var fault = snap.Fault!;
        Assert.Equal(reference, fault.Culprit);
        Assert.Contains($"por V1.+ → {reference} ({top} → {bottom}) → V1.-, sin ninguna carga", fault.Message, StringComparison.Ordinal);
        Assert.Equal([new("V1", "+"), new(reference, top), new(reference, bottom), new("V1", "-")], fault.Path);
        if (definition == "bc547")
        {
            var w = Assert.Single(snap.Warnings, w => w.Code == "SOBRECORRIENTE_PIEZA");
            Assert.Matches($"^Q1 lleva .+ por el {terminal} y aguanta 100,00 mA: el {terminal} va directo a la alimentación, sin carga que limite la corriente", w.Message);
        }
    }

    [Fact]
    public void Un_LED_directo_a_5V_se_quema_con_su_causa_y_no_es_un_corto()
    {
        var c = With(("V1", "fuente_dc", null), ("D1", "led_5mm_rojo", null));
        c.Connect(new("V1", "+"), new("D1", "A"));
        c.Connect(new("D1", "K"), new("V1", "-"));
        using var live = Live(c);
        var snap = live.Advance(0.05);
        Assert.Null(snap.Fault);
        Assert.Equal("D1 se quemó: más de 1 A con un máximo de 20,00 mA; le falta la resistencia en serie (con 180 Ω serían 17,78 mA)", snap.Burns["D1"].Message("D1"));

        // Con una resistencia que se queda corta: cuánto más hace falta.
        var small = With(("V1", "fuente_dc", null), ("R1", "resistencia_330", 47), ("D1", "led_5mm_rojo", null));
        small.Connect(new("V1", "+"), new("R1", "1"));
        small.Connect(new("R1", "2"), new("D1", "A"));
        small.Connect(new("D1", "K"), new("V1", "-"));
        using var live47 = Live(small);
        Assert.Matches("^D1 se quemó: .+ mA con un máximo de 20,00 mA; su resistencia en serie de 47 Ω es poca \\(con 120 Ω más serían .+ mA\\)$", live47.Advance(0.05).Burns["D1"].Message("D1"));
    }

    [Fact]
    public void Un_electrolitico_al_reves_dice_la_inversa_y_el_limite()
    {
        var c = With(("V1", "fuente_dc", null), ("C1", "electrolitico", null));
        c.Connect(new("V1", "+"), new("C1", "-"));
        c.Connect(new("C1", "+"), new("V1", "-"));
        using var live = Live(c);
        var snap = live.Advance(0.01);
        Assert.Null(snap.Fault);
        var w = Assert.Single(snap.Warnings, w => w.Code == "ELECTROLITICO_INVERSA");
        Assert.Equal("C1 está al revés: recibe 5,0 V en inversa y un electrolítico aguanta como mucho 1,0 V; se hincha y puede reventar. Su pata − (la de la franja) va hacia GND.", w.Message);
    }

    [Fact]
    public void Un_GPIO_a_5V_dice_el_limite_y_como_bajarlo()
    {
        var c = With(("V1", "fuente_dc", null), ("U1", "esp32_devkit_30p", null));
        c.Connect(new("V1", "+"), new("U1", "G4"));
        c.Connect(new("V1", "-"), new("U1", "GND"));
        using var live = Live(c);
        var snap = live.Advance(0.01);
        Assert.Null(snap.Fault);
        var w = Assert.Single(snap.Warnings, w => w.Code == "SOBRETENSION_PIN");
        Assert.Equal("El pin G4 de U1 admite 3,3 V y en marcha recibe 5 V: el diodo de protección del pin conduce y lo quema. Baja la tensión con un divisor (por ejemplo 10 kΩ y 20 kΩ) o un conversor de nivel", w.Message);
    }

    [Fact]
    public void Un_pin_del_micro_por_encima_de_su_corriente_dice_cuanto_y_que_resistencia_poner()
    {
        var catalog = Catalog();
        var c = With(("V1", "fuente_dc", null), ("U1", "esp32_devkit_30p", null));
        c.Connect(new("V1", "-"), new("U1", "GND"));
        var sim = CircuitAnalysis.Simulation(c, catalog);
        Assert.True(sim.Simulator.OperatingPoint());
        // El micro no excita sus pines (sin firmware): la corriente del pin se da hecha.
        var w = Assert.Single(PartFailures.Check(c, catalog, sim, new Dictionary<PinRef, double> { [new("U1", "G4")] = -0.05 }));
        Assert.Equal("SOBRECORRIENTE_PIN", w.Code);
        Assert.Equal("G4", w.PinId);
        Assert.Equal("El pin G4 de U1 lleva 50,00 mA y da como mucho 20,00 mA: se quema el pin. Pon una resistencia en serie de al menos 180 Ω o mueve la carga con un transistor.", w.Message);
    }

    [Fact]
    public void Vgs_de_mas_en_un_MOSFET_dice_el_limite_de_la_puerta()
    {
        var c = With(("V1", "fuente_dc", 24), ("M1", "irlz44n", null), ("R1", "resistencia_330", 1000));
        c.Connect(new("V1", "+"), new("M1", "G"));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("M1", "D"));
        c.Connect(new("M1", "S"), new("V1", "-"));
        using var live = Live(c);
        var w = Assert.Single(live.Advance(0.01).Warnings, w => w.Code == "VGS_MOSFET");
        Assert.Equal("M1 recibe 24,0 V entre puerta y fuente y aguanta ±20,0 V: se perfora el óxido de la puerta. Baja la tensión de puerta con un divisor o un zener.", w.Message);
    }

    [Fact]
    public void Una_resistencia_por_encima_de_su_potencia_dice_cuanta_disipa_y_cual_poner()
    {
        var c = With(("V1", "fuente_dc", null), ("R1", "resistencia_330", 10));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("V1", "-"));
        using var live = Live(c);
        var snap = live.Advance(0.01);
        Assert.Null(snap.Fault);
        var w = Assert.Single(snap.Warnings, w => w.Code == "POTENCIA_RESISTENCIA");
        Assert.Equal("R1 disipa 2,50 W y es de 250,00 mW: se calienta hasta quemarse. Con 5,0 V encima necesita al menos 100 Ω o una de más vatios.", w.Message);
    }

    [Fact]
    public void Un_zener_sin_resistencia_suficiente_dice_su_corriente_maxima()
    {
        var c = With(("V1", "fuente_dc", 12), ("R1", "resistencia_330", 22), ("D1", "zener", null));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("D1", "K"));
        c.Connect(new("D1", "A"), new("V1", "-"));
        using var live = Live(c);
        var w = Assert.Single(live.Advance(0.01).Warnings, w => w.Code == "ZENER_SOBRECORRIENTE");
        Assert.Matches("^D1 lleva .+ mA en inversa con un máximo de 180,00 mA: le falta la resistencia en serie que limita su corriente\\.$", w.Message);
    }

    [Fact]
    public void Un_LED_al_reves_con_9V_dice_la_inversa()
    {
        var c = With(("V1", "bateria_9v", null), ("R1", "resistencia_330", null), ("D1", "led_5mm_rojo", null));
        c.Connect(new("V1", "VCC"), new("D1", "K"));
        c.Connect(new("D1", "A"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("V1", "GND"));
        using var live = Live(c);
        var w = Assert.Single(live.Advance(0.01).Warnings, w => w.Code == "LED_INVERSA");
        Assert.Equal("D1 recibe 9,0 V en inversa y un LED aguanta unos 5,0 V: está al revés; el ánodo (pata larga) va hacia el positivo.", w.Message);
    }

    [Fact]
    public void Un_regulador_con_la_salida_a_masa_se_detiene_por_sobrecarga()
    {
        var catalog = StudentTestSupport.ExportedCatalog();
        var c = With(("V1", "Fuente_12V_5A", null), ("U1", "Regulador_7805", null), ("R1", "Resistencia_330", 1));
        c.Connect(new("V1", "+V1"), new("U1", "IN"));
        c.Connect(new("V1", "-V1"), new("U1", "GND"));
        c.Connect(new("U1", "OUT"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("U1", "GND"));
        using var live = new LiveSimulation(catalog);
        live.Set(c);
        var fault = live.Advance(0.05).Fault!;
        Assert.StartsWith("Sobrecarga de U1.OUT: está en su límite de 1,00 A y el circuito le pide más. La corriente va por U1.OUT → R1 (1 → 2) → U1.GND", fault.Message, StringComparison.Ordinal);
        Assert.Equal("R1", fault.Culprit);
    }

    [Fact]
    public void La_estacion_meteorologica_rejugada_no_da_ningun_corto_ni_falla()
    {
        var guide = GuideJson.ReadFile(Path.Combine(StudentTestSupport.Root, "guias", "estacion-meteorologica.json"));
        var session = new EditorSession(StudentTestSupport.ExportedCatalog());
        using var live = session.Live;
        GuideReplay.Run(session, guide, _ => { });
        live.Set(session.Views.Circuit);
        var snap = live.Advance(0.5);
        Assert.Null(snap.Fault);
        Assert.True(snap.Converged);
        Assert.DoesNotContain(snap.Warnings, w => w.Code is "LED_INVERSA" or "ELECTROLITICO_INVERSA" or "SOBRETENSION_CONDENSADOR" or "VGS_MOSFET" or "SOBRECORRIENTE_PIEZA" or "POTENCIA_RESISTENCIA" or "ZENER_SOBRECORRIENTE" or "SOBRECORRIENTE_PIN");
    }
}
