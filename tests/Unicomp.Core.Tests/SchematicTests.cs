using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class SchematicTests
{
    private static PinRef P(string reference, string pin) => new(reference, pin);

    [Fact]
    public void Symbol_pins_match_auto_layout_pin_positions_for_every_kind()
    {
        var views = new CircuitViews(TestCatalog.Create());
        foreach (var def in views.Catalog.Components)
        {
            var reference = views.AddComponent(def.Id, new Point2(3, 5));
            var shape = SymbolShapes.Of(def);
            Assert.NotEmpty(shape.Lines);
            Assert.Equal(def.Pins.Count, shape.Pins.Count);
            foreach (var pin in shape.Pins)
            {
                var expected = AutoLayoutSchematic.PinPosition(P(reference, pin.Name), views.Circuit, views.Schematic, views.Catalog);
                Assert.Equal(expected, new Point2(3 + pin.End.X, 5 + pin.End.Y));
            }
        }
        var module = SymbolShapes.Of(views.Catalog.Get("esp32_devkit_30p"));
        Assert.Equal("G23", module.Pins[15].Label);
        Assert.Equal(15, module.Pins.Count(p => p.End.X < 0));
        var (min, max) = module.Bounds();
        Assert.True(min.Y <= module.Pins.Min(p => p.End.Y) && max.Y >= module.Pins.Max(p => p.End.Y));
    }

    [Fact]
    public void Value_text_uses_si_prefixes_and_units()
    {
        var catalog = TestCatalog.Create();
        Assert.Equal("330 Ω", SymbolShapes.ValueText(catalog.Get("resistencia_330"), null));
        Assert.Equal("4.7 kΩ", SymbolShapes.ValueText(catalog.Get("resistencia_330"), 4700));
        Assert.Equal("5 V", SymbolShapes.ValueText(catalog.Get("fuente_dc"), null));
        Assert.Equal("", SymbolShapes.ValueText(catalog.Get("led_5mm_rojo"), null));
    }

    [Fact]
    public void Auto_layout_orders_a_level_by_barycenter_to_avoid_crossings()
    {
        // Un montaje sin esquema (p. ej. hecho en 3D y cargado): se colocan todos de golpe.
        var catalog = TestCatalog.Create();
        var circuit = new Circuit.Circuit();
        foreach (var (reference, id) in new[] { ("V1", "fuente_dc"), ("R1", "resistencia_330"), ("R2", "resistencia_330"), ("LED1", "led_5mm_rojo"), ("LED2", "led_5mm_rojo") })
            circuit.Components.Add(new ComponentInstance(reference, id));
        circuit.Connect(P("V1", "+"), P("R1", "1"));
        circuit.Connect(P("V1", "+"), P("R2", "1"));
        // LED1 cuelga de R2 (fila de abajo) y LED2 de R1 (fila de arriba): sin ordenar se cruzarían.
        circuit.Connect(P("R2", "2"), P("LED1", "A"));
        circuit.Connect(P("R1", "2"), P("LED2", "A"));
        var schematic = new Schematic.Schematic();
        AutoLayoutSchematic.Fill(circuit, schematic, catalog);
        Assert.True(schematic.SymbolOf("R1")!.Position.Y < schematic.SymbolOf("R2")!.Position.Y);
        var y1 = schematic.SymbolOf("LED1")!.Position.Y;
        var y2 = schematic.SymbolOf("LED2")!.Position.Y;
        Assert.True(y2 < y1, $"LED2 ({y2}) debería ir encima de LED1 ({y1}).");
        Assert.Equal(schematic.SymbolOf("R1")!.Position.X + AutoLayoutSchematic.ColumnSpacing, schematic.SymbolOf("LED1")!.Position.X);
        Assert.Equal(4, schematic.Wires.Count);
    }

    [Fact]
    public void Svg_has_symbols_wires_references_and_values()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var v = views.AddComponent("fuente_dc");
        var r = views.AddComponent("resistencia_330");
        views.Connect(P(v, "+"), P(r, "1"), "rojo");
        var svg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog);
        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\"", svg, StringComparison.Ordinal);
        Assert.EndsWith("</svg>\n", svg, StringComparison.Ordinal);
        Assert.Contains($">{v}</text>", svg, StringComparison.Ordinal);
        Assert.Contains($">{r}</text>", svg, StringComparison.Ordinal);
        Assert.Contains(">330 Ω</text>", svg, StringComparison.Ordinal);
        Assert.Contains("stroke=\"#c00\"", svg, StringComparison.Ordinal);
        Assert.DoesNotContain(",", svg.Split("viewBox")[1].Split('"')[1], StringComparison.Ordinal);
        Assert.Empty(SvgWriter.Write(new Circuit.Circuit(), new Schematic.Schematic(), views.Catalog).Split("<line")[1..]);
    }

    [Fact]
    public void Library_catalog_bridges_to_component_catalog_with_inferred_symbols()
    {
        LibraryPin Pin(string name, string type = "pata") => new(name, type, [0, 0, 0], [0, -1, 0]);
        var lib = new LibraryCatalog(
        [
            new("Resistencia_4k7", "Resistencia 4k7", "basicos", "basicos/Resistencia_4k7.glb", 1, [Pin("1"), Pin("2")]),
            new("Electrolitico_470uF", "Electrolítico 470uF", "basicos", "x.glb", 1, [Pin("+"), Pin("-")]),
            new("LED_5mm_Rojo", "LED 5mm Rojo", "basicos", "x.glb", 1, [Pin("A"), Pin("K")]),
            new("CI_DIP8", "CI DIP8", "basicos", "x.glb", 1, Enumerable.Range(1, 8).Select(i => Pin(i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToList()),
            new("FC-51", "FC-51", "sensores", "x.glb", 1, [Pin("GND", "macho"), Pin("OUT", "macho"), Pin("VCC", "macho"), new("X", "macho", null, null, null, true)]),
            new("Fuente_12V_5A", "Fuente 12V 5A", "alimentacion", "x.glb", 1, [Pin("+V1", "borne"), Pin("-V1", "borne")]),
            new("Protoboard_830", "Protoboard 830", "basicos", "x.glb", 1),
        ]);
        var catalog = lib.ToComponentCatalog();
        Assert.Equal((SymbolKind.Resistor, "R", 4700.0), Triple(catalog.Get("Resistencia_4k7")));
        Assert.Equal((SymbolKind.Capacitor, "C", 470e-6), Triple(catalog.Get("Electrolitico_470uF")));
        Assert.Equal((SymbolKind.Led, "LED", 0.0), Triple(catalog.Get("LED_5mm_Rojo")));
        Assert.Equal((SymbolKind.Ic, "U", 0.0), Triple(catalog.Get("CI_DIP8")));
        Assert.Equal((SymbolKind.Module, "M", 0.0), Triple(catalog.Get("FC-51")));
        Assert.Equal((SymbolKind.Source, "V", 12.0), Triple(catalog.Get("Fuente_12V_5A")));
        Assert.Equal(3, catalog.Get("FC-51").Pins.Count);
        Assert.Equal(PinKind.Male, catalog.Get("FC-51").Pin("OUT").Kind);
        Assert.Empty(catalog.Get("Protoboard_830").Pins);
        Assert.Equal(1e6, LibraryComponent.ValueOf("Resistencia_1M", SymbolKind.Resistor));
        Assert.Equal(0, LibraryComponent.ValueOf("Condensador_ceramico_104", SymbolKind.Capacitor));

        // El puente sirve para editar un esquema: la fuente y el módulo se conectan y el 3D los coloca fuera de la protoboard.
        var views = new CircuitViews(catalog);
        var v = views.AddComponent("Fuente_12V_5A");
        var m = views.AddComponent("FC-51");
        views.Connect(P(v, "+V1"), P(m, "VCC"));
        Assert.Single(views.Schematic.Wires);
        Assert.Equal(2, views.Layout.Placements.Count);
    }

    private static (SymbolKind, string, double) Triple(ComponentDefinition d) => (d.Symbol.Kind, d.ReferencePrefix, Math.Round(d.Electrical.Value, 9));
}
