// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class PendingCoreTests
{
    [Fact]
    public void Schematic_routes_a_handwritten_alias_to_the_catalog_pin()
    {
        var catalog = TestCatalog.Create();
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("D1", "led_5mm_rojo"));
        circuit.Components.Add(new("R1", "resistencia_330"));
        circuit.Connect(new("D1", "anodo"), new("R1", "1"));
        circuit.Connect(new("D1", "A"), new("R1", "2"));
        var schematic = new Schematic.Schematic();

        AutoLayoutSchematic.Fill(circuit, schematic, catalog);

        var nets = new SchematicNets(circuit, catalog);
        Assert.Equal(nets.PinPosition(new("D1", "A"), schematic), nets.PinPosition(new("D1", "anodo"), schematic));
        Assert.Equal(nets.NetOf(new("R1", "1")), nets.NetOf(new("R1", "2")));
        Assert.Contains("A", nets.Used("D1"));
        Assert.Equal(2, schematic.Wires.Count);
        Assert.All(schematic.Wires, wire => Assert.Equal(nets.PinPosition(new("D1", "A"), schematic), wire.Points[0]));
        Assert.Equal("anodo", circuit.Wires[0].A.Pin);
    }

    private static ComponentCatalog ChangeoverCatalog(string contacts = "\"common\":\"COM\",\"first\":\"NC\",\"second\":\"NO\"")
    {
        var pin = TestCatalog.Create().Get("resistencia_330").Pins[0];
        var definition = new ComponentDefinition("otro_spdt", "Otro conmutador", "basicos", "S",
            [pin with { Name = "NO" }, pin with { Name = "COM" }, pin with { Name = "NC" }],
            new(ElectricalModel.Switch), new(SymbolKind.Switch));
        var json = CatalogJson.Write(new(1, [definition])).Replace("\"model\": \"Switch\"", "\"model\": \"Switch\", \"changeover\": {" + contacts + "}", StringComparison.Ordinal);
        return CatalogJson.Read(json);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_second_spdt_uses_its_declared_contacts(bool closed)
    {
        var catalog = CatalogJson.Read(CatalogJson.Write(ChangeoverCatalog()));
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("S1", "otro_spdt", Closed: closed));
        var simulation = CircuitAnalysis.Simulation(circuit, catalog);
        var element = Assert.IsType<ChangeoverSwitch>(simulation.Elements["S1"]);
        Assert.Equal(closed, element.Closed);
        Assert.Equal(new[] { "COM", "NC", "NO" }.Select(p => simulation.Nodes.Node(new("S1", p))), element.Nodes);
        Assert.True(simulation.Simulator.MeasureResistance(element.Nodes[0], element.Nodes[closed ? 2 : 1]) < 0.01);
        Assert.True(simulation.Simulator.MeasureResistance(element.Nodes[0], element.Nodes[closed ? 1 : 2]) > 1e6);
    }

    [Theory]
    [InlineData("\"common\":\"ausente\",\"first\":\"NC\",\"second\":\"NO\"")]
    [InlineData("\"common\":\"COM\",\"first\":\"COM\",\"second\":\"NO\"")]
    [InlineData("\"common\":\"COM\",\"first\":\"NC\"")]
    public void Invalid_changeover_contacts_are_rejected(string contacts) =>
        Assert.Throws<JsonException>(() => ChangeoverCatalog(contacts));

    [Fact]
    public void A_batch_keeps_the_notice_from_an_earlier_replacement()
    {
        var original = TestCatalog.Create().Get("resistencia_330");
        var replacement = original with
        {
            Id = "resistencia_1k", Name = "Resistencia 1 kΩ",
            Electrical = original.Electrical with { Value = 1000 },
            Pins = [original.Pins[0] with { MaxVoltage = 12 }, original.Pins[1]],
        };
        var views = new CircuitViews(new(1, [original, replacement]));
        var changed = views.AddComponent(original.Id);
        var unchanged = views.AddComponent(replacement.Id);

        Assert.True(views.SetValue(new[] { changed, unchanged }, 1000));

        Assert.Contains(changed, views.Notice);
        Assert.Contains("límites", views.Notice);
        Assert.Equal(replacement.Id, views.Circuit.Component(changed).DefinitionId);
        views.Undo();
        Assert.Equal(original.Id, views.Circuit.Component(changed).DefinitionId);
        Assert.Equal(replacement.Id, views.Circuit.Component(unchanged).DefinitionId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Model_changes_report_different_limits_or_pin_polarity(bool byValue, bool polarity)
    {
        var original = TestCatalog.Create().Get("resistencia_330");
        var replacement = original with
        {
            Id = "resistencia_1k", Name = "Resistencia 1 kΩ",
            Electrical = original.Electrical with { Value = 1000, MaxCurrent = polarity ? original.Electrical.MaxCurrent : 0.1 },
            Pins = polarity ? [original.Pins[0] with { Role = PinRole.Positive }, original.Pins[1] with { Role = PinRole.Negative }] : original.Pins,
        };
        var editor = new EditorSession(new(1, [original, replacement]));
        try
        {
            var reference = editor.Views.AddComponent(original.Id, new Point2(0, 0));
            if (byValue)
            {
                editor.Schematic.BeginEditValue(editor.Views.Schematic.SymbolOf(reference)!.Position);
                Assert.Contains(polarity ? "polaridad" : "límites", editor.Schematic.CommitValue("1k"));
            }
            else Assert.True(editor.Views.ReplaceDefinition(reference, replacement.Id));
            Assert.Contains(polarity ? "polaridad" : "límites", editor.Views.Notice);
            Assert.Equal(replacement.Id, editor.Views.Circuit.Component(reference).DefinitionId);
            editor.Views.Undo();
            Assert.Equal(original.Id, editor.Views.Circuit.Component(reference).DefinitionId);
        }
        finally { editor.Live.Dispose(); }
    }
}
