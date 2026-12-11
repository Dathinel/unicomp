// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Vec3 = System.Numerics.Vector3;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Tests.Ngspice;

namespace Unicomp.Core.Tests;

/// <summary>Corriente por tramo: la de cada pin es la de la rama de su elemento y la de cada cable sale de Kirchhoff sobre el árbol de cables de su red, no «la del primer componente de la red».</summary>
public class BranchCurrentsTests
{
    private static readonly Breadboard Board = new(BreadboardKind.Points830);

    private static Ray Over(Hole hole) => new(Board.Position(hole).ToNumerics() + Vec3.UnitY * 0.2f, -Vec3.UnitY);

    private static readonly Catalog.ComponentCatalog Exported = StudentTestSupport.ExportedCatalog();

    private static (SimulationSnapshot Snap, Dictionary<string, double> Wires) Resolver(Circuit.Circuit circuit, Catalog.ComponentCatalog? catalog = null)
    {
        catalog ??= SpiceExportTests.Catalog;
        using var live = new LiveSimulation(catalog);
        live.Set(circuit);
        live.Advance(0.05);
        var snap = live.Advance(0.01);
        return (snap, BranchCurrents.Wires(circuit, catalog, snap.PinCurrents));
    }

    [Fact]
    public void Divisor_con_tres_ramas_cada_tramo_lleva_la_suma_de_las_ramas_que_cuelgan_de_el()
    {
        // 5 V sobre 1k, 2k y 500 Ω encadenadas con cables: 5, 2,5 y 10 mA.
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k", "R2 Resistencia_1k 2000", "R3 Resistencia_1k 500"],
            "V1.VCC R1.1", "R1.1 R2.1", "R2.1 R3.1", "R3.2 R2.2", "R2.2 R1.2", "R1.2 V1.GND");
        var (snap, wires) = Resolver(c);
        Assert.Equal(0.0175, wires["w1"], 6);
        Assert.Equal(0.0125, wires["w2"], 6);
        Assert.Equal(0.0100, wires["w3"], 6);
        Assert.Equal(0.0100, wires["w4"], 6);
        Assert.Equal(0.0125, wires["w5"], 6);
        Assert.Equal(0.0175, wires["w6"], 6);
        // Por los pines: entra por la pata 1 de cada resistencia y sale por la 2; la fuente la entrega por VCC y la recoge por GND.
        Assert.Equal(0.0025, snap.PinCurrent(new("R2", "1"))!.Value, 6);
        Assert.Equal(-0.0025, snap.PinCurrent(new("R2", "2"))!.Value, 6);
        Assert.Equal(-0.0175, snap.PinCurrent(new("V1", "VCC"))!.Value, 6);
        Assert.Equal(0.0175, snap.PinCurrent(new("V1", "GND"))!.Value, 6);
    }

    [Fact]
    public void Nudo_de_masa_con_cuatro_retornos_cada_cable_lleva_la_corriente_de_su_rama_y_hacia_la_masa()
    {
        // Estrella: cuatro cables de VCC a cada resistencia y cuatro retornos al pin de masa. 5, 2,5, 10 y 1 mA.
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k", "R2 Resistencia_1k 2000", "R3 Resistencia_1k 500", "R4 Resistencia_1k 5000"],
            "V1.VCC R1.1 R2.1 R3.1 R4.1", "V1.GND R1.2 R2.2 R3.2 R4.2");
        var (_, wires) = Resolver(c);
        double[] ramas = [0.005, 0.0025, 0.010, 0.001];
        for (int k = 0; k < 4; k++)
        {
            // w1..w4 salen de VCC (A) hacia la resistencia (B): positiva. w5..w8 están tendidos de GND (A) a la resistencia (B) y la corriente vuelve: negativa.
            Assert.Equal(ramas[k], wires[$"w{k + 1}"], 6);
            Assert.Equal(-ramas[k], wires[$"w{k + 5}"], 6);
        }
    }

    [Fact]
    public void Un_cable_sin_corriente_marca_cero_y_dos_cables_en_paralelo_se_reparten_la_suya()
    {
        // R2 cuelga de VCC con la otra pata al aire; w4 repite w1 (dos cables en paralelo entre los mismos pines) tendido al revés.
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k", "R2 Resistencia_1k"],
            "V1.VCC R1.1", "R1.2 V1.GND", "R1.1 R2.1", "R1.1 V1.VCC");
        var (snap, wires) = Resolver(c);
        Assert.Equal(0.0025, wires["w1"], 6);
        Assert.Equal(0.005, wires["w2"], 6);
        Assert.Equal(0, wires["w3"], 9);
        Assert.Equal(-0.0025, wires["w4"], 6);
        Assert.Equal(0, snap.PinCurrent(new("R2", "1"))!.Value, 9);
    }

    [Fact]
    public void Un_lazo_cerrado_por_los_pines_unidos_de_una_pieza_reparte_la_corriente_entre_sus_cables()
    {
        // Las cuatro masas del L293D (unidas por dentro) cada una al negativo: el retorno de la carga va a partes iguales, no todo por un cable.
        var c293 = SpiceExportTests.Montar(["V1 Fuente_12V_5A 5", "U1 L293D", "R1 Resistencia_330"],
            "V1.+V1 U1.8", "V1.+V1 U1.16", "V1.+V1 U1.1", "V1.+V1 U1.2", "V1.-V1 U1.7",
            "V1.-V1 U1.4", "V1.-V1 U1.5", "V1.-V1 U1.12", "V1.-V1 U1.13", "U1.3 R1.1", "R1.2 U1.6");
        var (snap, wires) = Resolver(c293, Exported);
        double load = snap.PinCurrent(new("R1", "1"))!.Value;
        for (int k = 6; k <= 9; k++) Assert.Equal(-load / 4, wires[$"w{k}"], load * 0.01);
        Assert.Equal(load, wires["w1"], 9);

        // Display con sus dos comunes (3 y 8, unidos por dentro) cableados los dos a la resistencia.
        var display = SpiceExportTests.Montar(["V1 Fuente_12V_5A 5", "R1 Resistencia_330", "D1 Display_7seg_5611"],
            "V1.+V1 R1.1", "R1.2 D1.3", "R1.2 D1.8", "D1.1 V1.-V1");
        (snap, wires) = Resolver(display, Exported);
        load = snap.PinCurrent(new("R1", "1"))!.Value;
        Assert.True(load > 5e-3);
        Assert.Equal(load / 2, wires["w2"], load * 0.01);
        Assert.Equal(load / 2, wires["w3"], load * 0.01);
    }

    [Fact]
    public void En_el_montaje_3D_dos_puentes_del_riel_a_la_misma_tira_llevan_media_corriente_cada_uno()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("resistencia_330");
        s.MoveCursor(Over(new Hole("c", 10)));
        s.Click(Over(new Hole("c", 10)));
        var supply = s.Views.AddComponent("fuente_dc");
        string Cable(Terminal a, Terminal b) { s.Views.Connect3D(a, b); return s.Views.Layout.Wires[^1].Id; }
        Cable(Terminal.Of(new PinRef(supply, "+")), Terminal.Of(new Hole("top+", 5)));
        Cable(Terminal.Of(new Hole("top-", 5)), Terminal.Of(new PinRef(supply, "-")));
        string first = Cable(Terminal.Of(new Hole("top+", 8)), Terminal.Of(new Hole("a", 10)));
        string second = Cable(Terminal.Of(new Hole("b", 10)), Terminal.Of(new Hole("top+", 12)));
        Cable(Terminal.Of(new Hole("e", 14)), Terminal.Of(new Hole("top-", 14)));
        s.ViewsChanged();
        s.Settle();
        s.Live.Advance(0.05);
        var flows = s.Flows().ToDictionary(f => f.Id, f => (double)f.Amps);
        Assert.Equal(2.5 / 330, flows[first], 5);
        Assert.Equal(-2.5 / 330, flows[second], 5);
        Assert.Equal("7,576 mA", s.ReadWireAmps(first).Text);
    }

    [Fact]
    public void Dos_pines_de_una_pieza_en_la_misma_red_llevan_cada_uno_su_corriente()
    {
        // Display de ánodo común con una sola resistencia en el común y siete cátodos directos a masa: cada cátodo lleva la de su segmento.
        string[] catodos = ["1", "2", "4", "6", "7", "9", "10"];
        var c = SpiceExportTests.Montar(["V1 Fuente_12V_5A 5", "R1 Resistencia_330", "D1 Display_7seg_5611"],
            ["V1.+V1 R1.1", "R1.2 D1.3", .. catodos.Select(k => $"V1.-V1 D1.{k}")]);
        var (snap, wires) = Resolver(c, Exported);
        double total = snap.PinCurrent(new("R1", "1"))!.Value;
        Assert.True(total > 5e-3);
        Assert.Equal(total, snap.PinCurrent(new("D1", "3"))!.Value, 9);
        foreach (string k in catodos) Assert.Equal(-total / 7, snap.PinCurrent(new("D1", k))!.Value, 9);
        Assert.Equal(0, snap.PinCurrent(new("D1", "5"))!.Value, 9);
        for (int k = 0; k < 7; k++) Assert.Equal(-total / 7, wires[$"w{k + 3}"], 9);

        // Fuente doble con las dos masas unidas: el retorno de cada salida entra por su propia masa.
        var doble = SpiceExportTests.Montar(["V1 Fuente_12V_5A 5", "R1 Resistencia_1k", "R2 Resistencia_330"],
            "V1.+V1 R1.1", "R1.2 V1.-V1", "V1.+V2 R2.1", "R2.2 V1.-V2", "V1.-V1 V1.-V2");
        var (pins, _) = Resolver(doble, Exported);
        Assert.Equal(0.005, pins.PinCurrent(new("V1", "-V1"))!.Value, 6);
        Assert.Equal(5.0 / 330, pins.PinCurrent(new("V1", "-V2"))!.Value, 6);
    }

    [Fact]
    public void La_fuente_de_un_micro_carga_en_sus_propios_pines_sin_depender_del_orden_ni_de_un_GPIO_a_masa()
    {
        // Un GPIO puesto a masa no se lleva el retorno de la salida de 3V3: vuelve por GND.
        var gpio = SpiceExportTests.Montar(["U3 ESP32_DevKit_38P", "R1 Resistencia_1k"], "U3.3V3 R1.1", "R1.2 U3.GND", "U3.G4 U3.GND");
        var (snap, wires) = Resolver(gpio);
        Assert.Equal(0.0033, snap.PinCurrent(new("U3", "GND"))!.Value, 6);
        Assert.Equal(0, snap.PinCurrent(new("U3", "G4"))!.Value, 9);
        Assert.Equal(0, wires["w3"], 9);

        // Un regulador colocado antes que el micro y unido a su pin de 5 V no se apunta la corriente de la fuente rígida del micro.
        foreach (string[] orden in new[] { new[] { "U1 ldo_7805", "U3 ESP32_DevKit_38P" }, ["U3 ESP32_DevKit_38P", "U1 ldo_7805"] })
        {
            var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 12", .. orden, "R1 Resistencia_1k"],
                "V1.VCC U1.IN", "U1.OUT U3.5V", "U3.5V R1.1", "V1.GND U1.GND U3.GND R1.2");
            var (pins, _) = Resolver(c);
            Assert.Equal(-0.005, pins.PinCurrent(new("U3", "5V"))!.Value, 6);
            Assert.Equal(0, pins.PinCurrent(new("U1", "OUT"))!.Value, 6);
        }
    }

    /// <summary>Todos los pines tienen corriente y en cada nodo suman cero.</summary>
    private static void Kirchhoff(Circuit.Circuit circuit, SimulationSnapshot snap)
    {
        var pins = circuit.Components.SelectMany(c => Exported.Get(c.DefinitionId).Pins.Select(p => new PinRef(c.Reference, p.Name))).ToList();
        Assert.All(pins, p => Assert.True(snap.PinCurrent(p) is not null, $"{p} sin corriente"));
        foreach (var node in pins.GroupBy(p => snap.Nodes.Node(p)))
            Assert.True(Math.Abs(node.Sum(p => snap.PinCurrent(p)!.Value)) < 1e-7, $"nodo de {node.First()}: suma {node.Sum(p => snap.PinCurrent(p)!.Value)}");
    }

    [Fact]
    public void Un_modulo_con_dos_pines_en_la_misma_red_da_la_corriente_de_cada_uno_y_de_sus_cables()
    {
        // NE555 con 8 y 4 cada uno al positivo y la salida alta sobre 330 Ω: la carga entra por el 8 y RESET no lleva nada.
        var c555 = SpiceExportTests.Montar(["V1 Fuente_12V_5A", "U1 NE555", "R1 Resistencia_330"],
            "V1.+V1 U1.8", "V1.+V1 U1.4", "U1.2 U1.6", "U1.2 V1.-V1", "U1.1 V1.-V1", "U1.3 R1.1", "R1.2 V1.-V1");
        var (snap, wires) = Resolver(c555, Exported);
        double load = snap.PinCurrent(new("R1", "1"))!.Value;
        Assert.Equal(12.0 / 340, load, 6);
        Assert.Equal(load, wires["w1"], 9);
        Assert.Equal(0, wires["w2"], 9);
        Assert.Equal(load, snap.PinCurrent(new("U1", "8"))!.Value, 9);
        Assert.Equal(-load, snap.PinCurrent(new("U1", "3"))!.Value, 9);
        Assert.Equal(0, snap.PinCurrent(new("U1", "2"))!.Value, 12);
        Kirchhoff(c555, snap);

        // L293D con EN e IN1 al positivo, IN2 a masa y sus cuatro masas al negativo: la carga entra por VS (8) y vuelve por masa.
        var c293 = SpiceExportTests.Montar(["V1 Fuente_12V_5A 5", "U1 L293D", "R1 Resistencia_330"],
            "V1.+V1 U1.8", "V1.+V1 U1.16", "V1.+V1 U1.1", "V1.+V1 U1.2", "V1.-V1 U1.7",
            "V1.-V1 U1.4", "V1.-V1 U1.5", "V1.-V1 U1.12", "V1.-V1 U1.13", "U1.3 R1.1", "R1.2 U1.6");
        (snap, wires) = Resolver(c293, Exported);
        load = snap.PinCurrent(new("R1", "1"))!.Value;
        Assert.True(load > 5e-3);
        Assert.Equal(load, wires["w1"], 9);
        Assert.Equal(0, wires["w2"], 9);
        Assert.Equal(0, wires["w3"], 9);
        Assert.Equal(-load, wires["w6"] + wires["w7"] + wires["w8"] + wires["w9"], 9);
        Kirchhoff(c293, snap);

        // Fuente, buck y LM358 de seguidor: el cable de OUT+ al pin 8 lleva lo que el op-amp entrega a su carga.
        var buck = SpiceExportTests.Montar(["V1 Fuente_12V_5A", "U1 Buck_LM2596", "U2 LM358", "R1 Resistencia_1k", "R2 Resistencia_1k", "R3 Resistencia_330"],
            "V1.+V1 U1.IN+", "V1.-V1 U1.IN-", "U1.OUT+ U2.8", "U1.OUT- U2.4", "U1.OUT+ R1.1", "R1.2 R2.1", "R2.2 U1.OUT-", "R1.2 U2.3",
            "U2.2 U2.1", "U2.1 R3.1", "R3.2 U1.OUT-", "U2.5 U1.OUT-", "U2.6 U1.OUT-");
        (snap, wires) = Resolver(buck, Exported);
        load = snap.PinCurrent(new("R3", "1"))!.Value;
        Assert.Equal(2.5 / 330, load, 4);
        // Más su consumo en reposo (0,7 mA del LM358 del catálogo).
        Assert.Equal(snap.PinCurrent(new("U2", "8"))!.Value, wires["w3"], 9);
        Assert.InRange(wires["w3"] - load, 0.6e-3, 0.8e-3);
        // Por la masa del LM358 solo vuelve su consumo: lo que entrega a la carga vuelve por R3.
        Assert.InRange(Math.Abs(wires["w4"]), 0.6e-3, 0.8e-3);
        Assert.True(snap.PinCurrent(new("U1", "IN+"))!.Value > load / 2);
        Kirchhoff(buck, snap);
    }

    [Fact]
    public void Los_demas_modulos_tambien_reparten_su_corriente_entre_sus_pines()
    {
        // 7805 que alimenta un 74HC14 con una salida alta sobre 1 kΩ.
        var c = SpiceExportTests.Montar(["V1 Fuente_12V_5A", "U1 Regulador_7805", "U2 74HC14", "R1 Resistencia_1k"],
            "V1.+V1 U1.IN", "V1.-V1 U1.GND", "U1.OUT U2.14", "V1.-V1 U2.7", "U2.1 V1.-V1", "U2.2 R1.1", "R1.2 V1.-V1");
        var (snap, wires) = Resolver(c, Exported);
        Assert.Equal(5.0 / 1050, snap.PinCurrent(new("R1", "1"))!.Value, 4);
        Assert.Equal(snap.PinCurrent(new("R1", "1"))!.Value, wires["w3"], 9);
        Kirchhoff(c, snap);

        // L298N: la carga entre OUT1 y OUT2 y otra en su salida auxiliar de 5 V.
        c = SpiceExportTests.Montar(["V1 Fuente_12V_5A", "U1 L298N", "R1 Resistencia_330", "R2 Resistencia_1k"],
            "V1.+V1 U1.12V", "V1.-V1 U1.GND", "U1.5V U1.ENA", "U1.5V U1.IN1", "U1.IN2 V1.-V1", "U1.OUT1 R1.1", "R1.2 U1.OUT2", "U1.5V R2.1", "R2.2 V1.-V1");
        (snap, _) = Resolver(c, Exported);
        Assert.True(snap.PinCurrent(new("R1", "1"))!.Value > 0.02);
        Assert.Equal(-snap.PinCurrent(new("R2", "1"))!.Value, snap.PinCurrent(new("U1", "5V"))!.Value, 9);
        Kirchhoff(c, snap);

        // Optoacoplador y LED RGB.
        c = SpiceExportTests.Montar(["V1 Fuente_12V_5A 5", "U1 PC817_x2", "R1 Resistencia_330", "R2 Resistencia_1k", "D1 LED_RGB_5mm", "R3 Resistencia_330", "R4 Resistencia_330"],
            "V1.+V1 R1.1 R2.1 R3.1 R4.1", "R1.2 U1.IN1", "R2.2 U1.OUT1", "V1.-V1 U1.GND D1.C", "R3.2 D1.R", "R4.2 D1.B");
        (snap, _) = Resolver(c, Exported);
        Assert.Equal(snap.PinCurrent(new("R2", "1"))!.Value, snap.PinCurrent(new("U1", "OUT1"))!.Value, 9);
        Assert.True(snap.PinCurrent(new("U1", "OUT1"))!.Value > 4e-3);
        Assert.Equal(snap.PinCurrent(new("R3", "1"))!.Value, snap.PinCurrent(new("D1", "R"))!.Value, 9);
        Kirchhoff(c, snap);
    }

    [Fact]
    public void La_estacion_cumple_Kirchhoff_en_transistores_potenciometro_y_en_los_pines_del_LM358()
    {
        var c = EstacionMeteoTests.Estacion();
        var (snap, wires) = Resolver(c);
        double I(string component, string pin) => snap.PinCurrent(new(component, pin))!.Value;
        // BJT: colector + base + emisor = 0, con el colector de Q5 tragando la corriente de RPU, RH1 y el LED.
        Assert.Equal(0, I("Q5", "C") + I("Q5", "B") + I("Q5", "E"), 12);
        Assert.Equal(-(I("RPU", "2") + I("RH1", "1") + I("LED2", "K")), I("Q5", "C"), 9);
        Assert.True(I("Q5", "C") > 1e-3);
        // Potenciómetro: lo que entra por 1 sale por el cursor y por 3.
        Assert.Equal(0, I("RV1", "1") + I("RV1", "2") + I("RV1", "3"), 12);
        // El op-amp: por sus entradas solo sale la polarización (45 nA del par PNP), la salida entrega la de su carga y esa corriente entra por la alimentación.
        Assert.Equal(-4.5e-8, I("U1", "3"), 12);
        Assert.Equal(-4.5e-8, I("U1", "6"), 12);
        Assert.Equal(-(I("RT4", "2") + I("RD1", "1")), I("U1", "1"), 9);
        Assert.Equal(-(I("RD3", "1") + I("U1", "6")), I("U1", "7"), 9);
        Assert.True(Math.Abs(I("U1", "1")) > 1e-6);
        Assert.Equal(-(I("U3", "5V") + I("CD1", "1")), I("U1", "8"), 9);
        // La salida de 5 V del micro entrega lo que consume el LM358 (lo que entra por su pin 8).
        Assert.Equal(-I("U1", "8"), I("U3", "5V"), 9);
        // En el cable de 3V3 al NTC va solo la corriente del NTC, no «la del primer componente de la red».
        var ntc = c.Wires.Single(w => w.A == new PinRef("U3", "3V3") && w.B == new PinRef("NTC1", "1"));
        Assert.Equal(I("NTC1", "1"), wires[ntc.Id], 9);
        Assert.Equal(3.3 / (12540 + 5600), wires[ntc.Id], 5);
    }

    /// <summary>La masa del ESP32 recoge la vuelta de sus fuentes de 5 V y 3V3 y la fuga de sus GPIO (McuInputs), y el LM358 la de su
    /// salida, su consumo y su polarización: cada pieza cumple Kirchhoff en sus pines y la red de masa también.</summary>
    [Fact]
    public void La_masa_del_micro_tiene_corriente_y_cada_pieza_de_la_estacion_cumple_Kirchhoff()
    {
        var c = EstacionMeteoTests.Estacion(comparador: EstacionMeteoTests.Comparador.Lm393);
        var (snap, _) = Resolver(c);
        var catalog = SpiceExportTests.Catalog;
        double gnd = Assert.NotNull(snap.PinCurrent(new("U3", "GND")));
        Assert.True(gnd > 1e-3, $"La masa del micro solo lleva {gnd} A");
        foreach (string reference in new[] { "U1", "U2", "U3" })
        {
            var pins = catalog.Get(c.Component(reference).DefinitionId).Pins.Select(p => snap.PinCurrent(new(reference, p.Name))).ToList();
            Assert.All(pins, p => Assert.NotNull(p));
            Assert.Equal(0, pins.Sum(p => p!.Value), 9);
        }
        var nodes = Sync.CircuitAnalysis.Nodes(c, catalog);
        int ground = nodes.Node(new("U3", "GND"));
        double net = c.Components.SelectMany(x => catalog.Get(x.DefinitionId).Pins.Select(p => new PinRef(x.Reference, p.Name)))
            .Where(p => nodes.Node(p) == ground).Sum(p => snap.PinCurrent(p) ?? double.NaN);
        Assert.Equal(0, net, 9);
    }

    [Fact]
    public void En_el_montaje_3D_el_cable_del_riel_lleva_la_suma_y_cada_rama_la_suya()
    {
        var s = new EditorSession(TestCatalog.Create());
        foreach (int col in new[] { 10, 20 })
        {
            s.BeginPlace("resistencia_330");
            s.MoveCursor(Over(new Hole("c", col)));
            s.Click(Over(new Hole("c", col)));
        }
        var supply = s.Views.AddComponent("fuente_dc");
        string Cable(Terminal a, Terminal b) { s.Views.Connect3D(a, b); return s.Views.Layout.Wires[^1].Id; }
        string rail = Cable(Terminal.Of(new PinRef(supply, "+")), Terminal.Of(new Hole("top+", 5)));
        string back = Cable(Terminal.Of(new Hole("top-", 5)), Terminal.Of(new PinRef(supply, "-")));
        string first = Cable(Terminal.Of(new Hole("top+", 8)), Terminal.Of(new Hole("a", 10)));
        string second = Cable(Terminal.Of(new Hole("top+", 18)), Terminal.Of(new Hole("a", 20)));
        string firstBack = Cable(Terminal.Of(new Hole("e", 14)), Terminal.Of(new Hole("top-", 14)));
        string secondBack = Cable(Terminal.Of(new Hole("top-", 24)), Terminal.Of(new Hole("e", 24)));
        string idle = Cable(Terminal.Of(new Hole("top+", 30)), Terminal.Of(new Hole("a", 40)));
        s.ViewsChanged();
        s.Settle();
        s.Live.Advance(0.05);

        var flows = s.Flows().ToDictionary(f => f.Id, f => (double)f.Amps);
        double branch = 5.0 / 330;
        Assert.Equal(2 * branch, flows[rail], 5);
        Assert.Equal(2 * branch, flows[back], 5);
        Assert.Equal(branch, flows[first], 5);
        Assert.Equal(branch, flows[second], 5);
        Assert.Equal(branch, flows[firstBack], 5);
        // Tendido del riel a la tira: la corriente va al revés, de B a A.
        Assert.Equal(-branch, flows[secondBack], 5);
        Assert.Equal(0, flows[idle], 9);

        // El multímetro en serie con el cable del riel y, entre los dos rieles, en voltios.
        Assert.Equal("30,30 mA", s.ReadWireAmps(rail).Text);
        Assert.Equal(MeterReading.NoReading, s.ReadWireAmps("no-existe").Text);
        Assert.Null(s.Read(MeterFunction.VoltsDc));
        s.BeginMeasure();
        s.Click(Over(new Hole("top+", 10)));
        s.Click(Over(new Hole("top-", 10)));
        Assert.Equal("5,000 V", s.Read(MeterFunction.VoltsDc)!.Text);
    }
}
