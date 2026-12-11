// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Contra un extracto real del catalogo.json que emite build/exportar-biblioteca.py (Datos/catalogo.json).</summary>
public class CatalogJsonTests
{
    [Fact]
    public void Cada_puerto_usb_del_catalogo_exportado_coincide_con_su_pin_Usb()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Unicomp.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var catalog = CatalogJson.ReadFile(Path.Combine(root.FullName, "dist", "biblioteca", "catalogo.json"));
        int ports = 0;
        foreach (var component in catalog.Components)
        {
            foreach (var port in component.Ports ?? [])
            {
                if (!port.Kind.StartsWith("usb-", StringComparison.Ordinal)) continue;
                ports++;
                Assert.Contains(component.Pins, p => p.Kind == PinKind.Usb && p.Position == port.Position && p.Direction == port.Direction);
            }
        }
        Assert.True(ports >= 10, "La prueba debe cubrir puertos reales de varias piezas.");
    }
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    [Fact]
    public void Exporter_catalog_reads_geometry_and_electrical_model()
    {
        var led = Catalog.Get("LED_5mm_Rojo");
        Assert.Equal(("basicos/LED_5mm_Rojo.glb", "D", ElectricalModel.Led, 1.8, 0.02), (led.File, led.ReferencePrefix, led.Electrical.Model, led.Electrical.Value, led.Electrical.MaxCurrent));
        Assert.Equal((PinKind.Leg, PinRole.Anode), (led.Pin("A").Kind, led.Pin("A").Role));
        Assert.Equal([new("A", 0, 0), new("K", 1, 0)], led.Footprint!.Pins);
        Assert.Equal(330, Catalog.Get("Resistencia_330").Electrical.Value);
        Assert.Equal([["1", "3"], ["2", "4"]], Catalog.Get("Pulsador_6x6").Bonds);
        var esp = Catalog.Get("ESP32_DevKit_30P");
        Assert.Equal((PinRole.Bidirectional, 3.3), (esp.Pin("G2").Role, esp.Pin("G2").MaxVoltage));
        Assert.Equal((PinRole.PowerOut, 3.3), (esp.Pin("3V3").Role, esp.Pin("3V3").NominalVoltage));
        Assert.Equal(PinRole.Ground, esp.Pin("GND_14").Role);
        // El límite por pin es el recomendado (20 mA), no el máximo absoluto (40 mA), y la descripción lo dice.
        Assert.Equal(0.02, esp.Electrical.MaxCurrent);
        Assert.Contains("20 mA recomendados", esp.Description, StringComparison.Ordinal);
        var board = Catalog.Get("Protoboard_830");
        Assert.Equal(ElectricalModel.None, board.Electrical.Model);
        Assert.True(board.Properties!.Value.TryGetProperty("paso_mm", out _));
        Assert.True(board.Bytes > 0 && board.SizeMm!.Count == 3);
    }

    /// <summary>Cada pin de cada huella exportada cae en el hueco que declara: los machos a menos de 0,5 mm; las patas, que se doblan (pulsador 6x6, TO-92), a menos de un paso.</summary>
    [Fact]
    public void Exporter_footprints_put_every_pin_in_its_declared_hole()
    {
        var board = new Breadboard(BreadboardKind.Points830);
        static int Row(Hole h) => Array.IndexOf(Breadboard.TerminalRows, h.Row);
        static Hole Declared(Hole anchor, FootprintPin p)
        {
            int r = Row(anchor) + p.RowOffset;
            return new(r >= 0 && r < 10 ? Breadboard.TerminalRows[r] : "?", anchor.Column + p.ColumnOffset);
        }
        var withFootprint = Catalog.Components.Where(c => c.Footprint is not null).ToList();
        Assert.Contains(withFootprint, c => c.Id == "ESP32_DevKit_30P");
        foreach (var def in withFootprint)
        {
            float MaxOff(Hole a)
            {
                var pl = AutoPlace3D.PlacementAt(board, def, "X", a, 0);
                return def.Footprint!.Pins.Max(p =>
                {
                    var expected = board.Position(Declared(a, p));
                    var actual = AutoPlace3D.PinPosition(pl, def.Pin(p.Pin)).Position;
                    return MathF.Max(MathF.Abs(actual.X - expected.X), MathF.Abs(actual.Z - expected.Z));
                });
            }
            // Varios anclajes pueden dejar todos los huecos "validos": el bueno es el que mejor cuadra las patas
            // (el Reparto_I2C monta a horcajadas del canal: la tira principal en b, A en e y B en f).
            var anchor = Breadboard.TerminalRows.SelectMany(r => Enumerable.Range(1, board.Columns).Select(c => new Hole(r, c)))
                .Where(a => def.Footprint!.Pins.All(p => board.IsValid(Declared(a, p))))
                .OrderBy(MaxOff)
                .First();
            var placement = AutoPlace3D.PlacementAt(board, def, "X", anchor, 0);
            var holes = AutoPlace3D.PinHoles(board, placement, def).ToDictionary(x => x.Pin, x => x.Hole);
            foreach (var p in def.Footprint!.Pins)
            {
                var pin = def.Pin(p.Pin);
                var expected = board.Position(Declared(anchor, p));
                var actual = AutoPlace3D.PinPosition(placement, pin).Position;
                float tolerance = pin.Kind == PinKind.Male ? 0.0005f : Breadboard.Pitch;
                float off = MathF.Max(MathF.Abs(actual.X - expected.X), MathF.Abs(actual.Z - expected.Z));
                Assert.True(off < tolerance, $"{def.Id}.{p.Pin} queda a {off * 1000:0.00} mm de {Declared(anchor, p)}");
                Assert.Equal(Declared(anchor, p), holes[p.Pin]);
            }
        }
        // El ESP32 de 30 pines ocupa 10 pasos entre filas (25,4 mm): de j a b, no de j a e.
        Assert.Equal(-8, Catalog.Get("ESP32_DevKit_30P").Footprint!.Pins.Single(p => p.Pin == "EN").RowOffset);
    }

    // Fallos 1 y 2 del repaso con ratón (docs/revision-raton-1-nov.md), regla provisional de diseno.md §6, pregunta 4.
    [Fact]
    public void Led_legs_sink_until_the_body_is_2_mm_over_the_surface()
    {
        var board = new Breadboard(BreadboardKind.Points830);
        var led = Catalog.Get("LED_5mm_Rojo");  // sin asiento_mm: el asiento es el origen (base del aro), 27 mm sobre la punta del ánodo
        var placed = AutoPlace3D.PlacementAt(board, led, "LED1", new Hole("c", 10), 0);
        Assert.Equal(AutoPlace3D.BodyClearance, placed.Position.Y, 1e-6f);
        Assert.Equal(-0.025f, AutoPlace3D.PinPosition(placed, led.Pin("A")).Position.Y, 1e-6f);
        // Los rótulos de los pines no bajan con la pata: quedan en la superficie.
        var session = new EditorSession(Catalog);
        session.Views.Place3D(session.Views.AddComponent("LED_5mm_Rojo"), new Hole("c", 10));
        Assert.All(session.PinLabels(), l => Assert.Equal(0, l.Position.Y, 1e-6f));
    }

    [Fact]
    public void Resistor_seat_from_asiento_mm_is_2_mm_over_the_surface()
    {
        var board = new Breadboard(BreadboardKind.Points830);
        var r = Catalog.Get("Resistencia_330");  // asiento_mm = 8: las puntas a 8 mm bajo el asiento
        var placed = AutoPlace3D.PlacementAt(board, r, "R1", new Hole("c", 10), 0);
        Assert.Equal(AutoPlace3D.BodyClearance, placed.Position.Y, 1e-6f);
        Assert.Equal(-0.006f, AutoPlace3D.PinPosition(placed, r.Pin("1")).Position.Y, 1e-6f);
    }

    [Fact]
    public void Module_with_side_header_rests_on_its_box()
    {
        var board = new Breadboard(BreadboardKind.Points830);
        var fc = Catalog.Get("FC-51");  // pines hacia +x: no se clava
        var placed = AutoPlace3D.PlacementAt(board, fc, "U1", new Hole("c", 10), 0);
        Assert.Equal(0, placed.Position.Y + fc.Bounds!.Value.Min.Y, 1e-6f);
        var gnd = AutoPlace3D.PinPosition(placed, fc.Pin("GND")).Position;
        var hole = board.Position(new Hole("c", 10));
        Assert.Equal(hole.X, gnd.X, 1e-6f);
        Assert.Equal(hole.Z, gnd.Z, 1e-6f);
        Assert.Equal(new Hole("c", 10), AutoPlace3D.PinHoles(board, placed, fc).Single(x => x.Pin == "GND").Hole);
    }

    /// <summary>Las 15 piezas del reparto de los behaviors exportan su etiqueta y, con los nombres de pin reales del
    /// catálogo, la fábrica de Simulation/Behaviors.cs crea su elemento (si un pin faltara, Create devuelve null).</summary>
    [Theory]
    [InlineData("LED_RGB_5mm", "rgb-led")]
    [InlineData("Display_7seg_5611", "seven-segment")]
    [InlineData("Regulador_7805", "ldo")]
    [InlineData("Buck_LM2596", "buck")]
    [InlineData("Buck_XL4015", "buck")]
    [InlineData("Buck_XL4016", "buck")]
    [InlineData("74HC14", "schmitt-inverter")]
    [InlineData("74HC86", "xor-gate")]
    [InlineData("PC817_x2", "optocoupler")]
    [InlineData("L298N", "hbridge")]
    [InlineData("L293D", "hbridge")]
    [InlineData("TB6612FNG", "hbridge")]
    [InlineData("NE555", "timer555")]
    [InlineData("LM358", "opamp")]
    [InlineData("MCP6002", "opamp")]
    public void Catalogo_exportado_lleva_los_behaviors_y_la_fabrica_los_despacha(string id, string behavior)
    {
        var def = Catalog.Get(id);
        Assert.Equal((ElectricalModel.Module, behavior), (def.Electrical.Model, def.Electrical.Behavior));
        Assert.NotNull(ModuleBehaviors.Create(def, name => { def.Pin(name); return 1; }, def.Electrical.Value));
    }

    [Fact]
    public void Exporter_catalog_feeds_the_simulator()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("U1", "ESP32_DevKit_30P"));
        c.Components.Add(new("R1", "Resistencia_330"));
        c.Components.Add(new("D1", "LED_5mm_Rojo"));
        c.Components.Add(new("V1", "Fuente_12V_5A"));
        // D-003: el ESP32 solo da 3V3 con VIN alimentado.
        c.Connect(new("V1", "+V1"), new("U1", "VIN"));
        c.Connect(new("V1", "-V1"), new("U1", "GND"));
        c.Connect(new("U1", "3V3"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("D1", "A"));
        c.Connect(new("D1", "K"), new("U1", "GND"));
        var s = CircuitAnalysis.Simulation(c, Catalog);
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        Assert.InRange(s.Elements["D1"].Current, 4e-3, 5e-3);
        Assert.Empty(CircuitAnalysis.Warnings(c, Catalog));
    }

    // ---------- Estación meteorológica: piezas nuevas y masas unidas (contrato de pines con las guías y el ensayo) ----------

    /// <summary>Los GND repetidos de un ESP32 son el mismo conductor (bonds): cablear cualquiera vale de masa.</summary>
    [Theory]
    [InlineData("ESP32_DevKit_38P", "GND,GND_2,GND_3")]
    [InlineData("NodeMCU_32S", "GND,GND_2,GND_3")]
    [InlineData("ESP32_DevKit_30P", "GND,GND_2")]
    [InlineData("DS3231", "GND,GND_2")]
    [InlineData("Fuente_12V_5A", "-V1,-V2")]
    public void Las_masas_repetidas_comparten_nodo(string id, string grounds)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("M1", id));
        var nodes = CircuitAnalysis.Nodes(c, Catalog);
        Assert.Single(grounds.Split(',').Select(g => nodes.Node(new("M1", g))).Distinct());
    }

    /// <summary>Cada pieza nueva trae exactamente los pines del contrato (los alias no cuentan como pines) y cada alias resuelve a su pin y a su nodo eléctrico. Tender un cable con el alias es de estacion/montaje.</summary>
    [Theory]
    [InlineData("KY-024", "AO,G,+,DO,CURSOR", "GND=G,VCC=+,WIP=CURSOR")]
    [InlineData("AHT20_BMP280", "VDD,GND,SDA,SCL", "VIN=VDD,VCC=VDD")]
    [InlineData("E01-ML01DP5", "GND,VCC,CE,CSN,SCK,MOSI,MISO,IRQ", "")]
    [InlineData("Sonda_NTC_10k_B3950", "1,2", "")]
    [InlineData("LDR_GL5528", "1,2", "")]
    [InlineData("Header_macho_1x2", "1,2", "")]
    [InlineData("Header_macho_1x4", "1,2,3,4", "")]
    [InlineData("LM393", "1,2,3,4,5,6,7,8", "")]
    [InlineData("Motor_DC_130_helice", "M+,M-", "")]
    [InlineData("Iman_N50_5x3", "", "")]
    [InlineData("Rotor_anemometro", "", "")]
    [InlineData("Mastil_estacion", "", "")]
    [InlineData("NodeMCU_32S", "3V3,EN,G36,G39,G34,G35,G32,G33,G25,G26,G27,G14,G12,GND,G13,SD2,SD3,CMD,5V,GND_2,G23,G22,TX,RX,G21,GND_3,G19,G18,G5,G17,G16,G4,G0,G2,G15,SD1,SD0,CLK",
        "GPIO32=G32,32=G32,GPIO27=G27,SVP=G36,SVN=G39")]
    [InlineData("ESP32_DevKit_38P", "3V3,EN,G36,G39,G34,G35,G32,G33,G25,G26,G27,G14,G12,GND,G13,SD2,SD3,CMD,5V,GND_2,G23,G22,TX,RX,G21,GND_3,G19,G18,G5,G17,G16,G4,G0,G2,G15,SD1,SD0,CLK",
        "GPIO32=G32,32=G32,GND_14=GND")]
    public void Las_piezas_de_la_estacion_traen_los_pines_del_contrato(string id, string pins, string aliases)
    {
        var def = Catalog.Get(id);
        Assert.Equal(pins.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal), def.Pins.Select(p => p.Name).Order(StringComparer.Ordinal));
        var c = new Circuit.Circuit();
        c.Components.Add(new("M1", id));
        var nodes = CircuitAnalysis.Nodes(c, Catalog);
        foreach (var pair in aliases.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.Equal(pair.Split('=')[1], def.Pin(pair.Split('=')[0]).Name);
            Assert.Equal(nodes.Node(new("M1", pair.Split('=')[1])), nodes.Node(new("M1", pair.Split('=')[0])));
        }
    }

    /// <summary>La envolvente del KY-024 es la de la ficha de Joy-it (45 x 15 x 14 mm): el 49E asoma 3 mm de la placa, no 11.</summary>
    [Fact]
    public void El_KY024_mide_lo_que_dice_su_ficha()
        => Assert.Equal([45f, 15f, 14f], Catalog.Get("KY-024").SizeMm!.Select(v => MathF.Round(v, 1)));

    /// <summary>La muesca de un DIP va en el extremo corto, entre los pines 1 y 8, y es un rebaje: no agranda la caja más allá de las patas (±4,06 mm).</summary>
    [Theory]
    [InlineData("LM393")]
    [InlineData("LM358")]
    [InlineData("NE555")]
    public void Los_DIP8_llevan_la_muesca_en_el_extremo_del_pin_1(string id)
    {
        var def = Catalog.Get(id);
        Assert.Contains("muesca en el extremo -x", def.Description);
        Assert.InRange(def.MinMm![1], -4.15f, -4.0f);
        Assert.InRange(def.SizeMm![1], 8.0f, 8.3f);
    }

    [Fact]
    public void Las_piezas_de_la_estacion_traen_limites_huella_anclas_y_pivotes()
    {
        Assert.Equal((PinRole.PowerIn, 3.6), (Catalog.Get("AHT20_BMP280").Pin("VDD").Role, Catalog.Get("AHT20_BMP280").Pin("VDD").MaxVoltage));
        Assert.Equal((PinRole.PowerIn, 3.6), (Catalog.Get("E01-ML01DP5").Pin("VCC").Role, Catalog.Get("E01-ML01DP5").Pin("VCC").MaxVoltage));
        Assert.Equal((PinRole.PowerIn, 5.5), (Catalog.Get("KY-024").Pin("+").Role, Catalog.Get("KY-024").Pin("+").MaxVoltage));
        Assert.Equal((PinRole.Ground, PinKind.Pad), (Catalog.Get("KY-024").Pin("G").Role, Catalog.Get("KY-024").Pin("CURSOR").Kind));
        Assert.Equal((ElectricalModel.Resistor, 10000), (Catalog.Get("Sonda_NTC_10k_B3950").Electrical.Model, Catalog.Get("Sonda_NTC_10k_B3950").Electrical.Value));
        Assert.Equal((ElectricalModel.Resistor, 15000), (Catalog.Get("LDR_GL5528").Electrical.Model, Catalog.Get("LDR_GL5528").Electrical.Value));
        var lm393 = Catalog.Get("LM393");
        Assert.Equal((ElectricalModel.Module, Package.Dip, PinRole.PowerIn, 36.0, PinRole.Ground), (lm393.Electrical.Model, lm393.Package, lm393.Pin("8").Role, lm393.Pin("8").MaxVoltage, lm393.Pin("4").Role));
        Assert.Equal("comparator", lm393.Electrical.Behavior);
        // El header 2x4 del E01 pondría en corto sus dos filas en la protoboard: no lleva huella. Los demás machos hacia abajo, sí.
        Assert.Null(Catalog.Get("E01-ML01DP5").Footprint);
        // El KY-024 va cableado en el mástil y su pad CURSOR no entra en ningún hueco: sin huella a propósito (electrico.json), no por la mezcla de macho y pad.
        Assert.Null(Catalog.Get("KY-024").Footprint);
        Assert.All(new[] { "AHT20_BMP280", "NodeMCU_32S", "Header_macho_1x2", "Header_macho_1x4", "LDR_GL5528", "LM393" }, id => Assert.NotNull(Catalog.Get(id).Footprint));
        // El NodeMCU-32S es más estrecho que el DevKit de 38: hileras a 22,86 mm (7 filas con el canal) en vez de 25,4 (8).
        Assert.Equal(7, Catalog.Get("NodeMCU_32S").Footprint!.Pins.Single(p => p.Pin == "CLK").RowOffset);
        Assert.Equal(8, Catalog.Get("ESP32_DevKit_38P").Footprint!.Pins.Single(p => p.Pin == "CLK").RowOffset);
        Assert.Equal(["abrigo", "ky024", "ldr", "rotor"], Catalog.Get("Mastil_estacion").Anchors!.Select(a => a.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["eje"], Catalog.Get("Rotor_anemometro").Anchors!.Select(a => a.Name));
        Assert.Equal(["rotor"], Catalog.Get("Rotor_anemometro").Pivots!.Select(a => a.Name));
        Assert.Equal(["aspas"], Catalog.Get("Motor_DC_130_helice").Pivots!.Select(a => a.Name));
        // El rotor se apoya en el ancla del mástil 431 mm sobre la mesa, con los imanes a 25 mm del eje sobre el 49E (ancla ky024).
        var mast = Catalog.Get("Mastil_estacion");
        Assert.Equal(0.4311f, mast.Anchors!.Single(a => a.Name == "rotor").Position.Y, 4);
        Assert.Equal(0.025f, mast.Anchors!.Single(a => a.Name == "ky024").Position.X, 4);
        // La pila de 9 V es una salida: no hereda el límite de 5,5 V que la regla "*" pone a todo VCC.
        Assert.Equal((PinRole.PowerOut, null, 9.0), (Catalog.Get("Bateria_9V_clip").Pin("VCC").Role, Catalog.Get("Bateria_9V_clip").Pin("VCC").MaxVoltage, Catalog.Get("Bateria_9V_clip").Pin("VCC").NominalVoltage));
    }

    /// <summary>
    /// F2.9: las tres placas ESP32 traen su tarjeta (§2.7) del exportador, cada una con su FQBN, solo con pines que la placa saca
    /// y con los nombres de su variante de Arduino; G34 es solo de entrada, ADC2 choca con el Wi-Fi y G12 es de arranque.
    /// </summary>
    [Theory]
    [InlineData("ESP32_DevKit_30P", "esp32:esp32:esp32doit-devkit-v1", 25, "G2")]
    [InlineData("ESP32_DevKit_38P", "esp32:esp32:esp32", 32, null)]
    [InlineData("NodeMCU_32S", "esp32:esp32:nodemcu-32s", 32, "G2")]
    public void Las_tres_placas_traen_su_tarjeta(string id, string fqbn, int pins, string? led)
    {
        var board = Catalog.Get(id);
        var card = board.Electrical.Mcu;
        Assert.NotNull(card);
        Assert.Equal((fqbn, "qemu-esp32", 2, 240.0, 4.0, 520.0), (card.Engine!.Fqbn, card.Engine.Kind, card.Cores, card.ClockMHz, card.FlashMB, card.SramKB));
        Assert.Equal(pins, card.Pins.Count);
        Assert.Equal(led, card.BuiltinLed);
        // Ni un pin de la tarjeta que la placa no tenga.
        Assert.All(card.Pins.Keys, p => Assert.Contains(board.Pins, bp => bp.Name == p));
        Assert.All(card.Adc!.Units.SelectMany(u => u.Pins), p => Assert.Contains(board.Pins, bp => bp.Name == p));
        Assert.True(card.Pins["G34"].InputOnly);
        Assert.Equal("ADC1", card.AdcUnit(34)!.Id);
        Assert.Equal(("ADC2", "wifi"), (card.AdcUnit(4)!.Id, card.AdcUnit(4)!.Conflict));
        Assert.Equal("flash-voltage", card.Pins["G12"].Strap);
        Assert.Equal("G32–G39", card.FreeAdcPins());
        Assert.Equal((16, 20, 80e6), (card.Pwm!.Channels, card.Pwm.MaxBits, card.Pwm.ClockHz));
        Assert.Equal([0.95, 1.25, 1.75, 2.45], card.Adc.Atten.Select(a => a.Max));
        var names = card.ArduinoNames();
        Assert.Equal((34, 36, 21, 22), (names["A6"], names["A0"], names["SDA"], names["SCL"]));
        Assert.Contains("dac", card.NotEmulated);
    }

    /// <summary>Los dos bornes −V de la fuente son el mismo conductor: una carga entre +V2 y −V1 ve los 12 V.</summary>
    [Fact]
    public void La_fuente_de_12_V_alimenta_entre_bornes_distintos()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("V1", "Fuente_12V_5A"));
        c.Components.Add(new("R1", "Resistencia_1k"));
        c.Connect(new("V1", "+V2"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("V1", "-V1"));
        var s = CircuitAnalysis.Simulation(c, Catalog);
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        Assert.Equal(0.012, Math.Abs(s.Elements["R1"].Current), 4);
    }
}
