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
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Regresiones de la revisión de la rama del esquema: el dibujo no afirma conexiones que el Circuit no tiene y la edición desde el esquema no deja estados a medias.</summary>
public class SchematicReviewTests
{
    private static readonly Vector3 Down = new(0, -1, 0);

    private static PinRef P(string reference, string pin) => new(reference, pin);

    private static ComponentCatalog WithFan()
    {
        var exported = StudentTestSupport.ExportedCatalog();
        var fan = new ComponentDefinition("Ventilador", "Ventilador", "actuadores", "M",
            [new("+5V", PinKind.Leg, default, Down, Role: PinRole.Positive), new("GND", PinKind.Leg, default, Down, Role: PinRole.Negative)],
            new(ElectricalModel.Motor), new(SymbolKind.Module));
        return exported with { Components = [.. exported.Components, fan] };
    }

    private static (Circuit.Circuit Circuit, Schematic.Schematic Schematic, SchematicNets Nets) Laid(ComponentCatalog catalog, Action<Circuit.Circuit> build)
    {
        var circuit = new Circuit.Circuit();
        build(circuit);
        var schematic = new Schematic.Schematic();
        AutoLayoutSchematic.Fill(circuit, schematic, catalog);
        return (circuit, schematic, new SchematicNets(circuit, catalog));
    }

    private static void Star(Circuit.Circuit circuit, params PinRef[] pins)
    {
        for (var i = 1; i < pins.Length; i++) circuit.Connect(pins[0], pins[i]);
    }

    [Fact]
    public void A_switched_node_with_a_pin_called_gnd_is_drawn_with_wires_not_as_ground()
    {
        // Ventilador conmutado por abajo: su pin «GND» va al nudo conmutado, que no es la masa.
        var (circuit, schematic, nets) = Laid(WithFan(), c =>
        {
            c.Components.Add(new("V1", "Fuente_12V_5A", 5));
            c.Components.Add(new("M1", "Ventilador"));
            foreach (var r in new[] { "R1", "R2", "R3" }) c.Components.Add(new(r, "Resistencia_1k"));
            c.Connect(P("V1", "+V1"), P("M1", "+5V"));
            Star(c, P("M1", "GND"), P("R1", "1"), P("R2", "1"));
            Star(c, P("V1", "-V1"), P("R1", "2"), P("R2", "2"), P("R3", "2"));
        });
        Assert.Null(nets.PortOf(P("M1", "GND")));
        Assert.False(nets.IsGround(nets.NetOf(P("M1", "GND"))));
        Assert.Equal(PortKind.Ground, nets.PortOf(P("R1", "2"))!.Value.Kind);
        var switched = circuit.Wires.Where(w => nets.NetOf(w.A) == nets.NetOf(P("M1", "GND"))).Select(w => w.Id).ToList();
        Assert.All(switched, id => Assert.Contains(schematic.Wires, w => w.WireId == id));
    }

    [Fact]
    public void A_two_pin_rail_on_the_micro_is_named_by_its_voltage_not_by_the_pin()
    {
        // Guía del divisor: 3V3 del ESP32 a un extremo del potenciómetro; sus etiquetas dicen «3,3 V», como los símbolos de alimentación.
        var (_, _, nets) = Laid(StudentTestSupport.ExportedCatalog(), c =>
        {
            c.Components.Add(new("U1", "ESP32_DevKit_30P"));
            c.Components.Add(new("R1", "Resistencia_1k"));
            c.Connect(P("U1", "3V3"), P("R1", "1"));
        });
        Assert.Equal("3,3 V", nets.NameOf(nets.NetOf(P("R1", "1"))));
    }

    [Fact]
    public void Two_grounds_that_are_not_joined_do_not_share_the_ground_symbol_or_the_name()
    {
        var (circuit, schematic, nets) = Laid(StudentTestSupport.ExportedCatalog(), c =>
        {
            foreach (var v in new[] { "V1", "V2" }) c.Components.Add(new(v, "Fuente_12V_5A", 9));
            foreach (var r in new[] { "R1", "R2", "R3", "R4" }) c.Components.Add(new(r, "Resistencia_1k"));
            Star(c, P("V1", "-V1"), P("R1", "2"), P("R2", "2"));
            Star(c, P("V2", "-V1"), P("R3", "2"), P("R4", "2"));
            Star(c, P("V1", "+V1"), P("R1", "1"), P("R2", "1"));
            Star(c, P("V2", "+V1"), P("R3", "1"), P("R4", "1"));
        });
        var (first, second) = (nets.NetOf(P("V1", "-V1")), nets.NetOf(P("V2", "-V1")));
        Assert.True(nets.IsGround(first));
        Assert.False(nets.IsGround(second));
        Assert.Null(nets.PortOf(P("V2", "-V1")));
        Assert.NotEqual(nets.NameOf(first), nets.NameOf(second));
        // Los dos rieles de 9 V tampoco se llaman igual.
        var rails = schematic.Symbols.SelectMany(nets.Ports).Where(p => p.Kind == PortKind.Power).ToList();
        Assert.NotEqual(rails.First(p => p.Pin.Component == "R1").Label, rails.First(p => p.Pin.Component == "R3").Label);
        Assert.Equal(nets.Nets.Count, nets.Nets.Select(n => nets.NameOf(n.Id)).Distinct().Count());
    }

    [Fact]
    public void The_cut_wire_of_one_net_never_ends_on_the_label_of_another_net_with_the_same_rail()
    {
        var views = new CircuitViews(StudentTestSupport.ExportedCatalog());
        var v1 = views.AddComponent("Fuente_12V_5A", new Point2(0, 0), value: 9);
        var r1 = views.AddComponent("Resistencia_1k", new Point2(16, 0));
        var v2 = views.AddComponent("Fuente_12V_5A", new Point2(0, 6), value: 9);
        var r2 = views.AddComponent("Resistencia_1k", new Point2(16, 6));
        views.Connect(P(v1, "+V1"), P(r1, "1"));
        views.Connect(P(v2, "+V1"), P(r2, "1"));
        Assert.All(views.Schematic.Wires, w => Assert.True(w.Gap > 0));
        Assert.Equal(0, SchematicMetrics.Wires(views.Circuit, views.Schematic).Crossings);
        var flags = new SchematicNets(views.Circuit, views.Catalog).Flags(views.Schematic);
        Assert.Equal(2, flags.GroupBy(f => f.Net).Count());
        Assert.All(flags.GroupBy(f => f.Text), g => Assert.Single(g.Select(f => f.Net).Distinct()));
    }

    [Fact]
    public void Two_supplies_joined_by_a_mains_pin_the_symbol_does_not_draw_still_lay_out()
    {
        // L, N y PE no salen en el símbolo de la fuente, pero se cablean en el 3D: colocar la segunda fuente anclada por «L» lanzaba.
        var views = new CircuitViews(StudentTestSupport.ExportedCatalog());
        var v1 = views.AddComponent("Fuente_12V_5A");
        var v2 = views.AddComponent("Fuente_12V_5A");
        views.Connect(P(v1, "L"), P(v2, "L"));
        Assert.Equal(2, views.Schematic.Symbols.Count);
        Assert.False(views.Schematic.Manual);
    }

    [Fact]
    public void Delete_with_nothing_selected_keeps_the_automatic_layout_and_undoing_a_schematic_wire_or_delete_gives_it_back()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var views = editor.Views;
        var r = views.AddComponent("resistencia_330");
        var led = views.AddComponent("led_5mm_rojo");
        var s = editor.Schematic;
        _ = views.Schematic;
        Assert.False(s.DeleteSelected());
        Assert.False(views.Schematic.Manual);

        // Cablear en el esquema lo vuelve manual (D-012) dentro del mismo paso: deshacerlo devuelve el automático.
        var (from, to) = (s.PinEnd(P(r, "2")), s.PinEnd(P(led, "A")));
        s.Press(from);
        s.Move(to);
        s.Release(to);
        Assert.Single(views.Circuit.Wires);
        Assert.True(views.Schematic.Manual);
        views.Undo();
        Assert.Empty(views.Circuit.Wires);
        Assert.False(views.Schematic.Manual);

        s.SelectReference(led);
        Assert.True(s.DeleteSelected());
        Assert.True(views.Schematic.Manual);
        views.Undo();
        Assert.False(views.Schematic.Manual);
    }

    [Fact]
    public void Delete_on_the_ground_symbol_of_the_hub_pin_detaches_that_pin_and_keeps_the_rest_of_the_net_together()
    {
        var editor = new EditorSession(TestCatalog.Create());
        var views = editor.Views;
        var v = views.AddComponent("fuente_dc");
        var parts = new[] { views.AddComponent("resistencia_330"), views.AddComponent("resistencia_330"), views.AddComponent("resistencia_330") };
        // En estrella desde el pin de la fuente, como llegan las redes del 3D.
        foreach (var r in parts) views.Connect(P(v, "-"), P(r, "2"));
        var nets = new SchematicNets(views.Circuit, views.Catalog);
        var glyph = nets.Ports(views.Schematic.SymbolOf(v)!).Single(p => p.Pin == P(v, "-")).Bounds;
        var at = new Point2((glyph.Min.X + glyph.Max.X) / 2, (glyph.Min.Y + glyph.Max.Y) / 2);
        var s = editor.Schematic;
        s.Press(at);
        s.Release(at);
        Assert.Equal(P(v, "-"), s.SelectedPort);
        Assert.True(s.DeleteSelected());
        Assert.DoesNotContain(views.Circuit.Wires, w => w.A == P(v, "-") || w.B == P(v, "-"));
        Assert.True(views.Circuit.Connected(P(parts[0], "2"), P(parts[1], "2")));
        Assert.True(views.Circuit.Connected(P(parts[0], "2"), P(parts[2], "2")));
        views.Undo();
        Assert.Equal(3, views.Circuit.Wires.Count(w => w.A == P(v, "-") || w.B == P(v, "-")));
    }

    [Fact]
    public void The_four_leg_push_button_is_drawn_open()
    {
        var shape = SymbolShapes.Of(StudentTestSupport.ExportedCatalog().Get("Pulsador_6x6"));
        var lever = Assert.Single(shape.Lines, l => l.A.X != l.B.X && l.A.Y != l.B.Y);
        var tip = lever.A.X > lever.B.X ? lever.A : lever.B;
        // La punta de la palanca no toca ningún trazo del lado derecho: el contacto se lee abierto.
        Assert.DoesNotContain(shape.Lines.Where(l => l != lever && MathF.Max(l.A.X, l.B.X) > 0), l =>
            tip.X >= MathF.Min(l.A.X, l.B.X) - 0.1f && tip.X <= MathF.Max(l.A.X, l.B.X) + 0.1f && tip.Y >= MathF.Min(l.A.Y, l.B.Y) - 0.1f && tip.Y <= MathF.Max(l.A.Y, l.B.Y) + 0.1f);
    }

    [Fact]
    public void The_value_of_a_lying_potentiometer_clears_its_body()
    {
        var shape = SymbolShapes.Of(StudentTestSupport.ExportedCatalog().Get("Potenciometro_B10K"));
        var body = shape.Lines.Where(l => l.A.Y == l.B.Y && MathF.Abs(l.A.X - l.B.X) > 1).Min(l => l.A.Y);
        Assert.True(shape.LabelBox(new SymbolPlacement("RV1", default), "RV1", "10 kΩ").Max.Y <= body - 0.15f);
    }

    [Fact]
    public void An_ic_or_connector_pin_is_labelled_with_its_name_and_numbered_pins_go_in_numeric_order()
    {
        // El catálogo trae los pines en orden alfabético («1», «10», «11»… «2»): el índice en la lista no es el número de la pata.
        var exported = StudentTestSupport.ExportedCatalog();
        foreach (var kind in new[] { SymbolKind.Ic, SymbolKind.Connector })
        {
            var shape = SymbolShapes.Of(exported.Get("74HC14") with { Symbol = new(kind) });
            Assert.All(shape.Pins, p => Assert.Equal(p.Name, p.Label));
            var left = shape.Pins.Where(p => p.End.X < 0).OrderBy(p => p.End.Y).Select(p => p.Name).ToList();
            Assert.Equal(["1", "2", "3", "4", "5", "6", "7"], left.Take(7));
        }
        // Y el pin con nombre lo enseña, no un número de orden.
        Assert.Equal(["GND", "OUT", "VCC"], SymbolShapes.Of(exported.Get("FC-51") with { Symbol = new(SymbolKind.Ic) }).Pins.Select(p => p.Label));
    }

    [Fact]
    public void The_ground_of_a_side_pin_stays_clear_of_the_supply_arrow_of_the_pin_below()
    {
        // FC-51: GND y VCC en filas contiguas del mismo lado; tres módulos para que masa y alimentación sean símbolos.
        var (_, schematic, nets) = Laid(StudentTestSupport.ExportedCatalog(), c =>
        {
            c.Components.Add(new("V1", "Fuente_12V_5A", 5));
            foreach (var u in new[] { "U1", "U2" }) c.Components.Add(new(u, "FC-51"));
            Star(c, P("V1", "+V1"), P("U1", "VCC"), P("U2", "VCC"));
            Star(c, P("V1", "-V1"), P("U1", "GND"), P("U2", "GND"));
        });
        var ports = nets.Ports(schematic.SymbolOf("U1")!).ToList();
        var (ground, power) = (ports.Single(p => p.Kind == PortKind.Ground).Bounds, ports.Single(p => p.Kind == PortKind.Power).Bounds);
        Assert.True(ground.Max.Y + 0.2f <= power.Min.Y || power.Max.Y + 0.2f <= ground.Min.Y || ground.Max.X + 0.2f <= power.Min.X || power.Max.X + 0.2f <= ground.Min.X,
            $"masa {ground} y alimentación {power} se tocan");
        // Lo mismo la masa de un cable partido que sale de lado: no baja hasta la fila siguiente.
        Assert.True(new NetFlag(default, new Point2(-1, 0), "GND", Ground: true).Bounds.Max.Y <= 0.5f);
    }

    [Fact]
    public void A_supply_on_a_pin_that_looks_down_is_a_bar_not_an_arrow_pointing_at_the_floor()
    {
        // Resistencia de pie con la alimentación en la pata de abajo: una flecha hacia abajo se leería como masa o riel negativo.
        var catalog = StudentTestSupport.ExportedCatalog();
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "Fuente_12V_5A", 5));
        foreach (var r in new[] { "R1", "R2", "R3" }) circuit.Components.Add(new(r, "Resistencia_1k"));
        Star(circuit, P("V1", "+V1"), P("R1", "1"), P("R2", "1"), P("R3", "1"));
        var nets = new SchematicNets(circuit, catalog);
        var down = nets.Ports(new SymbolPlacement("R1", default, Rotation: 3)).Single();
        var up = nets.Ports(new SymbolPlacement("R1", default, Rotation: 1)).Single();
        Assert.Equal(3, up.Lines.Count);
        Assert.Contains(up.Lines, l => l.A.X != l.B.X && l.A.Y != l.B.Y);
        // Hacia abajo: un tramo y una barra, sin punta; el rótulo, debajo.
        Assert.Equal(2, down.Lines.Count);
        Assert.All(down.Lines, l => Assert.True(l.A.X == l.B.X || l.A.Y == l.B.Y));
        Assert.True(down.LabelAt.Y > down.Lines.Max(l => l.B.Y));
    }

    private static (Circuit.Circuit Circuit, Schematic.Schematic Schematic, SchematicNets Nets) Station()
    {
        var catalog = StationCircuit.Catalog();
        var circuit = StationCircuit.Build();
        var schematic = new Schematic.Schematic();
        AutoLayoutSchematic.Fill(circuit, schematic, catalog);
        return (circuit, schematic, new SchematicNets(circuit, catalog));
    }

    [Fact]
    public void A_label_put_on_the_left_of_an_upright_part_ends_next_to_its_own_body()
    {
        var (_, schematic, nets) = Station();
        var left = schematic.Symbols.Where(s => s.Rotation % 2 != 0 && nets.Boxes(s).Label.Max.X <= nets.Shape(s).Bounds(s).Min.X).ToList();
        Assert.NotEmpty(left);
        Assert.All(left, s =>
        {
            var shape = nets.Shape(s);
            // Alineada a la derecha: acaba a 0,35 de su cuerpo por largo que sea el texto, y no a un ancho estimado de distancia.
            Assert.Equal(-1, shape.Align(s));
            Assert.Equal(shape.Bounds(s).Min.X - 0.35f, shape.LabelAt(s).X, 3);
            Assert.Equal(shape.LabelAt(s).X, nets.Boxes(s).Label.Max.X, 3);
        });
    }

    [Fact]
    public void The_unused_channel_of_a_dual_op_amp_goes_to_a_corner_of_the_sheet_not_inside_a_block()
    {
        var (circuit, schematic, nets) = Station();
        // U2:B tiene la 5 a masa, la 6 a 3V3 y la 7 al aire: no es una etapa del circuito. Va a una esquina (antes, debajo de todo, alargando la hoja):
        // todo lo cableado le queda encima o a la izquierda.
        var unused = nets.Boxes(schematic.SymbolOf("U2", 1)!).Body;
        var wired = circuit.Wires.Where(w => !nets.IsPort(w)).SelectMany(w => new[] { w.A.Component, w.B.Component }).ToHashSet();
        Assert.All(schematic.Symbols.Where(s => wired.Contains(s.Reference) && !(s.Reference == "U2" && s.Unit == 1)), s =>
            Assert.True(nets.Boxes(s).Body.Max.Y <= unused.Min.Y || nets.Boxes(s).Body.Max.X <= unused.Min.X, $"{s.Reference}:{s.Unit} queda por debajo y a la derecha de U2:B"));
    }

    [Fact]
    public void A_block_that_rises_nothing_sits_right_under_the_previous_one()
    {
        // Dos cadenas R-LED sin relación: la segunda no deja cuatro filas en blanco «para lo que sube» si no sube nada.
        var (_, schematic, nets) = Laid(StudentTestSupport.ExportedCatalog(), c =>
        {
            foreach (var r in new[] { "R1", "R2" }) c.Components.Add(new(r, "Resistencia_1k"));
            foreach (var d in new[] { "D1", "D2" }) c.Components.Add(new(d, "LED_5mm_Rojo"));
            c.Connect(P("R1", "2"), P("D1", "A"));
            c.Connect(P("R2", "2"), P("D2", "A"));
        });
        float Top(string r) => MathF.Min(nets.Boxes(schematic.SymbolOf(r)!).Body.Min.Y, nets.Boxes(schematic.SymbolOf(r)!).Label.Min.Y);
        float Bottom(string r) => MathF.Max(nets.Boxes(schematic.SymbolOf(r)!).Body.Max.Y, nets.Boxes(schematic.SymbolOf(r)!).Label.Max.Y);
        var gap = MathF.Min(Top("R2"), Top("D2")) - MathF.Max(Bottom("R1"), Bottom("D1"));
        Assert.InRange(gap, 2, 3);
    }

    [Fact]
    public void In_a_hand_arranged_schematic_wiring_another_pin_of_a_compact_box_does_not_shift_its_rows_or_retrace_the_wires()
    {
        var views = new CircuitViews(StudentTestSupport.ExportedCatalog());
        var esp = views.AddComponent("ESP32_DevKit_30P");
        var parts = new[] { views.AddComponent("Resistencia_1k"), views.AddComponent("Resistencia_1k"), views.AddComponent("Resistencia_1k") };
        views.Connect(P(parts[0], "2"), P(esp, "G32"));
        views.Connect(P(parts[1], "2"), P(esp, "G33"));
        Assert.True(views.Schematic.SymbolOf(esp)!.Compact);
        views.MoveSymbol(parts[2], new Point2(-20, 20));
        SchematicNets Nets() => new(views.Circuit, views.Catalog);
        var before = new[] { "G32", "G33" }.Select(pin => Nets().PinPosition(P(esp, pin), views.Schematic)).ToList();
        var wires = views.Schematic.Wires.Select(w => string.Join(' ', w.Points)).Order().ToList();

        // G25 va antes que G32 y G33 en el catálogo: sin orden fijo las bajaba una fila y sus cables se trazaban de nuevo.
        views.Connect(P(parts[2], "2"), P(esp, "G25"));
        Assert.Equal(before, new[] { "G32", "G33" }.Select(pin => Nets().PinPosition(P(esp, pin), views.Schematic)).ToList());
        Assert.Contains("G25", Nets().Shape(views.Schematic.SymbolOf(esp)!).Pins.Select(p => p.Name));
        Assert.Equal(wires, views.Schematic.Wires.Where(w => w.WireId != views.Circuit.Wires[^1].Id).Select(w => string.Join(' ', w.Points)).Order().ToList());

        // Sin ningún cable la caja sigue compacta: no salta a sus 30 pines.
        foreach (var w in views.Circuit.Wires.Select(w => w.Id).ToList()) views.Disconnect(w);
        Assert.Equal(3, Nets().Shape(views.Schematic.SymbolOf(esp)!).Pins.Count);
    }

    [Fact]
    public void The_pin_the_guide_asks_for_shows_on_a_compact_box_and_can_be_wired_from_the_schematic()
    {
        // Guía esp32-fc51 montada en el 3D: tras VIN-VCC el ESP32 queda compacto con solo VIN; el paso siguiente pide U1.GND.
        var editor = new EditorSession(StudentTestSupport.ExportedCatalog());
        var views = editor.Views;
        var esp = views.AddComponent("ESP32_DevKit_30P");
        var sensor = views.AddComponent("FC-51");
        views.Connect(P(esp, "VIN"), P(sensor, "VCC"));
        Assert.Equal(["VIN"], new SchematicNets(views.Circuit, views.Catalog).Shape(views.Schematic.SymbolOf(esp)!).Pins.Select(p => p.Name));

        views.Reveal([P(esp, "GND"), P(sensor, "GND")]);
        Assert.False(views.Schematic.Manual);
        Assert.Contains(SchematicDrawing.Build(views.Circuit, views.Schematic, views.Catalog).OfType<DrawDot>(), d => d.Owner == esp && d.Pin == "GND");
        var s = editor.Schematic;
        Assert.Equal(P(esp, "GND"), s.PinAt(s.PinEnd(P(esp, "GND"))));
        Assert.Empty(AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog).Symbols);
    }

    [Fact]
    public void Duplicating_a_dual_op_amp_keeps_where_and_how_each_channel_was_placed_and_a_compact_box_stays_compact()
    {
        var editor = new EditorSession(StudentTestSupport.ExportedCatalog());
        var views = editor.Views;
        var u = views.AddComponent("LM358", new Point2(0, 0));
        views.MoveSymbol(u, new Point2(9, 7), unit: 1);
        views.RotateSymbol(u, unit: 1);
        var esp = views.AddComponent("ESP32_DevKit_30P", new Point2(30, 0));
        views.Connect(P(u, "1"), P(esp, "G34"));
        views.SetCompact(esp, true);
        var s = editor.Schematic;
        s.SelectAll();
        var pasted = s.Duplicate();
        var (copy, box) = (pasted[0], pasted[1]);
        var (a, b) = (views.Schematic.SymbolOf(copy)!, views.Schematic.SymbolOf(copy, 1)!);
        Assert.Equal(new Point2(9, 7), new Point2(b.Position.X - a.Position.X, b.Position.Y - a.Position.Y));
        Assert.Equal(1, b.Rotation);
        Assert.True(views.Schematic.SymbolOf(box)!.Compact);
        Assert.Equal(["G34"], new SchematicNets(views.Circuit, views.Catalog).Shape(views.Schematic.SymbolOf(box)!).Pins.Select(p => p.Name));
    }

    [Fact]
    public void No_live_voltage_or_current_label_lands_on_another_text_a_symbol_or_a_wire()
    {
        var catalog = StationCircuit.Catalog();
        var circuit = StationCircuit.Build();
        circuit.Components.Add(new ComponentInstance("V1", "Fuente_12V_5A", 5));
        circuit.Connect(P("V1", "+V1"), P("U3", "5V"));
        circuit.Connect(P("V1", "-V1"), P("U3", "GND"));
        var schematic = new Schematic.Schematic();
        AutoLayoutSchematic.Fill(circuit, schematic, catalog);
        using var live = new LiveSimulation(catalog);
        live.Set(circuit);
        var items = SchematicDrawing.Build(circuit, schematic, catalog, live.Advance(0.05));
        var texts = items.OfType<DrawText>().ToList();
        var labels = texts.Where(t => t.Ink == Ink.Live).ToList();
        Assert.True(labels.Count >= 15, $"solo {labels.Count} rótulos");
        static bool Overlap((Point2 Min, Point2 Max) a, (Point2 Min, Point2 Max) b) => a.Min.X < b.Max.X && a.Max.X > b.Min.X && a.Min.Y < b.Max.Y && a.Max.Y > b.Min.Y;
        foreach (var label in labels)
        {
            var box = SchematicDrawing.TextBox(label);
            Assert.DoesNotContain(texts, t => t != label && Overlap(box, SchematicDrawing.TextBox(t)));
            // Ni sobre un cable (se leería como la tensión de esa otra red) ni sobre el trazo de un símbolo.
            Assert.DoesNotContain(items.OfType<DrawLine>(), l => Overlap(box, (new Point2(MathF.Min(l.A.X, l.B.X) - 0.01f, MathF.Min(l.A.Y, l.B.Y) - 0.01f), new Point2(MathF.Max(l.A.X, l.B.X) + 0.01f, MathF.Max(l.A.Y, l.B.Y) + 0.01f))));
        }
        // Piezas en serie sin nudo entre ellas llevan la misma corriente: se rotula una sola (RLED y LED2).
        Assert.Single(labels, t => t.Owner is "RLED" or "LED2");
    }

    [Fact]
    public void Undo_and_redo_of_a_3d_edit_leave_the_schematic_laid_out_as_before()
    {
        var views = new CircuitViews(StudentTestSupport.ExportedCatalog());
        var r1 = views.AddComponent("Resistencia_1k", anchor3D: new Nets.Hole("c", 1));
        var led = views.AddComponent("LED_5mm_Rojo", anchor3D: new Nets.Hole("c", 9));
        var v = views.AddComponent("Fuente_12V_5A");
        views.Connect3D(Nets.Terminal.Of(P(led, "K")), Nets.Terminal.Of(P(v, "-V1")));
        views.Connect3D(Nets.Terminal.Of(P(r1, "2")), Nets.Terminal.Of(P(led, "A")));
        _ = views.Schematic;
        views.Connect3D(Nets.Terminal.Of(P(v, "+V1")), Nets.Terminal.Of(P(r1, "1")));
        var before = views.Schematic.Symbols.OrderBy(x => x.Reference).ToList();
        var wires = views.Schematic.Wires.Select(w => string.Join(' ', w.Points)).Order().ToList();
        views.Undo();
        _ = views.Schematic;
        views.Redo();
        Assert.Equal(before, views.Schematic.Symbols.OrderBy(x => x.Reference).ToList());
        Assert.Equal(wires, views.Schematic.Wires.Select(w => string.Join(' ', w.Points)).Order().ToList());
    }

    [Fact]
    public void A_file_that_does_not_say_manual_keeps_its_schematic_whatever_its_version()
    {
        // Otra rama también guarda «version: 3» sin el campo: su esquema pudo ordenarlo el alumno y no se reordena al abrirlo.
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", new Point2(7, 9));
        var json = Serialization.AssemblyJson.Write(views.Assembly);
        Assert.Contains("\"manual\": true", json);
        var read = Serialization.AssemblyJson.Read(System.Text.RegularExpressions.Regex.Replace(json, ",\\s*\"manual\": true", ""));
        Assert.True(read.Schematic.Manual);
        Assert.Equal(new Point2(7, 9), new CircuitViews(views.Catalog, read).Schematic.SymbolOf(r)!.Position);
        // El montaje nuevo y el archivo sin símbolos siguen en automático.
        Assert.False(new Serialization.Assembly().Schematic.Manual);
        Assert.False(Serialization.AssemblyJson.Read(Serialization.AssemblyJson.Write(new Serialization.Assembly())).Schematic.Manual);
    }
}
