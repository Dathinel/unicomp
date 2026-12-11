// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class CircuitViewsTests
{
    private static readonly Breadboard Board = new(BreadboardKind.Points830);

    private static PinRef P(string reference, string pin) => new(reference, pin);

    private static CircuitViews PendingSchematic(out string resistor, out string led)
    {
        var views = new CircuitViews(TestCatalog.Create());
        resistor = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 1));
        led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        views.Connect3D(Terminal.Of(P(resistor, "2")), Terminal.Of(P(led, "A")));
        return views;
    }

    [Fact]
    public void Editing_in_3d_defers_routing_until_schematic_is_read_and_caches_the_result()
    {
        var views = PendingSchematic(out var resistor, out var led);
        Assert.Equal(2, views.Assembly.Schematic.Symbols.Count);
        Assert.Single(views.Circuit.Wires);
        Assert.Empty(views.Assembly.Schematic.Wires);
        var versions = (views.ElectricalVersion, views.VisualVersion, views.WarningsVersion);
        var label = views.History.UndoLabel;

        var route = Assert.Single(views.Schematic.Wires);
        var wire = Assert.Single(views.Circuit.Wires);
        Assert.Equal(AutoLayoutSchematic.PinPosition(wire.A, views.Circuit, views.Schematic, views.Catalog), route.Points[0]);
        Assert.Equal(AutoLayoutSchematic.PinPosition(wire.B, views.Circuit, views.Schematic, views.Catalog), route.Points[^1]);
        Assert.True(views.Circuit.Connected(P(resistor, "2"), P(led, "A")));
        Assert.Same(route, Assert.Single(views.Schematic.Wires));
        Assert.Equal(versions, (views.ElectricalVersion, views.VisualVersion, views.WarningsVersion));
        Assert.Equal(label, views.History.UndoLabel);
    }

    [Fact]
    public void A_connection_without_a_clean_route_stays_pending_until_the_blocking_symbol_moves()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", new Point2(0, 0));
        var led = views.AddComponent("led_5mm_rojo", new Point2(10, 0));
        // La caja del módulo (x 7,5-10,5; y -5,5-9,5) tapa el extremo del pin A del LED (9, 0): no hay paso limpio.
        var module = views.AddComponent("esp32_devkit_30p", new Point2(9, -5));
        var wire = views.Connect(P(r, "2"), P(led, "A"));
        Assert.Empty(views.Schematic.Wires);
        Assert.Equal([wire], views.PendingConnections());
        Assert.True(views.Circuit.Connected(P(r, "2"), P(led, "A")));
        views.MoveSymbol(module, new Point2(30, 30));
        Assert.Empty(views.PendingConnections());
        var route = Assert.Single(views.Schematic.Wires);
        Assert.Equal(wire.Id, route.WireId);
        Assert.Equal(new Point2(9, 0), route.Points[^1]);
        views.Undo();
        Assert.Equal([wire], views.PendingConnections());
    }

    [Fact]
    public void Pending_routes_survive_undo_redo_and_disconnection_before_reading()
    {
        var views = PendingSchematic(out _, out _);
        Assert.Empty(views.Assembly.Schematic.Wires);
        views.Undo();
        Assert.Empty(views.Circuit.Wires);
        Assert.Empty(views.Schematic.Wires);
        views.Redo();
        Assert.Empty(views.Assembly.Schematic.Wires);
        Assert.Single(views.Schematic.Wires);
        views.Undo();
        views.Redo();
        views.Disconnect3D(Assert.Single(views.Layout.Wires).Id);
        Assert.Empty(views.Circuit.Wires);
        Assert.Empty(views.Schematic.Wires);
        views.Undo();
        Assert.Single(views.Schematic.Wires);
    }

    [Fact]
    public void Pending_routes_can_be_removed_or_renamed_without_reading_stale_symbols()
    {
        var views = PendingSchematic(out var resistor, out var led);
        Assert.Empty(views.Assembly.Schematic.Wires);
        Assert.True(views.SetReference(resistor, "R7"));
        Assert.NotNull(views.Schematic.SymbolOf("R7"));
        Assert.Null(views.Schematic.SymbolOf(resistor));
        Assert.Single(views.Schematic.Wires);

        views = PendingSchematic(out resistor, out led);
        views.RemoveComponent(resistor);
        Assert.Null(views.Schematic.SymbolOf(resistor));
        Assert.NotNull(views.Schematic.SymbolOf(led));
        Assert.Empty(views.Schematic.Wires);
    }

    [Fact]
    public void Moving_in_3d_keeps_manual_schematic_vertices_through_undo_and_redo()
    {
        var views = PendingSchematic(out var resistor, out var led);
        // El LED, más abajo: el cable deja de ser una recta y tiene un codo que mover.
        var at = views.Schematic.SymbolOf(led)!.Position;
        views.MoveSymbol(led, new Point2(at.X, at.Y + 4));
        var route = Assert.Single(views.Schematic.Wires);
        Assert.True(route.Points.Count > 2);
        var vertex = new Point2(-4, -7);
        views.MoveWireVertex(route.WireId, 1, vertex);
        var points = Assert.Single(views.Schematic.Wires).Points.ToArray();
        views.Place3D(resistor, new Hole("d", 1));
        Assert.Equal(points, Assert.Single(views.Schematic.Wires).Points);
        views.Undo();
        Assert.Equal(points, Assert.Single(views.Schematic.Wires).Points);
        views.Redo();
        Assert.Equal(points, Assert.Single(views.Schematic.Wires).Points);
    }

    [Fact]
    public void Saving_after_3d_edits_includes_pending_routes_and_loading_keeps_them()
    {
        var views = PendingSchematic(out _, out _);
        Assert.Empty(views.Assembly.Schematic.Wires);
        var session = new EditorSession(views.Catalog, views.Assembly);
        using var file = new MemoryStream();
        session.Save(file, null);
        file.Position = 0;
        var saved = UnicompFile.Load(file);
        Assert.Equal(saved.Circuit.Wires.Count, saved.Schematic.Wires.Count);
        var loaded = new CircuitViews(views.Catalog, saved);
        Assert.Equal(Assert.Single(saved.Schematic.Wires).Points, Assert.Single(loaded.Schematic.Wires).Points);
    }

    private static CircuitViews LedCircuitFromSchematic(out string v, out string r, out string led)
    {
        var views = new CircuitViews(TestCatalog.Create());
        v = views.AddComponent("fuente_dc", new Point2(0, 0));
        r = views.AddComponent("resistencia_330", new Point2(10, 10));
        led = views.AddComponent("led_5mm_rojo");
        views.Connect(P(v, "+"), P(r, "1"), "rojo");
        views.Connect(P(r, "2"), P(led, "A"));
        views.Connect(P(led, "K"), P(v, "-"), "negro");
        return views;
    }

    [Fact]
    public void References_are_generated_per_prefix()
    {
        var views = new CircuitViews(TestCatalog.Create());
        Assert.Equal("R1", views.AddComponent("resistencia_330"));
        Assert.Equal("R2", views.AddComponent("resistencia_330"));
        Assert.Equal("LED1", views.AddComponent("led_5mm_rojo"));
        views.RemoveComponent("R1");
        Assert.Equal("R1", views.AddComponent("resistencia_330"));
    }

    [Fact]
    public void Schematic_edits_fill_the_3d_view_without_touching_placed_symbols()
    {
        var views = LedCircuitFromSchematic(out var v, out var r, out var led);
        var nets = views.Nets();
        Assert.Equal(3, nets.Count);
        Assert.True(views.Circuit.Connected(P(r, "2"), P(led, "A")));

        // El 3D se rellenó solo: R y LED en la protoboard sin pisarse, la fuente fuera, tres cables físicos.
        var pr = views.Layout.PlacementOf(r)!;
        var pl = views.Layout.PlacementOf(led)!;
        Assert.NotNull(pr.Anchor);
        Assert.NotNull(pl.Anchor);
        Assert.Null(views.Layout.PlacementOf(v)!.Anchor);
        var holes = views.Layout.Placements.SelectMany(p => AutoPlace3D.PinHoles(Board, p, views.Catalog.Get(views.Circuit.Component(p.Reference).DefinitionId))).Select(x => x.Hole).ToList();
        Assert.Equal(holes.Count, holes.Distinct().Count());
        Assert.Equal(3, views.Layout.Wires.Count);
        Assert.All(views.Circuit.Wires, w => Assert.Contains(views.Layout.Wires, l => l.CircuitWireId == w.Id));

        // Las redes físicas coinciden con las lógicas y cada cable tiene ruta con largo.
        var physical = AutoPlace3D.Nets(views.Circuit, views.Layout, views.Catalog);
        Assert.True(physical.Connected(P(v, "+"), P(r, "1")));
        Assert.True(physical.Connected(P(led, "K"), P(v, "-")));
        Assert.False(physical.Connected(P(r, "1"), P(r, "2")));
        foreach (var w in views.Layout.Wires)
        {
            var route = AutoPlace3D.Route(w, views.Circuit, views.Layout, views.Catalog);
            Assert.NotNull(route);
            Assert.InRange(route.Length, 0.005f, 0.5f);
        }

        // Lo que ya estaba puesto en el esquema no se movió; lo que faltaba se colocó.
        Assert.Equal(new Point2(0, 0), views.Schematic.SymbolOf(v)!.Position);
        Assert.Equal(new Point2(10, 10), views.Schematic.SymbolOf(r)!.Position);
        Assert.NotNull(views.Schematic.SymbolOf(led));
        Assert.Equal(3, views.Schematic.Wires.Count);
        // Cables ortogonales que esquivan los símbolos (B11): más de un codo si hace falta, nunca por dentro.
        Assert.All(views.Schematic.Wires, s => Assert.InRange(s.Points.Count, 3, 6));
        var (overlappingSymbols, overlappingWires) = Core.Schematic.AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog);
        Assert.Empty(overlappingSymbols);
        Assert.Empty(overlappingWires);
    }

    [Fact]
    public void Round_trip_schematic_to_3d_to_schematic_keeps_nets_and_positions()
    {
        var views = LedCircuitFromSchematic(out var v, out var r, out var led);
        var before = views.Nets().Select(n => n.Pins.OrderBy(p => p.ToString()).Select(p => p.ToString()).ToList()).ToList();
        var rAnchor = views.Layout.PlacementOf(r)!.Anchor!.Value;

        // En el 3D: un segundo LED en paralelo, clavado y cableado por huecos.
        var led2 = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 50));
        var r2Hole = AutoPlace3D.PinHoles(Board, views.Layout.PlacementOf(r)!, views.Catalog.Get("resistencia_330")).Single(x => x.Pin == "2").Hole;
        views.Connect3D(Terminal.Of(new Hole("e", r2Hole.Column)), Terminal.Of(new Hole("e", 51)));
        views.Connect3D(Terminal.Of(new Hole("e", 50)), Terminal.Of(P(v, "-")), "negro");

        // De vuelta al esquema: redes viejas intactas más el LED2, símbolos donde estaban.
        Assert.True(views.Circuit.Connected(P(r, "2"), P(led2, "A")));
        Assert.True(views.Circuit.Connected(P(led2, "K"), P(v, "-")));
        Assert.Equal(3, views.Nets().Count);
        foreach (var net in before) Assert.Contains(views.Nets(), n => net.All(p => n.Pins.Any(x => x.ToString() == p)));
        Assert.Equal(new Point2(10, 10), views.Schematic.SymbolOf(r)!.Position);
        Assert.Equal(new Point2(0, 0), views.Schematic.SymbolOf(v)!.Position);
        Assert.NotNull(views.Schematic.SymbolOf(led2));
        Assert.Equal(rAnchor, views.Layout.PlacementOf(r)!.Anchor);
        // Todo cable lógico está en el esquema: trazado o, en la masa de tres pines, como símbolo en cada pin.
        Assert.Empty(views.PendingConnections());
        Assert.Equal(3, views.Schematic.Symbols.SelectMany(new Core.Schematic.SchematicNets(views.Circuit, views.Catalog).Ports).Count());
    }

    [Fact]
    public void Removing_a_3d_wire_or_a_schematic_wire_updates_the_other_view()
    {
        var views = LedCircuitFromSchematic(out var v, out var r, out var led);
        var redWire = views.Layout.Wires.Single(w => w.Color == "rojo");
        views.Disconnect3D(redWire.Id);
        Assert.False(views.Circuit.Connected(P(v, "+"), P(r, "1")));
        Assert.Equal(2, views.Circuit.Wires.Count);
        Assert.Equal(2, views.Schematic.Wires.Count);

        var logical = views.Circuit.Wires.Single(w => w.A == P(r, "2") && w.B == P(led, "A"));
        views.Disconnect(logical.Id);
        Assert.False(views.Circuit.Connected(P(r, "2"), P(led, "A")));
        Assert.DoesNotContain(views.Layout.Wires, w => w.CircuitWireId == logical.Id);
    }

    [Fact]
    public void Undo_and_redo_restore_the_whole_assembly()
    {
        var views = LedCircuitFromSchematic(out _, out var r, out _);
        views.Undo();
        Assert.Equal(2, views.Circuit.Wires.Count);
        Assert.Equal(2, views.Layout.Wires.Count);
        views.Undo();
        views.Undo();
        Assert.Empty(views.Circuit.Wires);
        Assert.Equal(3, views.Circuit.Components.Count);
        views.Redo();
        Assert.Single(views.Circuit.Wires);
        Assert.True(views.History.CanRedo);
        views.Place3D(r, new Hole("c", 40));
        Assert.False(views.History.CanRedo);
        Assert.Equal(new Hole("c", 40), views.Layout.PlacementOf(r)!.Anchor);
        views.Undo();
        Assert.NotEqual(new Hole("c", 40), views.Layout.PlacementOf(r)!.Anchor);
    }

    [Fact]
    public void Moving_a_plugged_component_in_3d_drags_its_wires_along()
    {
        var views = LedCircuitFromSchematic(out var v, out var r, out var led);
        views.Place3D(r, new Hole("c", 40));
        Assert.Equal(3, views.Circuit.Wires.Count);
        Assert.True(views.Circuit.Connected(P(v, "+"), P(r, "1")));
        Assert.True(views.Circuit.Connected(P(r, "2"), P(led, "A")));
        Assert.Contains(views.Layout.Wires, w => w.A.Hole?.Column == 40 || w.B.Hole?.Column == 40);
        Assert.Contains(views.Layout.Wires, w => w.A.Hole?.Column == 44 || w.B.Hole?.Column == 44);
    }

    /// <summary>Lab «ESP32 30P + LED + 330 Ω» de probar_montaje_lab.py: ESP32 centrado en la columna 20, LED en 34-35, resistencia en 35-39, cables por huecos y riel azul.</summary>
    [Fact]
    public void Lab_esp32_led_resistor_built_in_3d_gives_the_expected_nets()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var board = new Breadboard(BreadboardKind.Points830);
        var esp = views.AddComponent("esp32_devkit_30p", anchor3D: new Hole("j", 13));   // EN en j13; lado G23..3V3 en la fila a
        var led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 34));       // K en c34, A en c35
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("b", 35));       // 1 en b35, 2 en b39
        var g2 = AutoPlace3D.PinHoles(board, views.Layout.PlacementOf(esp)!, views.Catalog.Get("esp32_devkit_30p")).Single(x => x.Pin == "G2").Hole;
        var gnd = AutoPlace3D.PinHoles(board, views.Layout.PlacementOf(esp)!, views.Catalog.Get("esp32_devkit_30p")).Single(x => x.Pin == "GND_2").Hole;
        Assert.Equal(new Hole("a", 24), g2);
        Assert.Equal(new Hole("a", 26), gnd);

        views.Connect3D(Terminal.Of(new Hole("d", g2.Column)), Terminal.Of(new Hole("d", 39)), "amarillo");
        views.Connect3D(Terminal.Of(new Hole("d", 35)), Terminal.Of(new Hole("e", 35)), "rojo");     // puente en la misma columna: no crea red nueva
        views.Connect3D(Terminal.Of(new Hole("d", 34)), Terminal.Of(board.NearestRailHole("bot-", 34)), "negro");
        views.Connect3D(Terminal.Of(new Hole("d", gnd.Column)), Terminal.Of(board.NearestRailHole("bot-", 12)), "negro");

        var nets = views.Nets().Select(n => n.Pins.Select(p => p.ToString()).OrderBy(s => s, StringComparer.Ordinal).ToList()).ToList();
        Assert.Equal(3, nets.Count);
        Assert.Contains(nets, n => n.SequenceEqual(new[] { $"{r}.2", $"{esp}.G2" }));
        Assert.Contains(nets, n => n.SequenceEqual(new[] { $"{led}.A", $"{r}.1" }));
        Assert.Contains(nets, n => n.SequenceEqual(new[] { $"{led}.K", $"{esp}.GND_2" }));
        Assert.Equal(3, views.Circuit.Wires.Count);

        // El esquema se rellenó solo: el módulo con sus 30 pines rotulados y un cable por red.
        Assert.Equal(3, views.Schematic.Symbols.Count);
        Assert.Equal(3, views.Schematic.Wires.Count);
        Assert.Equal(30, views.Catalog.Get("esp32_devkit_30p").Symbol.PinLabels!.Count);
        // Ningún cable físico se repite ni pisa un pin clavado.
        var pinHoles = views.Layout.Placements.SelectMany(p => AutoPlace3D.PinHoles(board, p, views.Catalog.Get(views.Circuit.Component(p.Reference).DefinitionId))).Select(x => x.Hole).ToHashSet();
        Assert.All(views.Layout.Wires.SelectMany(w => new[] { w.A.Hole, w.B.Hole }).OfType<Hole>(), h => Assert.DoesNotContain(h, pinHoles));
        Assert.Equal(4, views.Layout.Wires.Count);
    }

    [Fact]
    public void Auto_placement_puts_a_dip_across_the_channel()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var u = views.AddComponent("dip8");
        var holes = AutoPlace3D.PinHoles(Board, views.Layout.PlacementOf(u)!, views.Catalog.Get("dip8")).Select(x => x.Hole).ToList();
        Assert.Equal(8, holes.Count);
        Assert.DoesNotContain(new Hole("?", 0), holes);
        Assert.True(AutoPlace3D.CrossesChannel(holes));
    }

    [Fact]
    public void A_schematic_connection_to_a_pin_plugged_in_a_rail_is_laid_on_that_rail()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r1 = views.AddComponent("resistencia_330", anchor3D: new Hole("h", 48), rotation3D: 90);
        var r2 = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var rail = AutoPlace3D.PinHoles(Board, views.Layout.PlacementOf(r1)!, views.Circuit, views.Catalog).Single(x => x.Pin == "2").Hole;
        Assert.Contains(rail.Row, Breadboard.RailRows);

        var wire = views.Connect(P(r1, "2"), P(r2, "1"));

        // Antes el extremo caía en la tira «a» de la columna del riel, que no toca el pin: conexión lógica sin unión física.
        var laid = Assert.Single(views.Layout.Wires);
        Assert.Equal(rail.Row, laid.A.Hole!.Value.Row);
        Assert.NotEqual(rail, laid.A.Hole.Value);
        Assert.True(AutoPlace3D.Nets(views.Circuit, views.Layout, views.Catalog).Connected(wire.A, wire.B));
    }

    [Fact]
    public void A_3d_wire_whose_logical_wire_was_broken_from_3d_stays_as_a_hand_laid_wire()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r1 = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var r2 = views.AddComponent("resistencia_330", anchor3D: new Hole("h", 30));
        var wire = views.Connect(P(r1, "2"), P(r2, "1"));
        Assert.Equal(wire.Id, Assert.Single(views.Layout.Wires).CircuitWireId);

        // Quitar del 3D la pieza de un extremo deja el cable sin conexión que realizar: se queda como tendido a mano.
        views.Layout.Remove(r2);
        views.Circuit.Components.RemoveAll(c => c.Reference == r2);
        views.Connect3D(Terminal.Of(new Hole("a", 50)), Terminal.Of(new Hole("a", 60)));

        Assert.DoesNotContain(views.Circuit.Wires, w => w.Id == wire.Id);
        Assert.All(views.Layout.Wires, w => Assert.Null(w.CircuitWireId));
        Assert.Equal(2, views.Layout.Wires.Count);
    }

    [Fact]
    public void A_schematic_connection_never_lands_in_a_hole_under_a_body()
    {
        var views = new CircuitViews(StudentTestSupport.ExportedCatalog());
        var esp = views.AddComponent("ESP32_DevKit_30P", anchor3D: new Hole("j", 30));
        var r = views.AddComponent("Resistencia_1k", anchor3D: new Hole("c", 5));
        var holes = AutoPlace3D.PinHoles(Board, views.Layout.PlacementOf(esp)!, views.Circuit, views.Catalog).ToDictionary(x => x.Pin, x => x.Hole);
        Assert.Equal(new Hole("j", 30), holes["3V3"]);
        Assert.Equal(new Hole("b", 30), holes["VIN"]);

        // Las tiras f-i de la columna 30 quedan bajo la placa del ESP32: el cable sale de la pata, no de un hueco tapado.
        views.Connect(P(esp, "3V3"), P(r, "1"));
        Assert.Equal(Terminal.Of(P(esp, "3V3")), views.Layout.Wires[0].A);
        // Del otro lado la fila «a» queda libre junto a la placa.
        views.Connect(P(esp, "VIN"), P(r, "2"));
        Assert.Equal(Terminal.Of(new Hole("a", 30)), views.Layout.Wires[1].A);

        var physical = AutoPlace3D.Nets(views.Circuit, views.Layout, views.Catalog);
        Assert.All(views.Circuit.Wires, w => Assert.True(physical.Connected(w.A, w.B)));
    }
}
