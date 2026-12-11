// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Report;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class ConnectionTableTests
{
    [Fact]
    public void Two_boards_and_a_loose_part_list_every_physical_wire_and_every_pin()
    {
        var views = new CircuitViews(TestCatalog.Create());
        views.AddBoard(BreadboardKind.Points400);
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 9, 1));
        var source = views.AddComponent("fuente_dc");
        views.Connect3D(Terminal.Of(new Hole("a", 10)), Terminal.Of(new Hole("a", 10, 1)), "verde");
        views.Connect3D(Terminal.Of(new PinRef(source, "+")), Terminal.Of(new Hole("b", 10)), "azul");
        var rows = ConnectionTable.Build(views.Circuit, views.Layout, views.Catalog);
        Assert.Equal(views.Layout.Wires.Count + 6, rows.Count);
        var bridge = rows.Single(x => x.IsWire && x.Color == "verde");
        Assert.Equal("Placa 1 · a10", bridge.From);
        Assert.Equal("Placa 2 · a10", bridge.To);
        Assert.Equal(AutoPlace3D.Route(views.Layout.Wires[0], views.Circuit, views.Layout, views.Catalog)!.Length, bridge.LengthMeters);
        Assert.Contains(rows, x => !x.IsWire && x.From == $"{r}.1" && x.To == "Placa 1 · c10" && x.Net == bridge.Net);
        Assert.Contains(rows, x => !x.IsWire && x.From == $"{led}.A" && x.To == "Placa 2 · c10" && x.Net == bridge.Net);
        Assert.All(rows.Where(x => !x.IsWire && x.Reference == source), x => Assert.Equal("suelta en la mesa", x.To));
        Assert.Equal("5 V", bridge.Net);
        Assert.All(rows.Take(views.Layout.Wires.Count), x => Assert.True(x.IsWire));
        foreach (var group in rows.GroupBy(x => x.IsWire))
            Assert.Equal(group.OrderBy(x => x.Net, StringComparer.Ordinal).ThenBy(x => x.Reference, StringComparer.Ordinal).ThenBy(x => x.From, StringComparer.Ordinal), group);
    }

    [Fact]
    public void Shared_strips_do_not_add_fictitious_cables_and_disconnected_pins_have_no_net()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("d", 9));
        var rows = ConnectionTable.Build(views.Circuit, views.Layout, views.Catalog);
        Assert.DoesNotContain(rows, x => x.IsWire);
        Assert.Equal(4, rows.Count);
        Assert.Equal("c10", rows.Single(x => x.From == $"{r}.1").To);
        Assert.Equal(rows.Single(x => x.From == $"{led}.A").Net, rows.Single(x => x.From == $"{r}.1").Net);
        Assert.Equal("—", rows.Single(x => x.From == $"{r}.2").Net);
    }

    [Fact]
    public void Missing_placements_do_not_invent_a_wire_length_or_a_hole()
    {
        var circuit = new Circuit.Circuit { Components = [new("R1", "resistencia_330")] };
        var layout = new Layout3D.Layout3D();
        layout.AddWire(Terminal.Of(new PinRef("R1", "1")), Terminal.Of(new Hole("a", 1)));
        var rows = ConnectionTable.Build(circuit, layout, TestCatalog.Create());
        Assert.Null(rows.Single(x => x.IsWire).LengthMeters);
        Assert.All(rows.Where(x => !x.IsWire), x => Assert.Equal("sin colocar", x.To));
    }

    [Fact]
    public void Csv_and_report_share_columns_and_escape_separators_quotes_and_newlines()
    {
        ConnectionRow[] rows = [new("c1", "R;1", "U\"2\n.1", "GND", "negro", 0.125f, Terminal.Of(new Hole("a", 1)), true)];
        string csv = ConnectionTable.Csv(rows).ReplaceLineEndings("\n");
        Assert.Equal("Referencia;Desde;Hasta;Red;Color;Largo estimado (cm)\nc1;\"R;1\";\"U\"\"2\n.1\";GND;negro;12,5\n", csv);
        var table = ConnectionTable.ForReport(rows);
        Assert.Equal(ConnectionTable.Header, table.Header);
        Assert.Equal(rows[0].Cells, Assert.Single(table.Rows));
        Assert.Single(ConnectionTable.Csv([]).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Shipped_guides_list_all_pins_and_cables_with_the_names_used_by_the_schematic()
    {
        string[] files = Directory.GetFiles(Path.Combine(StudentTestSupport.Root, "guias"), "*.json");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var session = StudentTestSupport.CompleteGuide(Path.GetFileName(file));
            using var live = session.Live;
            var views = session.Views;
            var rows = ConnectionTable.Build(views.Circuit, views.Layout, views.Catalog);
            var names = new SchematicNets(views.Circuit, views.Catalog);
            Assert.Equal(views.Layout.Wires.Count, rows.Count(x => x.IsWire));
            Assert.Equal(views.Circuit.Components.Sum(c => views.Catalog.Get(c.DefinitionId).Pins.Count), rows.Count(x => !x.IsWire));
            foreach (var net in names.Nets)
                foreach (var pin in net.Pins)
                    Assert.Equal(names.NameOf(net.Id), rows.Single(x => !x.IsWire && x.From == pin.ToString()).Net);
            Assert.All(rows.Where(x => x.IsWire), x => Assert.True(x.LengthMeters > 0, $"{file}: {x.Reference}"));
        }
    }

    [Fact]
    public void Row_selection_highlights_the_same_net_in_both_views_without_editing_the_montage()
    {
        var session = new EditorSession(TestCatalog.Create());
        using var live = session.Live;
        var views = session.Views;
        var source = views.AddComponent("fuente_dc");
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        var led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        views.Connect3D(Terminal.Of(new PinRef(source, "+")), Terminal.Of(new Hole("a", 10)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("b", 10)), Terminal.Of(new Hole("a", 21)), "verde");
        views.Connect3D(Terminal.Of(new PinRef(source, "-")), Terminal.Of(new Hole("a", 20)), "negro");
        session.ViewsChanged();
        var rows = ConnectionTable.Build(views.Circuit, views.Layout, views.Catalog);
        string snapshot = views.Snapshot;
        Assert.Contains(rows, x => x.Net == "5 V");
        foreach (var row in rows.Where(x => x.Net == "5 V"))
        {
            session.SelectConnection(row.Target);
            Assert.Equal(new[] { new PinRef(source, "+"), new PinRef(r, "1"), new PinRef(led, "A") }.OrderBy(x => x.ToString()), session.HighlightedNet().OrderBy(x => x.ToString()));
            Assert.Equal(2, session.Wires().Count(x => x.Highlighted));
            Assert.True(session.ConnectionMarkers().Count() >= 3);
            Assert.Equal(snapshot, views.Snapshot);
        }
        session.Schematic.SelectReference(r);
        Assert.Null(session.SelectedConnection);
        Assert.Empty(session.HighlightedNet());
        session.SelectConnection(Terminal.Of(new PinRef(r, "2")));
        Assert.Equal(new PinRef(r, "2"), Assert.Single(session.HighlightedNet()));
        Assert.Equal(session.TerminalPosition(Terminal.Of(new PinRef(r, "2"))), Assert.Single(session.ConnectionMarkers()));
        session.SelectReference(r);
        Assert.Null(session.SelectedConnection);
        Assert.Empty(session.HighlightedNet());
        Assert.Empty(session.ConnectionMarkers());
    }

    [Fact]
    public void A_pinless_chain_can_be_selected_and_edits_clear_the_table_selection()
    {
        var session = new EditorSession(TestCatalog.Create());
        using var live = session.Live;
        session.Views.Connect3D(Terminal.Of(new Hole("a", 10)), Terminal.Of(new Hole("a", 20)), "azul");
        session.Views.Connect3D(Terminal.Of(new Hole("b", 20)), Terminal.Of(new Hole("a", 30)), "azul");
        session.Views.Connect3D(Terminal.Of(new Hole("a", 40)), Terminal.Of(new Hole("a", 50)), "azul");
        session.ViewsChanged();
        session.SelectConnection(Terminal.Of(new Hole("b", 10)));
        Assert.Empty(session.HighlightedNet());
        Assert.Equal(2, session.Wires().Count(x => x.Highlighted));
        Assert.Equal(session.Board.Position(new Hole("b", 10)).ToNumerics(), Assert.Single(session.ConnectionMarkers()));
        session.Views.AddBoard(BreadboardKind.Points400);
        session.ViewsChanged();
        Assert.Null(session.SelectedConnection);
        Assert.DoesNotContain(session.Wires(), x => x.Highlighted);
    }
}
