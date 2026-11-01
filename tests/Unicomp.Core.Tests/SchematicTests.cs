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
            // El pulsador de 4 patas se dibuja con dos: las otras dos van unidas por dentro (bonds).
            Assert.Equal(def.Symbol.Kind == SymbolKind.Switch ? 2 : def.Pins.Count, shape.Pins.Count);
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
}
