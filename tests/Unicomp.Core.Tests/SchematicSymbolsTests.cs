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
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;

namespace Unicomp.Core.Tests;

/// <summary>Símbolos nuevos del esquema (operacional por canal, termistor, LDR, potenciómetro, conector, caja compacta) y lo que la simulación y el multímetro enseñan sobre él.</summary>
public class SchematicSymbolsTests
{
    private static PinRef P(string reference, string pin) => new(reference, pin);

    [Fact]
    public void The_catalog_symbol_kind_picks_the_shape_and_an_old_catalog_falls_back_on_the_electrical_model()
    {
        var exported = StudentTestSupport.ExportedCatalog();
        // El extracto ya dice OpAmp y Potentiometer; un catálogo anterior los traía como Module y se leen por su modelo.
        Assert.Equal(SymbolKind.OpAmp, exported.Get("LM358").Symbol.Kind);
        Assert.Equal(SymbolKind.Potentiometer, exported.Get("Potenciometro_B10K").Symbol.Kind);
        var old = exported.Get("LM358") with { Symbol = new(SymbolKind.Module) };
        Assert.Equal(SymbolKind.OpAmp, SymbolShapes.KindOf(old));
        Assert.Equal(2, SymbolShapes.Units(old));
        Assert.Equal(SymbolKind.Potentiometer, SymbolShapes.KindOf(TestCatalog.Create().Get("potenciometro_10k")));

        // El cursor del potenciómetro (el segundo pin) entra por arriba; los extremos, a los lados.
        var pot = SymbolShapes.Of(exported.Get("Potenciometro_B10K"));
        Assert.Equal([new Point2(-1, 0), new Point2(0, -1), new Point2(1, 0)], pot.Pins.Select(p => p.End));

        // Termistor y LDR son la resistencia con su marca: más trazos, los mismos dos extremos.
        var resistor = exported.Get("Resistencia_1k");
        var plain = SymbolShapes.Of(resistor);
        foreach (var kind in new[] { SymbolKind.Thermistor, SymbolKind.Ldr })
        {
            var shape = SymbolShapes.Of(resistor with { Symbol = new(kind) });
            Assert.True(shape.Lines.Count > plain.Lines.Count);
            Assert.Equal(plain.Pins.Select(p => p.End), shape.Pins.Select(p => p.End));
        }

        // Conector: todos los pines a la izquierda, numerados.
        var header = SymbolShapes.Of(TestCatalog.Create().Get("dip8") with { Symbol = new(SymbolKind.Connector) });
        Assert.All(header.Pins, p => Assert.Equal(-1, p.End.X));
        Assert.Equal(["1", "2", "3", "4", "5", "6", "7", "8"], header.Pins.Select(p => p.Label));
    }

    [Fact]
    public void The_three_pin_changeover_switch_draws_every_leg_at_its_own_end()
    {
        var two = TestCatalog.Create().Get("interruptor");
        var spdt = two with { Id = "spdt", Pins = [.. two.Pins, two.Pins[1] with { Name = "3" }] };
        var shape = SymbolShapes.Of(spdt);
        Assert.Equal(3, shape.Pins.Select(p => p.End).Distinct().Count());
        // El común (la 2) a la izquierda y las otras dos a la derecha.
        Assert.Equal(-1, shape.Pins.Single(p => p.Name == "2").End.X);
        Assert.All(shape.Pins.Where(p => p.Name != "2"), p => Assert.Equal(1, p.End.X));
    }

    [Fact]
    public void Each_op_amp_channel_moves_on_its_own_and_a_module_box_toggles_between_all_pins_and_the_wired_ones()
    {
        var editor = new EditorSession(StudentTestSupport.ExportedCatalog());
        var views = editor.Views;
        var u = views.AddComponent("LM358", new Point2(0, 0));
        var esp = views.AddComponent("ESP32_DevKit_30P", new Point2(20, 0));
        views.Connect(P(u, "7"), P(esp, "G34"));
        var b = views.Schematic.SymbolOf(u, 1)!;
        Assert.NotEqual(views.Schematic.SymbolOf(u)!.Position, b.Position);

        // Arrastrar el canal B mueve solo ese triángulo; el cable del pin 7 lo sigue.
        var s = editor.Schematic;
        s.Press(b.Position);
        s.Move(new Point2(b.Position.X + 3, b.Position.Y + 2));
        s.Release(new Point2(b.Position.X + 3, b.Position.Y + 2));
        Assert.Equal(new Point2(0, 0), views.Schematic.SymbolOf(u)!.Position);
        Assert.Equal(new Point2(b.Position.X + 3, b.Position.Y + 2), views.Schematic.SymbolOf(u, 1)!.Position);
        var wire = Assert.Single(views.Schematic.Wires);
        Assert.Equal(s.PinEnd(P(u, "7")), wire.Points[0]);

        // Borrar la pieza se lleva sus dos símbolos.
        s.SelectReference(esp);
        Assert.True(s.ToggleAllPins());
        var compact = new SchematicNets(views.Circuit, views.Catalog).Shape(views.Schematic.SymbolOf(esp)!);
        Assert.Equal(["G34"], compact.Pins.Select(p => p.Name));
        Assert.Equal(s.PinEnd(P(esp, "G34")), Assert.Single(views.Schematic.Wires).Points[^1]);
        Assert.False(s.ToggleAllPins());
        Assert.Equal(30, new SchematicNets(views.Circuit, views.Catalog).Shape(views.Schematic.SymbolOf(esp)!).Pins.Count);
        s.SelectReference(u);
        Assert.True(s.DeleteSelected());
        Assert.DoesNotContain(views.Schematic.Symbols, x => x.Reference == u);
    }

    [Fact]
    public void A_long_wire_becomes_two_net_labels_and_a_long_ground_wire_two_ground_symbols()
    {
        var views = new Sync.CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", new Point2(0, 0));
        var esp = views.AddComponent("esp32_devkit_30p", new Point2(40, 0));
        var v = views.AddComponent("fuente_dc", new Point2(0, 12));
        var signal = views.Connect(P(r, "2"), P(esp, "G34"));
        var ground = views.Connect(P(v, "-"), P(esp, "GND"));
        var nets = new SchematicNets(views.Circuit, views.Catalog);
        var flags = nets.Flags(views.Schematic);
        // La señal: un tramo corto en cada pin y la etiqueta con el nombre del pin del micro; nada cruza los 40 pasos.
        var drawn = views.Schematic.Wires.Single(w => w.WireId == signal.Id);
        Assert.True(drawn.Gap > 0);
        Assert.All(drawn.Drawn(), s => Assert.True(MathF.Abs(s.A.X - s.B.X) + MathF.Abs(s.A.Y - s.B.Y) <= 2));
        Assert.Equal(2, flags.Count(f => f is { Text: "G34", Ground: false }));
        // La masa de dos pines que saldría larga: símbolo de masa en cada lado en vez de etiqueta.
        Assert.True(views.Schematic.Wires.Single(w => w.WireId == ground.Id).Gap > 0);
        Assert.Equal(2, flags.Count(f => f.Ground));
        Assert.Empty(views.PendingConnections());
        // Acercar la resistencia vuelve a dar un cable entero: en línea recta y tan cerca, las dos etiquetas G34 quedarían enfrentadas.
        views.MoveSymbol(r, new Point2(32, 3));
        Assert.Equal(0, views.Schematic.Wires.Single(w => w.WireId == signal.Id).Gap);
        Assert.DoesNotContain(new SchematicNets(views.Circuit, views.Catalog).Flags(views.Schematic), f => f.Text == "G34");
    }

    [Fact]
    public void With_a_simulation_snapshot_the_schematic_shows_each_net_voltage_and_each_part_current()
    {
        var views = new Sync.CircuitViews(TestCatalog.Create());
        var v = views.AddComponent("fuente_dc");
        var r = views.AddComponent("resistencia_330");
        var led = views.AddComponent("led_5mm_rojo");
        views.Connect(P(v, "+"), P(r, "1"));
        views.Connect(P(r, "2"), P(led, "A"));
        views.Connect(P(led, "K"), P(v, "-"));
        Assert.DoesNotContain(SchematicDrawing.Build(views.Circuit, views.Schematic, views.Catalog), i => i.Ink == Ink.Live);

        using var live = new LiveSimulation(views.Catalog);
        live.Set(views.Circuit);
        var snapshot = live.Advance(0.01);
        var texts = SchematicDrawing.Build(views.Circuit, views.Schematic, views.Catalog, snapshot).OfType<DrawText>().Where(t => t.Ink == Ink.Live).ToList();
        // Las mismas cifras que el 3D: 5 V en la red de la fuente, la tensión del ánodo y la corriente de la rama en la resistencia y en el LED.
        Assert.Contains(texts, t => t.Text == Measurement.Format(snapshot.Voltage(P(v, "+"))!.Value, "V"));
        Assert.Contains(texts, t => t.Text == Measurement.Format(snapshot.Voltage(P(led, "A"))!.Value, "V"));
        var amps = Measurement.Format(Math.Abs(snapshot.Current(r)), "A");
        // Una sola rama sin nudos: la corriente es la misma en la fuente, la resistencia y el LED, y se rotula una vez.
        Assert.Single(texts, t => t.Text == amps && t.Owner is not null);
        Assert.DoesNotContain(texts, t => t.Text.StartsWith("0,00 V", StringComparison.Ordinal));
        Assert.Contains(amps, SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog, live: snapshot));
    }

    [Fact]
    public void In_measure_mode_a_click_on_a_schematic_pin_or_wire_places_a_multimeter_probe()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var views = editor.Views;
        var v = views.AddComponent("fuente_dc", new Point2(0, 0));
        var r = views.AddComponent("resistencia_330", new Point2(8, -1));
        var led = views.AddComponent("led_5mm_rojo", new Point2(16, -1));
        views.Connect(P(v, "+"), P(r, "1"));
        var middle = views.Connect(P(r, "2"), P(led, "A"));
        views.Connect(P(led, "K"), P(v, "-"));
        editor.ViewsChanged();
        editor.BeginMeasure();
        var s = editor.Schematic;
        var wires = views.Circuit.Wires.Count;

        // Primera punta en el pin + de la fuente; la segunda, pulsando el cable entre la resistencia y el LED.
        s.Press(s.PinEnd(P(v, "+")));
        s.Release(s.PinEnd(P(v, "+")));
        Assert.Equal(Terminal.Of(P(v, "+")), editor.ProbeA);
        Assert.Null(editor.ProbeB);
        var route = views.Schematic.Wires.Single(w => w.WireId == middle.Id).Points;
        var on = new Point2((route[0].X + route[1].X) / 2, (route[0].Y + route[1].Y) / 2);
        s.Press(on);
        s.Release(on);
        Assert.Equal(Terminal.Of(P(r, "2")), editor.ProbeB);
        // Medir no cablea ni arrastra nada, y la lectura es la caída en la resistencia.
        Assert.Equal(SchematicDrag.None, s.Drag);
        Assert.Equal(wires, views.Circuit.Wires.Count);
        editor.Live.Advance(0.01);
        var reading = editor.Reading;
        Assert.NotNull(reading);
        Assert.InRange(reading.Volts!.Value, 2.5, 3.5);
    }
}
