// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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
            // Todas las patas tienen su extremo, también las cuatro del pulsador 6x6 (antes se dibujaban dos y un cable a la 3 o la 4 acababa en el aire).
            Assert.Equal(def.Pins.Count, shape.Pins.Count);
            Assert.Equal(def.Pins.Count, shape.Pins.Select(p => p.End).Distinct().Count());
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
    public void The_seven_pin_supply_puts_plus_V1_on_top_minus_V1_below_hides_mains_and_labels_the_rest()
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var shape = SymbolShapes.Of(catalog.Get("Fuente_12V_5A"));
        // Provisional (pendientes.md): L, N y PE no se dibujan; +V2 y −V2 van rotulados por fuera, a la izquierda y a paso entero.
        Assert.Equal(["+V1", "-V1", "+V2", "-V2"], shape.Pins.Select(p => p.Name));
        Assert.Equal(4, shape.Pins.Select(p => p.End).Distinct().Count());
        Assert.Equal(new Point2(-1, -0.5f), shape.Pins[2].End);
        Assert.Equal(new Point2(-1, 0.5f), shape.Pins[3].End);
        Assert.All(shape.Pins.Skip(2), p => Assert.True(p.Label == p.Name && p.LabelOutside));
        Assert.All(shape.Pins.Take(2), p => Assert.Null(p.Label));

        var views = new CircuitViews(catalog);
        var v = views.AddComponent("Fuente_12V_5A", new Point2(0, 0));
        var led = views.AddComponent("LED_5mm_Rojo", new Point2(5, 0));
        var wire = views.Connect(P(led, "K"), P(v, "-V1"));
        var plus = AutoLayoutSchematic.PinPosition(P(v, "+V1"), views.Circuit, views.Schematic, views.Catalog);
        var minus = AutoLayoutSchematic.PinPosition(P(v, "-V1"), views.Circuit, views.Schematic, views.Catalog);
        Assert.Equal(new Point2(plus.X, plus.Y + 2), minus);
        var points = views.Schematic.Wires.Single(w => w.WireId == wire.Id).Points;
        Assert.Contains(minus, new[] { points[0], points[^1] });
    }

    [Fact]
    public void Wires_from_the_half_step_supply_pins_leave_each_from_its_own_row_without_diagonals()
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var views = new CircuitViews(catalog);
        var v = views.AddComponent("Fuente_12V_5A", new Point2(0, 0));
        // +V2 y -V2 caen a -0,5 y +0,5 del centro: en una rejilla entera compartían celda y el primer tramo salía en diagonal.
        var ends = new Dictionary<string, Point2>();
        foreach (var (pin, y) in new[] { ("+V2", -6f), ("-V2", 6f) })
        {
            var r = views.AddComponent("Resistencia_330", new Point2(-8, y));
            var wire = views.Connect(P(v, pin), P(r, "2"));
            ends[wire.Id] = AutoLayoutSchematic.PinPosition(P(v, pin), views.Circuit, views.Schematic, views.Catalog);
        }
        Assert.Equal(2, views.Schematic.Wires.Count);
        foreach (var w in views.Schematic.Wires)
        {
            var pts = w.Points;
            var (pinEnd, next) = pts[0] == ends[w.WireId] ? (pts[0], pts[1]) : (pts[^1], pts[^2]);
            Assert.Equal(ends[w.WireId], pinEnd);
            Assert.Equal(pinEnd.Y, next.Y);
            for (var i = 1; i < pts.Count; i++)
                Assert.True(pts[i - 1].X == pts[i].X || pts[i - 1].Y == pts[i].Y, $"{w.WireId}: tramo {pts[i - 1]}-{pts[i]} en diagonal");
        }
    }

    [Fact]
    public void Value_text_uses_si_prefixes_and_units()
    {
        var catalog = TestCatalog.Create();
        Assert.Equal("330 Ω", SymbolShapes.ValueText(catalog.Get("resistencia_330"), null));
        Assert.Equal("4,7 kΩ", SymbolShapes.ValueText(catalog.Get("resistencia_330"), 4700));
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
        // La red de la fuente (tres pines) no lleva cable: cada pin enseña su flecha de alimentación.
        Assert.Equal(2, schematic.Wires.Count);
        var nets = new SchematicNets(circuit, catalog);
        Assert.Equal(3, schematic.Symbols.SelectMany(nets.Ports).Count(p => p.Kind == PortKind.Power));
    }

    [Fact]
    public void Auto_layout_of_ten_random_parts_has_no_symbol_or_wire_overlaps()
    {
        // B11: semilla fija; 10 piezas (módulos de 30 pines incluidos) y 15 cables entre pines al azar, colocados de golpe.
        var catalog = TestCatalog.Create();
        var random = new Random(11);
        var circuit = new Circuit.Circuit();
        for (var i = 0; i < 10; i++)
        {
            var def = catalog.Components[random.Next(catalog.Components.Count)];
            circuit.Components.Add(new ComponentInstance(circuit.NewReference(def.ReferencePrefix), def.Id));
        }
        PinRef RandomPin(ComponentInstance c) => P(c.Reference, catalog.Get(c.DefinitionId).Pins[random.Next(catalog.Get(c.DefinitionId).Pins.Count)].Name);
        while (circuit.Wires.Count < 15)
        {
            var (a, b) = (circuit.Components[random.Next(10)], circuit.Components[random.Next(10)]);
            if (a != b) circuit.Connect(RandomPin(a), RandomPin(b));
        }
        var schematic = new Schematic.Schematic();
        AutoLayoutSchematic.Fill(circuit, schematic, catalog);
        Assert.Equal(10, schematic.Symbols.Count);
        var nets = new SchematicNets(circuit, catalog);
        // Todo cable está trazado, salvo los de masa o alimentación que van como símbolo en cada pin.
        Assert.Equal(15, schematic.Wires.Count + circuit.Wires.Count(nets.IsPort));
        var (symbols, wires) = AutoLayoutSchematic.Overlaps(circuit, schematic, catalog);
        Assert.Empty(symbols);
        Assert.Empty(wires);
        // Comprobación independiente: cuerpos (con sus masas y alimentaciones) y etiquetas disjuntos, y tramos ortogonales que no entran en ninguna caja.
        var boxes = schematic.Symbols.Select(nets.Boxes).ToList();
        static bool Overlap((Point2 Min, Point2 Max) a, (Point2 Min, Point2 Max) b) => a.Min.X < b.Max.X && a.Max.X > b.Min.X && a.Min.Y < b.Max.Y && a.Max.Y > b.Min.Y;
        for (var i = 0; i < boxes.Count; i++)
            for (var j = i + 1; j < boxes.Count; j++)
                Assert.False(Overlap(boxes[i].Body, boxes[j].Body) || Overlap(boxes[i].Label, boxes[j].Body) || Overlap(boxes[i].Body, boxes[j].Label) || Overlap(boxes[i].Label, boxes[j].Label), $"{schematic.Symbols[i].Reference} pisa a {schematic.Symbols[j].Reference}");
        var bodies = schematic.Symbols.Select(s => nets.Shape(s).Bounds(s)).ToList();
        foreach (var w in schematic.Wires)
            foreach (var (a, b) in w.Drawn())
            {
                Assert.True(a.X == b.X || a.Y == b.Y, $"{w.WireId}: tramo {a}-{b} no es ortogonal");
                var (lo, hi) = (new Point2(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y)), new Point2(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y)));
                foreach (var (min, max) in bodies)
                    Assert.False(lo.X < max.X - 0.01f && hi.X > min.X + 0.01f && lo.Y < max.Y - 0.01f && hi.Y > min.Y + 0.01f, $"{w.WireId}: tramo {a}-{b} atraviesa un símbolo");
            }
    }

    [Fact]
    public void Moving_a_symbol_and_arranging_keep_the_vertices_of_other_wires()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r1 = views.AddComponent("resistencia_330", new Point2(10, 10));
        var led1 = views.AddComponent("led_5mm_rojo", new Point2(20, 12));
        var r2 = views.AddComponent("resistencia_330", new Point2(10, 20));
        var led2 = views.AddComponent("led_5mm_rojo", new Point2(20, 24));
        var w1 = views.Connect(P(r1, "2"), P(led1, "A"));
        var w2 = views.Connect(P(r2, "2"), P(led2, "A"));
        views.MoveWireVertex(w2.Id, 1, new Point2(15, 23));
        IReadOnlyList<Point2> Points(string id) => views.Schematic.Wires.First(w => w.WireId == id).Points;
        var kept = Points(w2.Id);
        views.MoveSymbol(r1, new Point2(10, 12));
        Assert.Equal(kept, Points(w2.Id));
        Assert.Equal([new Point2(11, 12), new Point2(19, 12)], Points(w1.Id));
        // Nada se pisa: Ordenar no cambia nada ni añade paso de deshacer.
        Assert.Equal(0, views.ArrangeSchematic());
        Assert.Equal($"mover {r1}", views.History.UndoLabel);
        // R2 encima de R1: Ordenar mueve solo R2 (al hueco libre más cercano) y vuelve a trazar sus cables; w1 queda igual.
        views.MoveSymbol(r2, new Point2(10, 12));
        var w1Before = Points(w1.Id);
        Assert.Single(AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog).Symbols, r2);
        Assert.True(views.ArrangeSchematic() > 0);
        Assert.Equal("ordenar el esquema", views.History.UndoLabel);
        Assert.Equal(new Point2(10, 12), views.Schematic.SymbolOf(r1)!.Position);
        Assert.NotEqual(new Point2(10, 12), views.Schematic.SymbolOf(r2)!.Position);
        Assert.Equal(w1Before, Points(w1.Id));
        var (symbols, wires) = AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog);
        Assert.Empty(symbols);
        Assert.Empty(wires);
        views.Undo();
        Assert.Equal(new Point2(10, 12), views.Schematic.SymbolOf(r2)!.Position);
        // Un símbolo arrastrado sobre un cable ajeno: Ordenar deja el símbolo y vuelve a trazar ese cable, no el otro.
        views.Undo();
        views.MoveSymbol(r2, new Point2(15, 12));
        Assert.Single(AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog).Wires, w1.Id);
        Assert.Equal(1, views.ArrangeSchematic());
        Assert.Equal(new Point2(15, 12), views.Schematic.SymbolOf(r2)!.Position);
        Assert.NotEqual(w1Before, Points(w1.Id));
        Assert.Empty(AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog).Wires);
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
