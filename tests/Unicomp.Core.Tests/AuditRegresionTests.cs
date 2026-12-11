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
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests;

/// <summary>Regresiones de la auditoría (A1-A8, M1-M20): placa y huecos inválidos, ids de catálogo desconocidos, guías rotas,
/// fuentes enfrentadas y alimentadas en punto fijo, PNP, relé, zener, pieza puentada, valor ≤ 0, fuente sin masa y reversión de Edit.</summary>
public class AuditRegresionTests
{
    private static readonly Vector3 Up = new(0, 1, 0);

    private static PinDefinition Pin(string name, PinRole role = PinRole.Passive, double? maxV = null, double? nomV = null)
        => new(name, PinKind.Leg, Vector3.Zero, Up, Role: role, MaxVoltage: maxV, NominalVoltage: nomV);

    private static ComponentDefinition Def(string id, ElectricalModel model, params PinDefinition[] pins)
        => new(id, id, "pruebas", "X", pins, new(model), new(SymbolKind.Module));

    private static ComponentDefinition DefE(string id, ElectricalSpec e, params PinDefinition[] pins)
        => new(id, id, "pruebas", "X", pins, e, new(SymbolKind.Module));

    private static ComponentPlacement Place(string id, ComponentDefinition entry, params int?[] nets)
        => new(id, entry, [.. entry.Pins.Select((p, i) => new PinPlacement(p.Name, nets[i]))]);

    private static string[] Codes(params ComponentPlacement[] components) => [.. WarningRules.Check(components).Select(w => w.Code)];

    // ---------- A1: huecos fuera de placa y cambio de protoboard ----------

    [Fact]
    public void SetBoard_a_400_rechaza_si_algo_queda_fuera_sin_tocar_nada()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("a", 40));
        Assert.False(views.SetBoard(BreadboardKind.Points400, false));
        Assert.Equal(BreadboardKind.Points830, views.Layout.Board);
        Assert.NotNull(views.Notice);
        Assert.Equal(new Hole("a", 40), views.Layout.PlacementOf(r)!.Anchor);
        // Sin nada fuera sí cambia y la historia sigue igual.
        views.RemoveComponent(r);
        Assert.True(views.SetBoard(BreadboardKind.Points400, false));
        Assert.Equal(BreadboardKind.Points400, views.Layout.Board);
    }

    [Fact]
    public void Ancla_o_hueco_invalido_degrada_en_vez_de_lanzar()
    {
        var catalog = TestCatalog.Create();
        var views = new CircuitViews(catalog);
        views.Circuit.Components.Add(new ComponentInstance("R1", "resistencia_330"));
        views.Layout.Placements.Add(new Placement("R1", views.Layout.NewBoard()!.Position(new Hole("a", 10)), 0, new Hole("a", 70)));
        views.Layout.Wires.Add(new LayoutWire("w9", Terminal.Of(new Hole("a", 70)), Terminal.Of(new Hole("b", 70))));
        var board = views.Layout.NewBoard()!;
        // Las patas de una pieza con ancla fuera rinden en «?»: avisa PIN_A_MEDIAS, no falla.
        var holes = AutoPlace3D.PinHoles(board, views.Layout.PlacementOf("R1")!, catalog.Get("resistencia_330")).ToList();
        Assert.All(holes, h => Assert.False(board.IsValid(h.Hole)));
        Assert.NotNull(AutoPlace3D.Nets(views.Circuit, views.Layout, catalog)); // antes lanzaba por NetOf(a70)
        Assert.Null(AutoPlace3D.Route(views.Layout.Wires[0], views.Circuit, views.Layout, catalog));
        Assert.Contains(CircuitAnalysis.Warnings(views.Circuit, catalog, views.Layout), w => w.Code == "PIN_A_MEDIAS" && w.ComponentId == "R1");
        var session = new EditorSession(catalog, views.Assembly);
        Assert.Null(session.TerminalPosition(views.Layout.Wires[0].A));
        Assert.DoesNotContain(session.Wires(), w => w.Id == "w9");
        _ = session.PinLabels().ToList();
        _ = session.Instances().ToList();
    }

    // ---------- A2: definitionId desconocido ----------

    [Fact]
    public void Montaje_con_modelo_desconocido_abre_sin_la_pieza_y_avisa()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("a", 10));
        var v = views.AddComponent("fuente_dc");
        views.Connect(new PinRef(v, "+"), new PinRef(r, "1"));
        var json = AssemblyJson.Write(views.Assembly);
        var a = AssemblyJson.Read(json.Replace("resistencia_330", "led_misterioso"));
        var dropped = AssemblyJson.DropUnknown(a, TestCatalog.Create());
        Assert.Equal([("R1", "led_misterioso")], dropped);
        Assert.Empty(a.Circuit.Wires);            // los cables de la pieza se van con ella
        Assert.Empty(a.Schematic.Wires);
        Assert.DoesNotContain(a.Layout3D.Placements, p => p.Reference == "R1");
        // P0.5: el montaje guarda la definición de respaldo de cada pieza; con ella la pieza abre aunque el catálogo no la tenga.
        var withFallback = new EditorSession(TestCatalog.Create(), AssemblyJson.Read(json.Replace("resistencia_330", "led_misterioso")));
        Assert.Contains(withFallback.Views.Circuit.Components, c => c.Reference == "R1" && c.DefinitionId == "led_misterioso");
        Assert.NotNull(withFallback.Views.Catalog.Find("led_misterioso"));
        // Sin respaldo (montaje escrito a mano o anterior a P0) la pieza se quita y se avisa.
        var handWritten = AssemblyJson.Read(json.Replace("resistencia_330", "led_misterioso"));
        Assert.NotEmpty(handWritten.Definitions);
        handWritten.Definitions = [];
        var session = new EditorSession(TestCatalog.Create(), handWritten);
        Assert.NotNull(session.Notice);
        Assert.Contains("led_misterioso", session.Notice);
        _ = session.PinLabels().ToList();          // ninguna vista lanza por el id que falta
        _ = session.Instances().ToList();
        _ = session.ValueLabels().ToList();
        _ = session.WarningIcons().ToList();
        _ = session.BentLegs().ToList();
        Assert.Null(session.TerminalPosition(Terminal.Of(new PinRef("R1", "1"))));
    }

    // ---------- A4: guía inválida al abrir el montaje ----------

    [Fact]
    public void Montaje_con_guia_rota_abre_sin_guia_y_avisa()
    {
        var bad = Path.Combine(Path.GetTempPath(), "guia-rota-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(bad, """{"title":"Rota","steps":[{"kind":"Connect","from":"sin punto","to":"S1.1"}]}""");
        try
        {
            var session = new EditorSession(TestCatalog.Create());
            using var file = new MemoryStream();
            session.Save(file, null);
            file.Position = 0;
            var a = UnicompFile.Load(file);
            a.GuidePath = bad;
            using var file2 = new MemoryStream();
            UnicompFile.Save(file2, a, null);
            file2.Position = 0;
            var back = new EditorSession(TestCatalog.Create());
            back.Load(file2);
            Assert.Null(back.Guide);
            Assert.NotNull(back.Notice);
            Assert.Contains("guía", back.Notice, StringComparison.OrdinalIgnoreCase);
        }
        finally { File.Delete(bad); }
    }

    // ---------- A5: fuentes enfrentadas ----------

    [Fact]
    public void Dos_fuentes_a_distinta_tension_en_la_misma_red_avisan()
    {
        var fuente5 = Def("f5", ElectricalModel.Supply, Pin("+", PinRole.PowerOut, nomV: 5), Pin("-", PinRole.Ground));
        var fuente12 = Def("f12", ElectricalModel.Supply, Pin("+", PinRole.PowerOut, nomV: 12), Pin("-", PinRole.Ground));
        var codes = Codes(Place("F1", fuente5, 1, 0), Place("F2", fuente12, 1, 0));
        Assert.Contains("FUENTES_ENFRENTADAS", codes);
        // A la misma tensión no enfrentan.
        Assert.DoesNotContain("FUENTES_ENFRENTADAS", Codes(Place("F1", fuente5, 1, 0), Place("F2", fuente5, 1, 0)));
        // Un PowerOut sin alimentación no impone tensión: la GVS apagada no enfrenta con los 12 V (A7).
        var gvs = Def("gvs", ElectricalModel.Module, Pin("VIN", PinRole.PowerIn), Pin("GND", PinRole.Ground), Pin("V", PinRole.PowerOut, nomV: 5));
        Assert.DoesNotContain("FUENTES_ENFRENTADAS", Codes(Place("F1", fuente12, 1, 0), Place("G1", gvs, null, 0, 1)));
        // Alimentada sí emite sus 5 V contra los 12.
        Assert.Contains("FUENTES_ENFRENTADAS", Codes(Place("F1", fuente12, 1, 0), Place("G1", gvs, 1, 0, 1)));
    }

    // ---------- A8 + M2 + M20: una fuente por salida, alimentación en punto fijo y masa obligatoria ----------

    [Fact]
    public void Fuente_sin_masa_avisa_y_no_simula_su_salida()
    {
        var sinMasa = DefE("fuente_flotante", new ElectricalSpec(ElectricalModel.Supply, 9), Pin("+", PinRole.PowerOut));
        Assert.Contains("FUENTE_SIN_GND", Codes(Place("V1", sinMasa, 1)));
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_flotante"));
        var s = CircuitAnalysis.Simulation(c, new ComponentCatalog(1, [sinMasa]));
        Assert.DoesNotContain("V1", s.Elements.Keys);   // ya no usa un pin cualquiera de referencia (M20)
        s.Simulator.Step(1e-3);
    }

    [Fact]
    public void Fuente_con_dos_salidas_alimenta_las_dos_y_el_emisor_en_cascada_tambien()
    {
        var fuente = DefE("fuente_dual", new ElectricalSpec(ElectricalModel.Supply, 12),
            Pin("+V1", PinRole.PowerOut, nomV: 12), Pin("+V2", PinRole.PowerOut, nomV: 12), Pin("-V1", PinRole.Ground), Pin("-V2", PinRole.Ground));
        var modulo = Def("modulo", ElectricalModel.Module, Pin("GND", PinRole.Ground), Pin("VIN", PinRole.PowerIn), Pin("3V3", PinRole.PowerOut, nomV: 3.3));
        var catalog = new ComponentCatalog(1, [fuente, modulo]);
        var c = new Circuit.Circuit();
        // El módulo va ANTES que la fuente: con la propagación de una pasada no emitía nunca (M2).
        c.Components.Add(new ComponentInstance("M1", "modulo"));
        c.Components.Add(new ComponentInstance("V1", "fuente_dual"));
        c.Connect(new PinRef("V1", "-V1"), new PinRef("V1", "-V2"));
        c.Connect(new PinRef("V1", "+V2"), new PinRef("M1", "VIN"));
        c.Connect(new PinRef("M1", "GND"), new PinRef("V1", "-V1"));
        var s = CircuitAnalysis.Simulation(c, catalog);
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        Assert.Equal(12, s.Simulator.Voltage(s.Nodes.Node(new PinRef("V1", "+V2"))), 3);
        Assert.Equal(3.3, s.Simulator.Voltage(s.Nodes.Node(new PinRef("M1", "3V3"))), 2);
    }

    /// <summary>Dos salidas de una fuente puenteadas entre sí (o unidas por bonds en el catálogo) son una sola fuente: dos ideales en paralelo dejaban la matriz singular.</summary>
    [Fact]
    public void Fuente_con_las_dos_salidas_puenteadas_sigue_dando_su_tension()
    {
        var fuente = DefE("fuente_dual", new ElectricalSpec(ElectricalModel.Supply, 12),
            Pin("+V1", PinRole.PowerOut, nomV: 12), Pin("+V2", PinRole.PowerOut, nomV: 12), Pin("-V1", PinRole.Ground), Pin("-V2", PinRole.Ground));
        var carga = DefE("carga", new ElectricalSpec(ElectricalModel.Resistor, 1000), Pin("1"), Pin("2"));
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dual"));
        c.Components.Add(new ComponentInstance("R1", "carga"));
        c.Connect(new PinRef("V1", "+V1"), new PinRef("V1", "+V2"));
        c.Connect(new PinRef("V1", "-V1"), new PinRef("V1", "-V2"));
        c.Connect(new PinRef("V1", "+V2"), new PinRef("R1", "1"));
        c.Connect(new PinRef("R1", "2"), new PinRef("V1", "-V1"));
        var s = CircuitAnalysis.Simulation(c, new ComponentCatalog(1, [fuente, carga]));
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        Assert.Equal(0.012, Math.Abs(s.Elements["R1"].Current), 4);
    }

    /// <summary>El riel de una placa GVS: dos salidas del mismo emisor unidas por dentro son una sola fuente, no dos ideales en paralelo.</summary>
    [Fact]
    public void Emisor_con_dos_salidas_en_el_mismo_riel_sigue_simulando()
    {
        var placa = Def("placa_gvs", ElectricalModel.Module, Pin("GND", PinRole.Ground), Pin("5V.1", PinRole.PowerOut, nomV: 5), Pin("5V.2", PinRole.PowerOut, nomV: 5));
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("M1", "placa_gvs"));
        c.Connect(new PinRef("M1", "5V.1"), new PinRef("M1", "5V.2"));
        var s = CircuitAnalysis.Simulation(c, new ComponentCatalog(1, [placa]));
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        Assert.Equal(5, s.Simulator.Voltage(s.Nodes.Node(new PinRef("M1", "5V.2"))), 3);
    }

    /// <summary>Una fuente puesta a 5 V en el pin 5V de una placa que ya lo emite (ESP32 por USB): misma tensión en el mismo par, una sola fuente.</summary>
    [Fact]
    public void Fuente_de_la_misma_tension_sobre_la_salida_de_un_emisor_sigue_simulando()
    {
        var pila = DefE("pila", new ElectricalSpec(ElectricalModel.Supply, 9), Pin("+", PinRole.PowerOut), Pin("-", PinRole.Ground));
        var placa = Def("placa", ElectricalModel.Microcontroller, Pin("GND", PinRole.Ground), Pin("5V", PinRole.PowerOut, nomV: 5), Pin("3V3", PinRole.PowerOut, nomV: 3.3));
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "pila") { Value = 5 });
        c.Components.Add(new ComponentInstance("M1", "placa"));
        c.Connect(new PinRef("V1", "+"), new PinRef("M1", "5V"));
        c.Connect(new PinRef("V1", "-"), new PinRef("M1", "GND"));
        var s = CircuitAnalysis.Simulation(c, new ComponentCatalog(1, [pila, placa]));
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        Assert.Equal(5, s.Simulator.Voltage(s.Nodes.Node(new PinRef("M1", "5V"))), 3);
        Assert.Equal(3.3, s.Simulator.Voltage(s.Nodes.Node(new PinRef("M1", "3V3"))), 3);
    }

    /// <summary>Una fuente externa de 5 V en el pin 5V del ESP32 que alimenta un motor de 1 A: la fuente rígida es la de la pila, y el 5V del micro no se apunta como salida suya (aviso falso de SOBRECORRIENTE_SALIDA).</summary>
    [Fact]
    public void Fuente_externa_sobre_el_5V_del_micro_no_cuenta_como_salida_del_micro()
    {
        var pila = DefE("pila", new ElectricalSpec(ElectricalModel.Supply, 9), Pin("+", PinRole.PowerOut), Pin("-", PinRole.Ground));
        var placa = Def("placa", ElectricalModel.Microcontroller, Pin("GND", PinRole.Ground), Pin("5V", PinRole.PowerOut, nomV: 5) with { MaxCurrent = 0.5 },
            Pin("3V3", PinRole.PowerOut, nomV: 3.3) with { MaxCurrent = 0.5 });
        var carga = DefE("carga", new ElectricalSpec(ElectricalModel.Resistor, 5), Pin("1"), Pin("2"));
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "pila") { Value = 5 });
        c.Components.Add(new ComponentInstance("M1", "placa"));
        c.Components.Add(new ComponentInstance("R1", "carga"));
        c.Connect(new PinRef("V1", "+"), new PinRef("M1", "5V"));
        c.Connect(new PinRef("V1", "-"), new PinRef("M1", "GND"));
        c.Connect(new PinRef("V1", "+"), new PinRef("R1", "1"));
        c.Connect(new PinRef("V1", "-"), new PinRef("R1", "2"));
        var catalog = new ComponentCatalog(1, [pila, placa, carga]);
        var s = CircuitAnalysis.Simulation(c, catalog);
        Assert.Equal(["V1.+", "M1.3V3"], s.Outputs.Select(o => $"{o.Pin.Component}.{o.Pin.Pin}"));
        Assert.DoesNotContain(CircuitAnalysis.Warnings(c, catalog), w => w.Code == "SOBRECORRIENTE_SALIDA");
    }

    /// <summary>Solo se funden las fuentes de la misma tensión: dos salidas de 5 y 12 V puenteadas siguen sin converger, como dice FUENTES_ENFRENTADAS.</summary>
    [Fact]
    public void Salidas_de_distinta_tension_puenteadas_no_convergen()
    {
        var fuente = DefE("fuente_atx", new ElectricalSpec(ElectricalModel.Supply, 12),
            Pin("+5V", PinRole.PowerOut, nomV: 5), Pin("+12V", PinRole.PowerOut, nomV: 12), Pin("GND", PinRole.Ground));
        Assert.Contains("FUENTES_ENFRENTADAS", Codes(Place("V1", fuente, 1, 1, 0)));
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_atx"));
        c.Connect(new PinRef("V1", "+5V"), new PinRef("V1", "+12V"));
        var s = CircuitAnalysis.Simulation(c, new ComponentCatalog(1, [fuente]));
        s.Simulator.Step(1e-3);
        Assert.False(s.Simulator.Converged);
    }

    // ---------- A6: PNP ----------

    [Fact]
    public void Bc557_pnp_conduce_con_la_base_a_masa()
    {
        var pnp = DefE("bc557", new ElectricalSpec(ElectricalModel.Bjt, 100, Pnp: true), Pin("C"), Pin("B"), Pin("E"));
        var r = Def("r", ElectricalModel.Resistor, Pin("1"), Pin("2"));
        var fuente = TestCatalog.Create().Get("fuente_dc");
        var catalog = new ComponentCatalog(1, [fuente, pnp, r]);
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("Q1", "bc557"));
        c.Components.Add(new ComponentInstance("R1", "r", 1000));
        c.Components.Add(new ComponentInstance("R2", "r", 10000));
        c.Connect(new PinRef("V1", "+"), new PinRef("Q1", "E"));   // emisor a +5 V
        c.Connect(new PinRef("Q1", "B"), new PinRef("R2", "1"));  // base a masa por 10 k
        c.Connect(new PinRef("R2", "2"), new PinRef("V1", "-"));
        c.Connect(new PinRef("Q1", "C"), new PinRef("R1", "1"));  // colector a masa por 1 k
        c.Connect(new PinRef("R1", "2"), new PinRef("V1", "-"));
        var s = CircuitAnalysis.Simulation(c, catalog);
        Assert.IsType<Bjt>(s.Elements["Q1"]);
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        Assert.True(s.Simulator.Voltage(s.Nodes.Node(new PinRef("Q1", "C"))) > 3,
            "un PNP con la base a masa conduce y el colector sube; con NPN quedaría en ~0");
    }

    // ---------- M1: relé ----------

    [Fact]
    public void Rele_1CH_siguiendo_su_senal_in()
    {
        var rele = DefE("rele_1ch", new ElectricalSpec(ElectricalModel.Relay),
            Pin("COM"), Pin("NC"), Pin("NO"), Pin("VCC", PinRole.PowerIn), Pin("GND", PinRole.Ground), Pin("IN", PinRole.Input));
        var fuente = TestCatalog.Create().Get("fuente_dc");
        var catalog = new ComponentCatalog(1, [fuente, rele]);
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("K1", "rele_1ch"));
        c.Connect(new PinRef("V1", "+"), new PinRef("K1", "IN"));
        c.Connect(new PinRef("K1", "GND"), new PinRef("V1", "-"));
        var s = CircuitAnalysis.Simulation(c, catalog);
        Assert.IsType<Relay>(s.Elements["K1"]);
        for (int i = 0; i < 40; i++) s.Simulator.Step(1e-3);
        Assert.True(((Relay)s.Elements["K1"]).Energized);
        // Sin señal en IN no se energiza.
        var c2 = new Circuit.Circuit();
        c2.Components.Add(new ComponentInstance("K1", "rele_1ch"));
        var s2 = CircuitAnalysis.Simulation(c2, catalog);
        s2.Simulator.Step(1e-3);
        Assert.False(((Relay)s2.Elements["K1"]).Energized);
    }

    // ---------- M9: zener ----------

    [Fact]
    public void Zener_recorta_en_inversa_a_su_tension()
    {
        var zener = DefE("zener", new ElectricalSpec(ElectricalModel.Diode, 5.1, MaxVoltage: 5.1, Zener: true), Pin("A", PinRole.Anode), Pin("K", PinRole.Cathode));
        var fuente12 = DefE("f12", new ElectricalSpec(ElectricalModel.Supply, 12), Pin("+", PinRole.PowerOut, nomV: 12), Pin("-", PinRole.Ground));
        var r = Def("r", ElectricalModel.Resistor, Pin("1"), Pin("2"));
        var catalog = new ComponentCatalog(1, [fuente12, zener, r]);
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "f12"));
        c.Components.Add(new ComponentInstance("D1", "zener"));
        c.Components.Add(new ComponentInstance("R1", "r", 1000));
        c.Connect(new PinRef("V1", "+"), new PinRef("R1", "1"));
        c.Connect(new PinRef("R1", "2"), new PinRef("D1", "K"));   // cátodo a +12 por 1 k: inversa
        c.Connect(new PinRef("D1", "A"), new PinRef("V1", "-"));
        var s = CircuitAnalysis.Simulation(c, catalog);
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        Assert.InRange(s.Simulator.Voltage(s.Nodes.Node(new PinRef("D1", "K"))), 4.5, 5.8);
    }

    [Theory]
    [InlineData(22, true)]     // (12 − 5,1) / 22 ≈ 0,31 A > 0,18 A
    [InlineData(1000, false)]  // ≈ 6,9 mA
    public void Zener_por_encima_de_su_corriente_maxima_se_pone_al_rojo(double ohms, bool hot)
    {
        var zener = DefE("zener", new ElectricalSpec(ElectricalModel.Diode, 5.1, MaxVoltage: 5.1, MaxCurrent: 0.18, Zener: true), Pin("A", PinRole.Anode), Pin("K", PinRole.Cathode));
        var fuente12 = DefE("f12", new ElectricalSpec(ElectricalModel.Supply, 12), Pin("+", PinRole.PowerOut, nomV: 12), Pin("-", PinRole.Ground));
        var r = Def("r", ElectricalModel.Resistor, Pin("1"), Pin("2"));
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "f12"));
        c.Components.Add(new ComponentInstance("D1", "zener"));
        c.Components.Add(new ComponentInstance("R1", "r", ohms));
        c.Connect(new PinRef("V1", "+"), new PinRef("R1", "1"));
        c.Connect(new PinRef("R1", "2"), new PinRef("D1", "K"));
        c.Connect(new PinRef("D1", "A"), new PinRef("V1", "-"));
        using var live = new LiveSimulation(new ComponentCatalog(1, [fuente12, zener, r]));
        live.Set(c);
        var snap = live.Advance(1e-3);

        Assert.Equal(hot, snap.Overheated.Contains("D1"));
        // La corriente de la pieza es la terminal K→A (positiva en inversa, como la de R1): la barra del inspector compara su valor absoluto con el máximo.
        Assert.Equal((12 - snap.Voltage(new PinRef("D1", "K"))!.Value) / ohms, snap.Current("D1"), 3);
    }

    // ---------- M5 + M10 + M18: pieza puentada, LED RGB y valor ≤ 0 ----------

    [Fact]
    public void Dos_patas_de_la_misma_pieza_en_una_red_avisan()
    {
        var res = Def("r", ElectricalModel.Resistor, Pin("1"), Pin("2"));
        var led = Def("led", ElectricalModel.Led, Pin("A", PinRole.Anode), Pin("K", PinRole.Cathode));
        var pulsador = Def("pulsador", ElectricalModel.Switch, Pin("1"), Pin("2"), Pin("3"), Pin("4")) with { Bonds = [["1", "3"], ["2", "4"]] };
        Assert.Contains("PIEZA_PUENTEADA", Codes(Place("R1", res, 1, 1)));
        Assert.Contains("PIEZA_PUENTEADA", Codes(Place("D1", led, 1, 1)));
        // Las patas ya unidas por dentro (1-3) no avisan; el 2-4 en la misma red es el otro contacto cerrado, tampoco.
        Assert.DoesNotContain("PIEZA_PUENTEADA", Codes(Place("S1", pulsador, 1, 1, 1, 1)));
    }

    [Fact]
    public void Led_rgb_module_cae_en_las_reglas_del_led()
    {
        var rgb = Def("led_rgb", ElectricalModel.Module, Pin("R", PinRole.Anode), Pin("G", PinRole.Anode), Pin("B", PinRole.Anode), Pin("C", PinRole.Cathode));
        var fuente = Def("f", ElectricalModel.Supply, Pin("+", PinRole.PowerOut, nomV: 5), Pin("-", PinRole.Ground));
        Assert.Contains("LED_SIN_RESISTENCIA", Codes(Place("F1", fuente, 1, 0), Place("D1", rgb, null, null, 1, 0)));
        Assert.Contains("LED_INVERTIDO", Codes(Place("F1", fuente, 1, 0), Place("D1", rgb, null, null, 0, 1)));
    }

    [Fact]
    public void Valor_cero_o_negativo_avisa_y_se_simula_con_el_minimo()
    {
        var res = Def("r", ElectricalModel.Resistor, Pin("1"), Pin("2"));
        Assert.Contains("VALOR_NO_VALIDO", Codes(new ComponentPlacement("R1", res, [new("1", 1), new("2", 2)], Value: 0)));
        var fuente = TestCatalog.Create().Get("fuente_dc");
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("R1", "r", 0));
        c.Connect(new PinRef("V1", "+"), new PinRef("R1", "1"));
        c.Connect(new PinRef("R1", "2"), new PinRef("V1", "-"));
        var s = CircuitAnalysis.Simulation(c, new ComponentCatalog(1, [fuente, res]));
        s.Simulator.Step(1e-3);   // no cuelga ni NaN con R ≤ 0
        Assert.True(s.Simulator.Converged);
    }

    // ---------- M16: Edit revierte si el cambio falla ----------

    [Fact]
    public void Edit_que_falla_deja_el_montaje_como_estaba()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var before = views.Snapshot;
        // Colocar en un hueco que no existe: la pieza se añade y Plug lanza; sin reversión quedaría a medias.
        Assert.ThrowsAny<Exception>(() => views.AddComponent("resistencia_330", anchor3D: new Hole("a", 70)));
        Assert.Empty(views.Circuit.Components);
        Assert.Empty(views.Layout.Placements);
        Assert.Equal(before, views.Snapshot);
        Assert.False(views.History.CanUndo);
    }

    // ---------- M17: un fallo del análisis deja AVISOS_FALLO, no silencio ----------

    [Fact]
    public async Task Analisis_que_falla_deja_aviso_degradado()
    {
        var session = new EditorSession(TestCatalog.Create());
        // Una guía con un pin mal escrito que GuideRunner no puede parsear rompe el análisis.
        session.OpenGuide(new Guide { Steps = [new GuideStep(GuideStepKind.Connect, "x", From: "sin punto", To: "S1.1")] });
        await session.Analysis;
        var w = Assert.Single(session.Warnings);
        Assert.Equal("AVISOS_FALLO", w.Code);
        Assert.Equal("Avisos sin calcular", WarningTexts.Explain(w).Title);
    }
}
